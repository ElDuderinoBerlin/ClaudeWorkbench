using System;
using ClaudeWorkbench;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Shell;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ClaudeVsix.Services;

internal sealed class WorkerClient : IDisposable
{
    private readonly JObject _settings;
    private readonly IProgress<JObject> _notifications;
    private readonly SemaphoreSlim _connect = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly bool _shared;
    private Session? _session;
    internal string? Workspace { get; set; }

    public WorkerClient(Action<JObject> notify, JObject settings)
    {
        _settings = settings;
        _shared = WebViewStateStore.IsEnabled(settings, "shared-worker-settings");
        _notifications = new Progress<JObject>(notify);
    }

    public async Task<JToken> RequestAsync(string method, JObject args, string root = "")
    {
        var message = new JObject
        {
            ["jsonrpc"] = "2.0", ["method"] = method, ["params"] = args,
            ["cwd"] = root, ["workspace"] = Workspace, ["settings"] = new JObject(_settings.Properties().Where(p => p.Name == "language" || p.Name.StartsWith("claude-", StringComparison.Ordinal) && p.Name != "claude-quota" && !p.Name.StartsWith("claude-last-chat", StringComparison.Ordinal)))
        };
        // Reconnect only before a new request. Never replay a possibly executed turn.
        await _connect.WaitAsync(_lifetime.Token).ConfigureAwait(false);
        Session session;
        try
        {
            _lifetime.Token.ThrowIfCancellationRequested();
            if (_session == null || _session.Closed)
            {
                var path = ClaudeWorkerProcess.ExecutablePath;
                var pipe = _shared ? await SharedWorkerConnection.OpenAsync(path, "", ClaudeWorkerProcess.AppServerMode,
                    _lifetime.Token).ConfigureAwait(false) : null;
                _session = new Session(pipe, _notifications);
                if (_lifetime.IsCancellationRequested) _session.Dispose();
            }
            session = _session;
        }
        finally { _connect.Release(); }
        return await session.SendAsync(message).ConfigureAwait(false);
    }

    public void Dispose()
    {
        _lifetime.Cancel();
        _session?.Dispose();
    }

    private sealed class Session : IDisposable
    {
        private readonly ConcurrentDictionary<int, TaskCompletionSource<JToken>> _pending = new();
        private readonly IProgress<JObject> _notifications;
        private readonly Process _worker;
        private readonly SharedWorkerConnection? _pipe;
        private readonly StreamWriter _input;
        private readonly int _pid;
        private int _nextId;
        private int _closed;
        internal bool Closed => Volatile.Read(ref _closed) != 0;

        internal Session(SharedWorkerConnection? pipe, IProgress<JObject> notifications)
        {
            _notifications = notifications;
            _pipe = pipe;
            if (pipe != null)
            {
                _worker = pipe.Worker;
                _input = pipe.Input;
            }
            else
            {
                var start = ClaudeWorkerProcess.CreateStartInfo(Environment.CurrentDirectory, ClaudeWorkerProcess.AppServerMode)
                    ?? throw new FileNotFoundException(ClaudeLanguage.T("workerStart"));
                start.RedirectStandardError = true;
                _worker = Process.Start(start) ?? throw new InvalidOperationException(ClaudeLanguage.T("workerStart"));
                _input = new StreamWriter(_worker.StandardInput.BaseStream, new UTF8Encoding(false)) { AutoFlush = true };
                _worker.StandardError.ReadToEndAsync().FileAndForget("ClaudeVsix/WorkerErrors");
            }
            _pid = _worker.Id;
            RuntimeDiagnostics.Started(_pid);
            ReadAsync(pipe?.Output ?? _worker.StandardOutput).FileAndForget("ClaudeVsix/Worker");
        }

        internal async Task<JToken> SendAsync(JObject message)
        {
            var id = Interlocked.Increment(ref _nextId);
            message["id"] = id;
            var completion = new TaskCompletionSource<JToken>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[id] = completion;
            try
            {
                await Task.Run(() =>
                {
                    lock (_input)
                    {
                        if (Closed) throw new ObjectDisposedException(nameof(Session));
                        _input.WriteLine(message.ToString(Formatting.None));
                    }
                }).ConfigureAwait(false);
                return await completion.Task.ConfigureAwait(false);
            }
            finally { _pending.TryRemove(id, out _); }
        }

        private async Task ReadAsync(StreamReader output)
        {
            try
            {
                while (await output.ReadLineAsync().ConfigureAwait(false) is { } line)
                {
                    var response = JObject.Parse(line);
                    if (response["id"] == null)
                    {
                        _notifications.Report(new JObject
                        {
                            ["type"] = "mcp-notification", ["hostId"] = "local",
                            ["method"] = response["method"], ["params"] = response["params"]
                        });
                    }
                    else if (_pending.TryRemove((int)response["id"]!, out var completion))
                    {
                        if (response["error"] is JObject failure)
                            completion.TrySetException(new InvalidOperationException((string?)failure["message"]));
                        else
                            completion.TrySetResult(response["result"] ?? JValue.CreateNull());
                    }
                }
            }
            catch (Exception ex) { if (!Closed) RuntimeDiagnostics.Failed(ex); }
            finally
            {
                if (!Closed) _notifications.Report(new JObject { ["method"] = "runtime/disconnected" });
                Dispose();
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0) return;
            foreach (var completion in _pending.Values)
                completion.TrySetException(new IOException(ClaudeLanguage.T("workerEnd")));
            RuntimeDiagnostics.Stopped(_pid);
            if (_pipe != null) _pipe.Dispose();
            else
            {
                try { _input.Dispose(); }
                catch (IOException) { }
                _worker.Dispose();
            }
        }
    }
}
