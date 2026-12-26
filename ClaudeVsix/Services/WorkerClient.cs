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
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JToken>> _pending = new();
    private readonly JObject _settings;
    internal string? Workspace { get; set; }
    private readonly IProgress<JObject> _notifications;
    private readonly Process _worker;
    private readonly StreamWriter _input;
    private readonly int _pid;
    private int _nextId;
    private bool _disposed;

    public WorkerClient(Action<JObject> notify, JObject settings)
    {
        _settings = settings;
        _notifications = new Progress<JObject>(notify);
        var path = ClaudeWorkerProcess.ExecutablePath;
        var start = new ProcessStartInfo(path, ClaudeWorkerProcess.AppServerMode)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        _worker = Process.Start(start) ?? throw new InvalidOperationException(ClaudeLanguage.T("workerStart"));
        _pid = _worker.Id;
        RuntimeDiagnostics.Started(_pid);
        _input = new StreamWriter(_worker.StandardInput.BaseStream, new UTF8Encoding(false)) { AutoFlush = true };
        _worker.StandardError.ReadToEndAsync().FileAndForget("ClaudeVsix/WorkerErrors");
        ReadAsync().FileAndForget("ClaudeVsix/Worker");
    }

    public async Task<JToken> RequestAsync(string method, JObject args, string root = "")
    {
        var id = Interlocked.Increment(ref _nextId);
        var message = new JObject
        {
            ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = args,
            ["cwd"] = root, ["workspace"] = Workspace, ["settings"] = new JObject(_settings.Properties().Where(p => p.Name == "language" || p.Name.StartsWith("claude-", StringComparison.Ordinal) && p.Name != "claude-quota" && !p.Name.StartsWith("claude-last-chat", StringComparison.Ordinal)))
        };
        var completion = new TaskCompletionSource<JToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = completion;
        try
        {
            await Task.Run(() => Write(message)).ConfigureAwait(false);
            return await completion.Task.ConfigureAwait(false);
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    private void Write(JObject message)
    {
        lock (_input)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(WorkerClient));
            _input.WriteLine(message.ToString(Formatting.None));
        }
    }

    private async Task ReadAsync()
    {
        Exception? error = null;
        try
        {
            while (await _worker.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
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
        catch (Exception ex)
        {
            error = ex;
        }
        finally
        {
            lock (_input)
            {
                _disposed = true;
                foreach (var completion in _pending.Values)
                    completion.TrySetException(error ?? new IOException(ClaudeLanguage.T("workerEnd")));
                _input.Dispose();
                RuntimeDiagnostics.Stopped(_pid);
                if (error != null) RuntimeDiagnostics.Failed(error);
                _worker.Dispose();
            }
        }
    }

    public void Dispose()
    {
        lock (_input)
        {
            if (_disposed) return;
            _disposed = true;
            _input.Dispose();
        }
    }
}
