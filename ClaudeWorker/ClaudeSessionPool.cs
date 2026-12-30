using System.Diagnostics;
using System.Text;
using Newtonsoft.Json.Linq;

namespace ClaudeWorker;

// One pool per pipe. Busy sessions never occupy the idle slot. Never lend a CLI to
// another chat, working directory, model or permission level, even in the same IDE.
internal sealed class ClaudeSessionPool : IDisposable
{
    private sealed record Session(string Thread, Guid Id, string Executable, string Arguments,
        string Directory, Process Child);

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
        string json, IProgress<string> progress, Action<JObject>? onQuota, Action<Guid>? onSession,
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
        if (previous != null)
        {
            if (previous.Id == sessionId && previous.Thread == thread && previous.Directory == start.WorkingDirectory &&
                previous.Executable == start.FileName && previous.Arguments == options && !previous.Child.HasExited)
                child = previous.Child;
            else Stop(previous.Child);
        }

        if (child == null)
        {
            child = Process.Start(start) ?? throw new InvalidOperationException(ClaudeLanguage.T("start"));
            _ = child.StandardError.BaseStream.CopyToAsync(Stream.Null);
        }

        var returned = false;
        try
        {
            ClaudeReply reply;
            using (cancellation.Register(() => ClaudeClient.Stop(child)))
            {
                var bytes = Encoding.UTF8.GetBytes(json);
                await child.StandardInput.BaseStream.WriteAsync(bytes, cancellation);
                await child.StandardInput.BaseStream.FlushAsync(cancellation);
                reply = await ClaudeClient.ReadResultAsync(child.StandardOutput, progress, onQuota, onSession, true)
                    ?? throw new InvalidOperationException(ClaudeLanguage.T("incomplete"));
            }
            cancellation.ThrowIfCancellationRequested();
            lock (gate)
            {
                if (!disposed && idle == null && !child.HasExited)
                {
                    idle = new Session(thread, reply.Session, start.FileName, options, start.WorkingDirectory, child);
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
}
