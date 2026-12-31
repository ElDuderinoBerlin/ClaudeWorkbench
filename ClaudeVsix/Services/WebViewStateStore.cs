using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ClaudeVsix.Services;

[SuppressMessage("Usage", "VSTHRD003:Avoid awaiting foreign Tasks", Justification = "The write queue starts exclusively on the thread pool and does not depend on the Visual Studio UI context.")]
internal sealed class WebViewStateStore
{
    internal const string QueuedFollowUpsKey = "queued-follow-ups";
    internal const string ChatZoomFactorKey = "visual-studio-chat-zoom-factor";
    private readonly string _stateFile;
    private readonly string _mutexName;
    private readonly object _queueLock = new();
    private Dictionary<string, JToken?>? _pending;
    private Task _writeTail = Task.CompletedTask;

    public WebViewStateStore() : this(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ClaudeVsix", "official-webview-state.json"))
    {
    }

    internal WebViewStateStore(string stateFile)
    {
        _stateFile = Path.GetFullPath(stateFile);
        using var hash = System.Security.Cryptography.SHA256.Create();
        _mutexName = @"Local\ClaudeVsix.Settings." + BitConverter.ToString(hash.ComputeHash(System.Text.Encoding.UTF8.GetBytes(_stateFile.ToUpperInvariant()))).Replace("-", "");
    }

    // The old multiline choice keeps its line break even in a one-line draft.
    internal static string GetComposerEnterBehavior(JObject state) =>
        (string?)state["composerEnterBehavior"] is "ctrlEnter" or "cmdIfMultiline" ? "ctrlEnter" : "enter";

    internal static bool IsEnabled(JObject state, string key) =>
        (bool?)state[key] ?? (key is "tooltip-settings" or "follow-up-suggestions-settings" or "ai-follow-up-suggestions-settings" or "shared-worker-settings");

    public Task<JObject> GetSnapshotAsync()
    {
        Task earlierWrites;
        lock (_queueLock) earlierWrites = _writeTail;
        return Task.Run(async () =>
        {
            await WaitForEarlierWriteAsync(earlierWrites).ConfigureAwait(false);
            return WithLock(() =>
            {
                try { return ReadState(); }
                catch (JsonException) { return new JObject(); }
                catch (IOException) { return new JObject(); }
                catch (UnauthorizedAccessException) { return new JObject(); }
            });
        });
    }

    public async Task<JToken?> GetAsync(string key) =>
        string.IsNullOrWhiteSpace(key) ? null : (await GetSnapshotAsync().ConfigureAwait(false))[key];

    internal async Task<double?> GetChatZoomFactorAsync()
    {
        var token = await GetAsync(ChatZoomFactorKey).ConfigureAwait(false);
        if (token?.Type is not (JTokenType.Integer or JTokenType.Float)) return null;
        var zoom = token.Value<double>();
        return IsValidZoom(zoom) ? zoom : null;
    }

    internal Task SetChatZoomFactorAsync(double zoom) =>
        IsValidZoom(zoom) ? SetAsync(ChatZoomFactorKey, new JValue(zoom)) : Task.CompletedTask;

    private static bool IsValidZoom(double zoom) => zoom > 0 && !double.IsInfinity(zoom);

    internal Task SetModelAsync(string model, string effort)
    {
        // Keep both keys in the same pending batch, even when the flush timer expires.
        lock (_queueLock)
        {
            return Task.WhenAll(SetAsync("claude-model", new JValue(model)),
                SetAsync("claude-effort", new JValue(effort)));
        }
    }

    public Task SetAsync(string key, JToken? value)
    {
        if (string.IsNullOrWhiteSpace(key)) return Task.CompletedTask;
        var snapshot = value is null || value.Type == JTokenType.Null || value.Type == JTokenType.Undefined
            ? null : value.DeepClone();

        lock (_queueLock)
        {
            if (_pending is null)
            {
                var previous = _writeTail;
                var batch = new Dictionary<string, JToken?>(StringComparer.Ordinal);
                _pending = batch;
                _writeTail = Task.Run(() => PersistQueuedAsync(batch, previous));
            }

            _pending[key] = snapshot;
            return _writeTail;
        }
    }

    internal Task SetQueuedFollowUpsAsync(JObject queues, IEnumerable<string> changedConversations)
    {
        var updates = new Dictionary<string, JToken?>(StringComparer.Ordinal);
        foreach (var id in changedConversations)
        {
            if (!string.IsNullOrWhiteSpace(id))
                updates[id] = queues[id] is JArray messages && messages.Count > 0 ? messages.DeepClone() : null;
        }
        if (updates.Count == 0) return Task.CompletedTask;
        lock (_queueLock)
        {
            var previous = _writeTail;
            _pending = null;
            _writeTail = Task.Run(async () =>
            {
                await WaitForEarlierWriteAsync(previous).ConfigureAwait(false);
                WithLock(() =>
                {
                    var state = ReadState();
                    var current = state[QueuedFollowUpsKey] as JObject ?? new JObject();
                    foreach (var update in updates)
                    {
                        if (update.Value is null) current.Remove(update.Key);
                        else current[update.Key] = update.Value;
                    }
                    state[QueuedFollowUpsKey] = current;
                    SaveState(state);
                    return true;
                });
            });
            return _writeTail;
        }
    }

    private async Task PersistQueuedAsync(Dictionary<string, JToken?> batch, Task previous)
    {
        await Task.Delay(30).ConfigureAwait(false);
        lock (_queueLock)
        {
            if (ReferenceEquals(_pending, batch)) _pending = null;
        }
        await WaitForEarlierWriteAsync(previous).ConfigureAwait(false);

        WithLock(() =>
        {
            var state = ReadState();
            var changed = false;
            foreach (var change in batch)
            {
                if (change.Value is null)
                {
                    if (state.Remove(change.Key)) changed = true;
                }
                else if (!JToken.DeepEquals(state[change.Key], change.Value))
                {
                    state[change.Key] = change.Value;
                    changed = true;
                }
            }

            if (changed) SaveState(state);
            return changed;
        });
    }

    private static async Task WaitForEarlierWriteAsync(Task previous)
    {
        // A failed batch is reported to its writers. Later operations can still retry against the saved file.
        try { await previous.ConfigureAwait(false); }
        catch (Exception) when (previous.IsFaulted) { }
    }

    // Share one CLI lookup across Visual Studio processes using the same settings.
    internal async Task RefreshQuotaAsync(Func<Task> refresh, CancellationToken cancellation)
    {
        var path = _stateFile + ".quota";
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        FileStream? lease = null;
        for (var attempt = 0; lease == null; attempt++)
        {
            cancellation.ThrowIfCancellationRequested();
            try { lease = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (attempt < 20) { await Task.Delay(1000, cancellation); }
        }
        using (lease)
        {
            var now = DateTime.UtcNow;
            var timestamp = new byte[sizeof(long)];
            if (await lease.ReadAsync(timestamp, 0, timestamp.Length, cancellation) == timestamp.Length)
            {
                var elapsed = now.Ticks - BitConverter.ToInt64(timestamp, 0);
                if (elapsed >= 0 && elapsed < TimeSpan.FromMinutes(5).Ticks) return;
            }
            lease.Position = 0;
            await lease.WriteAsync(BitConverter.GetBytes(now.Ticks), 0, timestamp.Length, cancellation);
            await lease.FlushAsync(cancellation);
            await refresh();
        }
    }

    internal bool HasFullAccessApproval(string key) => WithLock(() =>
        ReadState()[key] is { Type: JTokenType.Boolean } flag && flag.Value<bool>());

    internal void SaveFullAccessApproval(string key) => WithLock(() =>
    {
        var grants = ReadState();
        grants[key] = true;
        SaveState(grants);
        return true;
    });

    internal void RevokeFullAccess(string? threadId, bool chatOnly = false) => WithLock(() =>
    {
        var grants = ReadState();
        if (grants.Count == 0) return false;
        if (string.IsNullOrEmpty(threadId)) grants.RemoveAll();
        else
        {
            var changed = !chatOnly && grants.Remove("all");
            if (!grants.Remove("chat:" + threadId) && !changed) return false;
        }
        SaveState(grants);
        return true;
    });

    private T WithLock<T>(Func<T> operation)
    {
        using var mutex = new Mutex(false, _mutexName);
        try
        {
            if (!mutex.WaitOne(TimeSpan.FromSeconds(5)))
            {
                throw new TimeoutException("Timed out waiting for the WebView state file.");
            }
        }
        catch (AbandonedMutexException) { }

        try { return operation(); }
        finally { mutex.ReleaseMutex(); }
    }

    private JObject ReadState() => File.Exists(_stateFile)
        ? JObject.Parse(File.ReadAllText(_stateFile))
        : new JObject();

    private void SaveState(JObject state)
    {
        var directory = Path.GetDirectoryName(_stateFile)!;
        Directory.CreateDirectory(directory);
        var temporary = _stateFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, state.ToString(Formatting.Indented));
            if (File.Exists(_stateFile)) File.Replace(temporary, _stateFile, null);
            else File.Move(temporary, _stateFile);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
