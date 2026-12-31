using System.Diagnostics;
using System.Text;
using Newtonsoft.Json.Linq;

namespace ClaudeWorker;

// One pool per pipe. Busy sessions never occupy the idle slot. Never lend a CLI to
// another chat, working directory, model or permission level, even in the same IDE.
internal sealed class ClaudeSessionPool : IDisposable
{
    private sealed record Session(string Thread, Guid Id, string Executable, string Arguments,
        string Directory, Process Child, ErrorTail Errors);

    private readonly object gate = new();
    private readonly Timer timer;
    private Session? idle;
    private bool disposed;

    internal ClaudeSessionPool() => timer = new Timer(_ => Evict());

    private static void Stop(Process child)
    {
        ClaudeClient.Stop(child);
        child.Dispose();
    }

    private void Evict()
    {
        Session? old;
        lock (gate) { old = idle; idle = null; }
        if (old != null) Stop(old.Child);
    }

    public void Dispose()
    {
        lock (gate) disposed = true;
        timer.Dispose();
        Evict();
    }

    internal async Task<ClaudeReply> SendAsync(string thread, Guid? sessionId, ProcessStartInfo start,
        Guid requestId, string json, ClaudeTextHandler? progress, Action<JObject>? onQuota, Action<Guid>? onSession,
        CancellationToken cancellation)
    {
        // --resume is needed only for a newly launched CLI.
        var options = start.Arguments;
        if (sessionId.HasValue) options = options.Replace(" --resume " + sessionId.Value.ToString("D"), "");
        Session? previous;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            previous = idle;
            idle = null;
            timer.Change(Timeout.Infinite, Timeout.Infinite);
        }
        Process? child = null;
        ErrorTail? errors = null;
        if (previous != null)
        {
            if (previous.Id == sessionId && previous.Thread == thread && previous.Directory == start.WorkingDirectory &&
                previous.Executable == start.FileName && previous.Arguments == options && !previous.Child.HasExited)
            {
                child = previous.Child;
                errors = previous.Errors;
            }
            else Stop(previous.Child);
        }

        if (child == null || errors == null)
        {
            child = Process.Start(start) ?? throw new InvalidOperationException(ClaudeLanguage.T("start"));
            errors = new ErrorTail(child.StandardError);
        }

        var returned = false;
        try
        {
            ClaudeReply reply;
            using (cancellation.Register(() => ClaudeClient.Stop(child)))
            {
                var bytes = Encoding.UTF8.GetBytes(json);
                try
                {
                    await child.StandardInput.BaseStream.WriteAsync(bytes, cancellation);
                    await child.StandardInput.BaseStream.FlushAsync(cancellation);
                }
                catch (IOException) { } // The CLI ended before reading the message. Its output explains why.
                reply = await ClaudeClient.ReadResultAsync(child.StandardOutput, progress, onQuota, onSession, requestId)
                    ?? throw new InvalidOperationException(await errors.DescribeExitAsync(child));
            }
            cancellation.ThrowIfCancellationRequested();
            lock (gate)
            {
                if (!disposed && idle == null && !child.HasExited)
                {
                    idle = new Session(thread, reply.Session, start.FileName, options, start.WorkingDirectory, child, errors);
                    timer.Change(TimeSpan.FromMinutes(2), Timeout.InfiniteTimeSpan);
                    returned = true;
                }
            }
            return reply;
        }
        finally
        {
            // Cancellation, malformed output and errors discard the process, never replay the prompt.
            if (!returned) Stop(child);
        }
    }

    // Keeps the end of the error output. A pooled CLI can run for a long time.
    private sealed class ErrorTail
    {
        private const int Limit = 4000;
        private readonly StringBuilder text = new();
        private readonly Task reading;

        internal ErrorTail(StreamReader errors) => reading = ReadAsync(errors);

        private async Task ReadAsync(StreamReader errors)
        {
            var buffer = new char[1024];
            try
            {
                int length;
                while ((length = await errors.ReadAsync(buffer)) > 0)
                {
                    lock (text)
                    {
                        text.Append(buffer, 0, length);
                        if (text.Length > Limit) text.Remove(0, text.Length - Limit);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
        }

        internal async Task<string> DescribeExitAsync(Process child)
        {
            try
            {
                await Task.WhenAll(reading, child.WaitForExitAsync()).WaitAsync(TimeSpan.FromSeconds(2));
            }
            catch (TimeoutException) { }
            string details;
            lock (text) details = text.ToString().Trim();
            if (details.Length > 0) return details;
            return child.HasExited ? ClaudeLanguage.T("exit", child.ExitCode) : ClaudeLanguage.T("incomplete");
        }
    }
}
