using System;
using System.Globalization;
using System.Diagnostics;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ClaudeVsix.UI;
using ClaudeWorkbench;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ClaudeVsix.Services;

internal sealed class WebViewBridge : IDisposable
{
    private const string RpcPrefix = "vscode://codex/";
    private const string LastChatKey = "claude-last-chat";
    private const string QuotaKey = "claude-quota";
    private readonly CancellationTokenSource _quotaLifetime = new();
    private bool _quotaPolling;
    private bool _signedIn;
    // Keep host confirmations out of the WebView settings and the worker's configuration.
    private static readonly ClaudeFullAccess FullAccess = new(new WebViewStateStore(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClaudeVsix", "confirmed-full-access.json")));
    private static readonly ClaudeQueuedFollowUpSendLocks SendLocks = new();
    private readonly Guid _sendLockOwner = Guid.NewGuid();
    private readonly Action<JObject> _post;
    private readonly WebViewStateStore _store;
    private readonly JObject _state;
    private readonly SolutionContextService _context = new();
    private string _workspaceDirectory = "";
    private readonly Func<string, JObject> _ideContext;
    private readonly Func<string, int?, int?, bool> _openFile;
    private readonly WorkerClient _engine;
    private readonly ClaudeModelSelection _modelSelection;
    private string? _cliPath;
    private bool _viewReady;
    private string? _notice;
    internal string CurrentRoute { get; private set; } = "/";
    private string _chatRoute = "/";
    private readonly Dictionary<string, (string Id, TaskCompletionSource<bool> Completion)> _activeTurns = new();
    private readonly HashSet<string> _replacingTurns = new();
    private readonly Dictionary<string, JObject> _turnOptions = new();
    private readonly Dictionary<string, CancellationTokenSource> _suggestions = new();
    internal ClaudeFilePicker Files { get; } = new();
    private readonly ClaudeGitService _git = new();
    private readonly ClaudeDiffArtifactController _diffs;
    private readonly ClaudeShellTurnDiffs _snapshots;
    private readonly JObject _shared = new()
    {
        ["host_config"] = new JObject { ["id"] = "local", ["display_name"] = "Local", ["kind"] = "local" }
    };

    public WebViewBridge(Action<JObject> post, WebViewStateStore store, JObject state)
    {
        _ideContext = _context.BuildWebViewContext;
        _openFile = _context.OpenFileInVisualStudio;
        _post = post;
        _store = store;
        _state = state;
        var preference = ClaudeLanguage.Preference(state);
        ClaudeLanguage.Selected = preference;
        if (preference != null) _state["language"] = preference;
        _diffs = new ClaudeDiffArtifactController((patch, directory) =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return ClaudeInlineDiffWindow.Open(patch, (file, reverse) =>
                _git.ApplyFileReviewAsync(directory, file, reverse, _context.HasUnsavedChangesAsync, CancellationToken.None));
        });
        _snapshots = new ClaudeShellTurnDiffs(_git, ShowDiffAsync);
        _engine = new WorkerClient(OnNotification, state);
        _modelSelection = new ClaudeModelSelection(state, store, () => _engine.RequestAsync("model/list", new JObject()));
    }

    internal async Task<bool> RestoreLastChatAsync()
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        var solution = _context.TryGetSolutionPath();
        _workspaceDirectory = _context.TryGetBestWorkspaceDirectory() ?? "";
        // A missing configured directory must not keep the chat and its settings from opening.
        var configured = (string?)_state["claude-directory"];
        return await RestoreWorkspaceAsync(solution ?? (Directory.Exists(configured) ? configured! : _workspaceDirectory));
    }

    internal async Task<bool> RestoreWorkspaceAsync(string path)
    {
        var workspace = ClaudeWorkspace.Normalize(path);
        if (string.Equals(_engine.Workspace, workspace, StringComparison.OrdinalIgnoreCase)) return false;
        _engine.Workspace = workspace;
        CurrentRoute = _chatRoute = "/";
        var items = await _engine.RequestAsync("history/list", new JObject());
        if (_engine.Workspace != workspace) return false;
        var previous = (string?)_state[LastChatKeyFor(workspace)] ?? (string?)_state[LastChatKey];
        if (previous == "") return true;
        var chats = items.OfType<JObject>().Where(item => Guid.TryParse((string?)item["id"], out _)).ToList();
        var chat = chats.FirstOrDefault(item => (string?)item["id"] == previous) ?? chats.FirstOrDefault();
        if (chat != null) CurrentRoute = _chatRoute = "/local/" + (string)chat["id"]!;
        return true;
    }

    private static string LastChatKeyFor(string workspace) => LastChatKey + ":" + workspace.ToUpperInvariant();

    private string Root
    {
        get
        {
            var configured = (string?)_state["claude-directory"];
            if (!string.IsNullOrWhiteSpace(configured))
            {
                if (!Path.IsPathRooted(configured) || !Directory.Exists(configured))
                    throw new DirectoryNotFoundException(ClaudeLanguage.T("checkDir"));
                return configured!;
            }
            return _workspaceDirectory;
        }
    }

    public Task HandleAsync(JObject message)
    {
        var type = (string?)message["type"] ?? "";
        RuntimeDiagnostics.Write(type, _state);
        if (type is "fetch" or "mcp-request" or "thread-prewarm-start")
        {
            return HandleRequestAsync(message, type == "fetch");
        }
        return HandleEventAsync(message, type);
    }

    private async Task HandleEventAsync(JObject message, string type)
    {
        var key = (string?)message["key"] ?? "";
        switch (type)
        {
            case "cancel-fetch":
                if (_suggestions.TryGetValue((string?)message["requestId"] ?? "", out var running)) running.Cancel();
                break;
            case "webview-ready":
            case "ready":
                _post(VisualStudioTheme.Capture().ToMessage());
                PostComposerBehavior();
                _viewReady = true;
                if (_notice is { } notice) ShowNotice(notice);
                break;
            case "claude-notice":
                RuntimeDiagnostics.Notice((string?)message["level"], (string?)message["text"]);
                break;
            case "workbench-command":
                try { await RunCommandAsync(message); }
                catch (Exception ex) { ShowCommandMessage(ex.Message); }
                break;
            case "persisted-atom-sync-request":
                _post(new JObject { ["type"] = "persisted-atom-sync", ["state"] = new JObject(_state.Properties().Where(p => !p.Name.StartsWith("claude-", StringComparison.Ordinal))) });
                break;
            case "persisted-atom-update":
                var value = (bool?)message["deleted"] == true ? null : message["value"];
                if (key.StartsWith("claude-", StringComparison.Ordinal)) return;
                if (key == "agent-mode-by-host-id" && (string?)value?["local"] != "full-access")
                    FullAccess.Revoke();
                await SaveAsync(key, value);
                _post(new JObject { ["type"] = "persisted-atom-updated", ["key"] = key, ["value"] = value, ["deleted"] = value == null });
                break;
            case "shared-object-set":
                _shared[key] = message["value"];
                break;
            case "shared-object-subscribe":
                if (_shared[key] != null)
                    _post(new JObject { ["type"] = "shared-object-updated", ["key"] = key, ["value"] = _shared[key] });
                break;
            case "claude-back-to-chat":
                CurrentRoute = _chatRoute;
                _post(new JObject { ["type"] = "navigate-to-route", ["path"] = CurrentRoute });
                break;
            case "show-settings":
            case "navigate-in-new-editor-tab":
            case "navigate-to-route":
                CurrentRoute = (string?)message["path"] ?? (type == "show-settings" ? "/settings" : "/");
                if (CurrentRoute == "/" || CurrentRoute.StartsWith("/local/", StringComparison.Ordinal))
                    _chatRoute = CurrentRoute;
                _post(new JObject { ["type"] = "navigate-to-route", ["path"] = CurrentRoute, ["state"] = message["state"] });
                break;
            case "claude-auth-request":
                await PostAccountAsync((bool?)message["refresh"] == true);
                break;
            case "claude-auth-login":
                var executable = (string?)_state["claude-executable"];
                if (string.IsNullOrWhiteSpace(executable)) executable = _cliPath;
                if (executable != null && File.Exists(executable) && Path.IsPathRooted(executable)
                    && string.Equals(Path.GetFileName(executable), "claude.exe", StringComparison.OrdinalIgnoreCase))
                {
                    Process.Start(new ProcessStartInfo(executable, "auth login") { UseShellExecute = true });
                }
                break;
            case "claude-quota-request":
                PostQuota();
                break;
            case "claude-quota-open":
                Process.Start(new ProcessStartInfo("https://claude.ai/settings/usage") { UseShellExecute = true });
                break;
            case "workbench-resource-request":
                _post(await ResourceMonitor.ReadAsync());
                break;

            case "resource-settings-request":
            case "resource-settings-set":
                _post(ResourceSettingsMessage.Handle(message));
                break;

            case "claude-settings-request":
                await FullAccess.RefreshSettingsAsync(_store, _state);
                var catalog = await _engine.RequestAsync("model/list", new JObject());
                _post(new JObject
                {
                    ["type"] = "claude-settings-state",
                    ["models"] = catalog["data"],
                    ["settings"] = new JObject(_state.Properties()
                        .Where(p => (p.Name.StartsWith("claude-", StringComparison.Ordinal) && p.Name != QuotaKey && !p.Name.StartsWith(LastChatKey, StringComparison.Ordinal)) || p.Name == "openOnStartup"))
                });
                break;
            case "claude-settings-set":
                if (key is ClaudeFullAccess.Setting or "claude-permission")
                {
                    await FullAccess.RefreshSettingsAsync(_store, _state);
                    if (JToken.DeepEquals(_state[key], message["value"])) break;
                    FullAccess.Revoke();
                    if (key == ClaudeFullAccess.Setting)
                    {
                        await SetChoiceAsync(key, message["value"], "request", "chat", "session", "persistent");
                        break;
                    }
                }
                if (key is "claude-model" or "claude-permission" or "claude-effort" or "claude-max-turns" or "claude-directory" or "claude-executable" or "claude-context" or "openOnStartup")
                {
                    if (key == "claude-model" || key == "claude-effort")
                    {
                        var model = key == "claude-model" ? message["value"] : null;
                        var effort = key == "claude-model" ? message["effort"] : message["value"];
                        await _modelSelection.SaveAsync((string?)model, (string?)effort);
                        RefreshModels();
                        break;
                    }
                    await SaveAsync(key, message["value"]);
                    if (key == "openOnStartup") break;
                    if (key == "claude-executable") await PostAccountAsync(true);
                    RefreshModels();
                }
                break;
            case "recent-history-request":
                _post(new JObject { ["type"] = "recent-history-response", ["requestId"] = message["requestId"], ["items"] = await _engine.RequestAsync("history/list", new JObject()), ["hasMore"] = false });
                break;
            default:
                if (type.EndsWith("-settings-request", StringComparison.Ordinal) || type.EndsWith("-settings-set", StringComparison.Ordinal))
                {
                    key = type.Substring(0, type.LastIndexOf('-'));
                    if (key is not ("diagnostic-settings" or "tooltip-settings" or "follow-up-suggestions-settings" or "ai-follow-up-suggestions-settings" or "shared-worker-settings")) break;
                    if (type.EndsWith("-set", StringComparison.Ordinal)) await SaveAsync(key, message["enabled"]);
                    var enabled = WebViewStateStore.IsEnabled(_state, key);
                    _post(new JObject { ["type"] = key + "-state", ["enabled"] = enabled });
                }
                break;
        }
    }

    private void PostComposerBehavior()
        => _post(new JObject { ["type"] = "composer-enter-behavior", ["value"] = ComposerBehavior });

    private void ShowCommandMessage(string text)
        => _post(new JObject { ["type"] = "workbench-command-message", ["text"] = text });

    // The worker can report a problem before the chat view exists. Keep it until the view is ready.
    internal void ShowNotice(string text)
    {
        RuntimeDiagnostics.Notice("warning", text);
        _notice = _viewReady ? null : text;
        if (_viewReady) ShowCommandMessage(text);
    }

    private async Task RunCommandAsync(JObject message)
    {
        var command = (string?)message["command"];
        var value = ((string?)message["value"])?.Trim();
        switch (command)
        {
            case "clear":
            case "new":
            case "reset":
                CurrentRoute = _chatRoute = "/";
                _post(new JObject { ["type"] = "new-chat" });
                _post(new JObject { ["type"] = "navigate-to-route", ["path"] = "/" });
                if (_engine.Workspace is { Length: > 0 } workspace)
                    await SaveAsync(LastChatKeyFor(workspace), new JValue(""));
                return;
            case "usage":
            case "status":
                _post(new JObject { ["type"] = "claude-usage-show" });
                return;
            case "help":
                ShowCommandMessage(ClaudeLanguage.T("commandHelp"));
                return;
            case "model" when !string.IsNullOrEmpty(value):
            case "effort" when !string.IsNullOrEmpty(value):
                await _modelSelection.SaveAsync(command == "model" ? value!.ToLowerInvariant() : null,
                    command == "effort" ? value!.ToLowerInvariant() : null);
                RefreshModels();
                if (_chatRoute.StartsWith("/local/", StringComparison.Ordinal))
                {
                    await _engine.RequestAsync("thread/settings/update", new JObject { ["threadId"] = _chatRoute.Substring(7) });
                }
                else
                {
                    // A fresh composer has no thread to receive a settings notification.
                    _post(new JObject { ["type"] = "claude-reload-composer" });
                }
                return;
            case "model":
            case "effort":
            case "config":
            case "settings":
                await HandleEventAsync(new JObject(), "show-settings");
                return;
        }

        if (!_chatRoute.StartsWith("/local/", StringComparison.Ordinal) || !Guid.TryParse(_chatRoute.Substring(7), out var id))
            throw new InvalidOperationException(ClaudeLanguage.T("sessionMissing"));
        var args = new JObject { ["threadId"] = id.ToString("D") };
        switch (command)
        {
            case "rename" when !string.IsNullOrWhiteSpace(value):
                args["name"] = value;
                await _engine.RequestAsync("thread/name/set", args);
                break;
            case "compact":
                await _engine.RequestAsync("thread/compact/start", args);
                break;
            case "stop":
                if (_activeTurns.TryGetValue(id.ToString("D"), out var turn))
                {
                    args["turnId"] = turn.Id;
                    await _engine.RequestAsync("turn/interrupt", args);
                }
                break;
        }
    }

    private Task SaveAsync(string key, JToken? value)
    {
        if (string.IsNullOrEmpty(key)) return Task.CompletedTask;
        if (value == null) _state.Remove(key);
        else _state[key] = value.DeepClone();
        if (key == "composerEnterBehavior") PostComposerBehavior();
        return _store.SetAsync(key, value);
    }

    private async Task HandleRequestAsync(JObject message, bool fetch)
    {
        var request = message["request"] as JObject ?? new JObject();
        var response = new JObject { ["id"] = request["id"] };
        string? operation = null;
        try
        {
            if (fetch)
            {
                var url = (string?)message["url"] ?? "";
                if (!url.StartsWith(RpcPrefix, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException(ClaudeLanguage.T("local"));
                var body = (string?)message["body"];
                var parameters = string.IsNullOrWhiteSpace(body) ? new JObject() : JObject.Parse(body!);
                var method = url.Substring(RpcPrefix.Length).TrimEnd('/');
                operation = method == "send-cli-request-for-host" ? (string?)parameters["method"] : method;
                response["result"] = method == "generate-follow-up-suggestion"
                    ? await SuggestAsync((string?)message["requestId"] ?? "", parameters)
                    : await HostRequestAsync(method, parameters);
            }
            else
            {
                var method = (string?)request["method"] ?? "";
                operation = method;
                response["result"] = await EngineRequestAsync(method, request["params"] as JObject ?? new JObject());
            }
        }
        catch (Exception ex)
        {
            response["error"] = ex.Message;
            if (ex is not OperationCanceledException) RuntimeDiagnostics.Failed(ex, operation);
        }

        if (fetch)
        {
            var error = response["error"] != null;
            _post(new JObject
            {
                ["type"] = "fetch-response", ["requestId"] = message["requestId"],
                ["responseType"] = error ? "error" : "success", ["status"] = error ? 500 : 200,
                ["headers"] = new JObject { ["content-type"] = "application/json" },
                ["bodyJsonString"] = (response["result"] ?? response).ToString(Formatting.None)
            });
        }
        else
        {
            _post(new JObject { ["type"] = "mcp-response", ["hostId"] = "local", ["message"] = response });
        }
    }

    private async Task<JToken> SuggestAsync(string id, JObject parameters)
    {
        if (!WebViewStateStore.IsEnabled(_state, "ai-follow-up-suggestions-settings") ||
            !WebViewStateStore.IsEnabled(_state, "follow-up-suggestions-settings"))
            return new JObject { ["suggestion"] = null };

        using var source = new CancellationTokenSource();
        _suggestions[id] = source;
        try { return await SuggestionClient.GenerateAsync(Root, parameters, _state, source.Token); }
        finally { _suggestions.Remove(id); }
    }

    private async Task<JToken> EngineRequestAsync(string method, JObject args)
    {
        if (method is "turn/start" or "turn/steer")
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            if (method == "turn/steer" && (string?)args["threadId"] is { } id && _turnOptions.TryGetValue(id, out var options))
                foreach (var setting in options.Properties()) args[setting.Name] ??= setting.Value.DeepClone();
            await FullAccess.RefreshSettingsAsync(_store, _state);
            FullAccess.Authorize(args, _state, ConfirmFullAccess);
        }
        else if (method == "thread/settings/update")
        {
            FullAccess.UpdateMode(args, _state);
            if (args["model"] is { Type: JTokenType.String } || args["effort"] is { Type: JTokenType.String })
            {
                await _modelSelection.SaveAsync((string?)args["model"], (string?)args["effort"]);
                RefreshModels();
            }
        }
        else if (method == "thread/archive")
        {
            FullAccess.ForgetChat((string?)args["threadId"]);
        }
        if (method is "thread/start" or "thread/resume")
            await FullAccess.RefreshSettingsAsync(_store, _state);
        if (method == "turn/steer") return await ReplaceTurnAsync(args);
        if (method == "config/batchWrite") return await SaveModelSelectionAsync(args);
        if (method == "config/value/write" && (string?)args["keyPath"] is "model" or "model_reasoning_effort")
            return await SaveModelSelectionAsync(new JObject { ["edits"] = new JArray(args.DeepClone()) });
        return await SendEngineRequestAsync(method, args);
    }

    private static bool ConfirmFullAccess(string scope)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var duration = ClaudeLanguage.T(scope switch
        {
            "persistent" => "confirmPersistent",
            "session" => "scopeSession",
            "chat" => "scopeChat",
            _ => "scopeRequest"
        });
        var result = VsShellUtilities.ShowMessageBox(ServiceProvider.GlobalProvider,
            ClaudeLanguage.T("confirmFullAccess", duration), "Claude Workbench", OLEMSGICON.OLEMSGICON_WARNING,
            OLEMSGBUTTON.OLEMSGBUTTON_YESNO, OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_SECOND);
        return result == (int)System.Windows.MessageBoxResult.Yes;
    }

    private async Task<JToken> SendEngineRequestAsync(string method, JObject args, bool attachmentsPrepared = false)
    {
        if (method == "turn/start" && !attachmentsPrepared) await Files.PrepareAttachmentsAsync(args);
        ClaudeShellTurnDiffs.Turn? snapshot = null;
        if (method == "turn/start" && ClaudeTurnAccess.CanEdit(args, _state)
            && (string?)args["threadId"] is { Length: > 0 } threadId && (string?)args["cwd"] is { Length: > 0 } cwd)
        {
            snapshot = await _snapshots.BeginAsync(threadId, cwd, CancellationToken.None);
        }

        try
        {
            var workspace = _engine.Workspace;
            if (method == "turn/start" && (string?)args["threadId"] is { } starting)
            {
                _turnOptions[starting] = new JObject
                {
                    ["model"] = args["model"], ["effort"] = args["effort"],
                    ["collaborationMode"] = args["collaborationMode"], ["sandboxPolicy"] = args["sandboxPolicy"]
                };
            }
            var result = await _engine.RequestAsync(method, args, method == "thread/start" ? Root : "");
            if (workspace != _engine.Workspace) return result;
            if (method is "thread/start" or "thread/resume" && FullAccess.RestoreMode(args, _state))
            {
                result["sandbox"] = new JObject { ["type"] = "dangerFullAccess" };
                result["approvalPolicy"] = "never";
            }
            if (method is "thread/resume" or "turn/start" && (string?)args["threadId"] is { Length: > 0 } id)
            {
                _chatRoute = "/local/" + Uri.EscapeDataString(id);
                if (!CurrentRoute.StartsWith("/settings", StringComparison.Ordinal)) CurrentRoute = _chatRoute;
                if (!string.IsNullOrEmpty(workspace))
                {
                    var key = LastChatKeyFor(workspace!);
                    if ((string?)_state[key] != id) await SaveAsync(key, new JValue(id));
                }
            }
            return result;
        }
        catch
        {
            _snapshots.Stop(snapshot);
            throw;
        }
    }

    // Claude Code runs one process per turn. Finish the interrupted turn before
    // capturing the next Git snapshot or starting the next Claude process.
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "VSTHRD003:Avoid awaiting foreign Tasks",
        Justification = "The worker notification completes this signal asynchronously on the UI thread.")]
    private async Task<JToken> ReplaceTurnAsync(JObject args)
    {
        var threadId = (string?)args["threadId"] ?? "";
        if (!_activeTurns.TryGetValue(threadId, out var current) || current.Id != (string?)args["expectedTurnId"]
            || !_replacingTurns.Add(threadId))
            throw new InvalidOperationException(ClaudeLanguage.T("turnChanged"));

        try
        {
            await Files.PrepareAttachmentsAsync(args);
            var interruption = await _engine.RequestAsync("turn/interrupt", new JObject
            {
                ["threadId"] = threadId, ["turnId"] = current.Id, ["replacementInput"] = args["input"]
            });
            if ((bool?)interruption["accepted"] != true) throw new InvalidOperationException(ClaudeLanguage.T("turnChanged"));
            await current.Completion.Task;
            var thread = await _engine.RequestAsync("thread/read", new JObject { ["threadId"] = threadId });
            args["cwd"] = thread["thread"]?["cwd"];
            var result = await SendEngineRequestAsync("turn/start", args, attachmentsPrepared: true);
            return new JObject { ["turnId"] = result["turn"]?["id"] };
        }
        finally
        {
            _replacingTurns.Remove(threadId);
        }
    }

    private async Task<JToken> SaveModelSelectionAsync(JObject args)
    {
        if (args["edits"] is not JArray edits || edits.Count == 0)
            throw new InvalidOperationException(ClaudeLanguage.T("missingModel"));

        string? model = null;
        string? effort = null;
        foreach (var edit in edits)
        {
            switch ((string?)edit["keyPath"])
            {
                case "model":
                    model = (string?)edit["value"];
                    break;
                case "model_reasoning_effort":
                    effort = (string?)edit["value"];
                    break;
                default:
                    throw new InvalidOperationException(ClaudeLanguage.T("unsupported"));
            }
        }

        await _modelSelection.SaveAsync(model, effort);
        RefreshModels();
        return new JObject { ["status"] = "ok" };
    }

    private void OnNotification(JObject message)
    {
        var method = (string?)message["method"] ?? "";
        if (method == "runtime/disconnected")
        {
            foreach (var active in _activeTurns.ToArray())
                OnNotification(new JObject
                {
                    ["type"] = "mcp-notification", ["hostId"] = "local", ["method"] = "turn/completed",
                    ["params"] = new JObject
                    {
                        ["threadId"] = active.Key,
                        ["turn"] = new JObject { ["id"] = active.Value.Id, ["status"] = "failed",
                            ["error"] = new JObject { ["message"] = ClaudeLanguage.T("workerEnd") } }
                    }
                });
            return;
        }
        if (method == "runtime/ready")
        {
            _cliPath = (string?)message["params"]?["executable"];
            RuntimeDiagnostics.SetExecutable(_cliPath ?? "");
            return;
        }
        RuntimeDiagnostics.Write(method, _state);
        if (method == "runtime/notice")
        {
            ShowNotice((string?)message["params"]?["text"] ?? "");
            return;
        }
        if (method == "runtime/quota" && message["params"] is JObject limits)
        {
            UpdateQuotaAsync(limits).FileAndForget("ClaudeVsix/Quota");
            return;
        }
        var parameters = message["params"];
        _snapshots.ObserveAsync(method, parameters).FileAndForget("ClaudeVsix/Snapshot");
        if ((string?)parameters?["threadId"] is { } thread && (string?)parameters["turn"]?["id"] is { } turn)
        {
            if (method == "turn/started")
                _activeTurns[thread] = (turn, new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously));
            else if (method == "turn/completed" && _activeTurns.TryGetValue(thread, out var current) && current.Id == turn)
            {
                _activeTurns.Remove(thread);
                _turnOptions.Remove(thread);
                current.Completion.TrySetResult(true);
            }
        }
        _post(message);
    }

    private async Task PostAccountAsync(bool refresh)
    {
        var response = new JObject { ["type"] = "claude-auth-state" };
        try
        {
            var status = await _engine.RequestAsync("account/read", new JObject { ["refresh"] = refresh });
            response["loggedIn"] = status["loggedIn"];
            response["account"] = status["account"];
            _signedIn = (bool?)status["loggedIn"] == true;
            if (_signedIn && !_quotaPolling && !_quotaLifetime.IsCancellationRequested)
            {
                _quotaPolling = true;
                PollQuotaAsync(_quotaLifetime.Token).FileAndForget("ClaudeVsix/PollQuota");
            }
        }
        catch (Exception ex)
        {
            response["error"] = ex.Message;
        }
        _post(response);
        if (refresh) RefreshModels();
    }

    private void RefreshModels()
    {
        _post(new JObject { ["type"] = "query-cache-invalidate", ["queryKey"] = new JArray("config") });
        _post(new JObject { ["type"] = "query-cache-invalidate", ["queryKey"] = new JArray("user-saved-config") });
        _post(new JObject { ["type"] = "query-cache-invalidate", ["queryKey"] = new JArray("models", "list") });
        _post(new JObject { ["type"] = "claude-models-changed" });
    }

    private async Task PollQuotaAsync(CancellationToken cancellation)
    {
        try
        {
            while (!cancellation.IsCancellationRequested)
            {
                var started = DateTime.UtcNow;
                if (_signedIn)
                {
                    try
                    {
                        await _store.RefreshQuotaAsync(async () =>
                        {
                            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellation);
                            var limits = await _engine.RequestAsync("account/usage", new JObject());
                            if (_signedIn && !cancellation.IsCancellationRequested && limits is JObject data && data.HasValues)
                                await UpdateQuotaAsync(data);
                        }, cancellation);
                        var shared = await _store.GetAsync(QuotaKey);
                        if (_signedIn && !cancellation.IsCancellationRequested && shared is JObject snapshot)
                            await UpdateQuotaAsync(snapshot, save: false);
                    }
                    catch (Exception) when (!cancellation.IsCancellationRequested)
                    {
                        RuntimeDiagnostics.Write("quota-refresh-failed", _state);
                    }
                }
                var remaining = TimeSpan.FromMinutes(5) - (DateTime.UtcNow - started);
                if (remaining > TimeSpan.Zero) await Task.Delay(remaining, cancellation);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
    }

    private Task UpdateQuotaAsync(JObject limits, bool save = true)
    {
        var quota = _state[QuotaKey] as JObject ?? new JObject();
        foreach (var window in limits.Properties())
        {
            if (window.Value is not JObject data || data["updatedAt"]?.Type != JTokenType.Integer) continue;
            if ((long)data["updatedAt"]! >= ((long?)quota[window.Name]?["updatedAt"] ?? 0))
                quota[window.Name] = window.Value.DeepClone();
        }
        _state[QuotaKey] = quota;
        PostQuota();
        return save ? _store.SetAsync(QuotaKey, quota) : Task.CompletedTask;
    }

    private void PostQuota()
    {
        _post(new JObject { ["type"] = "claude-quota-state", ["limits"] = _state[QuotaKey] ?? new JObject() });
    }

    private async Task ShowDiffAsync(string threadId, string turnId, string root, string diff, ClaudeDiffArtifactController.PatchIndex patch)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        if (ReviewDelivery == "inline")
        {
            _post(new JObject
            {
                ["type"] = "mcp-notification", ["hostId"] = "local", ["method"] = "turn/diff/updated",
                ["params"] = new JObject { ["threadId"] = threadId, ["turnId"] = turnId, ["diff"] = diff }
            });
            return;
        }
        _diffs.Show(threadId, patch, root);
    }

    private async Task<JToken> SaveHostSelectionAsync(JToken selection)
    {
        await _modelSelection.SaveAsync((string?)selection["model"], (string?)(selection["effort"] ?? selection["reasoningEffort"]));
        RefreshModels();
        return new JObject();
    }

    private Task<JToken> HostRequestAsync(string method, JObject args)
    {
        var key = (string?)args["key"] ?? "";
        if (key.StartsWith("chatgpt.", StringComparison.Ordinal)) key = key.Substring("chatgpt.".Length);
        switch (method)
        {
            case "pick-files":
            case "pick-file":
                return Task.FromResult(Files.Pick(args, method == "pick-files"));
            case "read-dropped-image":
                return Files.PreviewImageAsync(args);
            case "read-file-binary":
                return Files.ReadBinaryAsync(args);
            case "read-file-metadata":
                return Task.FromResult<JToken>(ClaudeFilePicker.Metadata(args));
            case "paths-exist":
                var paths = args["paths"] as JArray ?? new JArray();
                return Task.FromResult<JToken>(new JObject
                {
                    ["existingPaths"] = new JArray(paths.Values<string>().Where(path => File.Exists(path) || Directory.Exists(path)))
                });
            case "git-origins":
                return GetOriginsAsync(args, Root);
            case "active-workspace-roots":
            case "workspace-root-options":
                var root = Root;
                return Task.FromResult<JToken>(new JObject { ["roots"] = root.Length > 0 ? new JArray(root) : new JArray(),
                    ["labels"] = new JObject { [root] = Path.GetFileName(root) } });
            case "extension-info":
                return Task.FromResult<JToken>(new JObject { ["appName"] = "Claude", ["displayName"] = "Claude Workbench", ["name"] = "Claude",
                    ["version"] = ClaudeVersion.Value, ["extensionVersion"] = ClaudeVersion.Value, ["host"] = "visual-studio-2026" });
            case "codex-home":
                var home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
                return Task.FromResult<JToken>(new JObject { ["path"] = home, ["codexHome"] = home });
            case "home-directory":
                var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                return Task.FromResult<JToken>(new JObject { ["path"] = user, ["homeDirectory"] = user });
            case "os-info":
                return Task.FromResult<JToken>(new JObject { ["platform"] = "win32", ["arch"] = "x64", ["homedir"] = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ["tmpdir"] = Path.GetTempPath() });
            case "locale-info":
                return Task.FromResult<JToken>(new JObject { ["ideLocale"] = ClaudeLanguage.Resolve(ClaudeLanguage.Preference(_state)), ["systemLocale"] = CultureInfo.CurrentUICulture.Name });
            case "get-settings":
            case "get-configuration":
                var values = new JObject
                {
                    ["openOnStartup"] = (bool?)_state["openOnStartup"] != false,
                    ["localeOverride"] = ClaudeLanguage.Preference(_state),
                    ["composerEnterBehavior"] = ComposerBehavior, ["reviewDelivery"] = ReviewDelivery,
                    ["followUpQueueMode"] = FollowUpMode, ["includeIdeContext"] = (bool?)_state["claude-context"] != false,
                    ["showContextWindowUsage"] = (bool?)_state["showContextWindowUsage"] == true
                };
                return Task.FromResult<JToken>(new JObject { ["config"] = values, ["values"] = values });
            case "get-setting":
                if (key == "includeIdeContext") return Task.FromResult<JToken>(new JObject { ["value"] = (bool?)_state["claude-context"] != false });
                if (key == "showContextWindowUsage") return Task.FromResult<JToken>(new JObject { ["value"] = (bool?)_state[key] == true });
                if (key == "followUpQueueMode") return Task.FromResult<JToken>(new JObject { ["value"] = FollowUpMode });
                if (key == "reviewDelivery") return Task.FromResult<JToken>(new JObject { ["value"] = ReviewDelivery });
                if (key == "composerEnterBehavior") return Task.FromResult<JToken>(new JObject { ["value"] = ComposerBehavior });
                if (key == "openOnStartup") return Task.FromResult<JToken>(new JObject { ["value"] = (bool?)_state[key] != false });
                if (key == "localeOverride") return Task.FromResult<JToken>(new JObject { ["value"] = ClaudeLanguage.Preference(_state) });
                goto case "get-global-state";
            case "get-global-state":
                if (key == WebViewStateStore.QueuedFollowUpsKey) return ReadQueueAsync();
                if (key == "viewed2025-09-15-nux" || key == "viewed2025-09-15-apikey-auth-nux") return Task.FromResult<JToken>(new JObject { ["value"] = true });
                return Task.FromResult<JToken>(new JObject { ["value"] = _state[key] });
            case "set-setting":
                if (key == "localeOverride") return SetLanguageAsync((string?)args["value"]);
                if (key == "includeIdeContext") key = "claude-context";
                if (key is "claude-context" or "showContextWindowUsage" or "openOnStartup")
                {
                    if (args["value"]?.Type != JTokenType.Boolean) throw new InvalidOperationException(ClaudeLanguage.T("unsupported"));
                    return SaveSettingAsync(key, args["value"]);
                }
                if (key == "followUpQueueMode") return SetChoiceAsync(key, args["value"], "queue", "steer", "interrupt");
                if (key == "reviewDelivery") return SetChoiceAsync(key, args["value"], "inline", "detached");
                if (key == "composerEnterBehavior") return SetChoiceAsync(key, args["value"], "enter", "ctrlEnter");
                goto case "set-global-state";
            case "set-global-state":
                if (key == WebViewStateStore.QueuedFollowUpsKey)
                {
                    if (args["value"] is not JObject queues || args["changedConversations"] is not JArray ids)
                        throw new InvalidDataException(ClaudeLanguage.T("unsupported"));
                    return SaveQueueAsync(queues, ids);
                }
                if (!key.StartsWith("claude-", StringComparison.Ordinal)) return SaveSettingAsync(key, args["value"]);
                return Task.FromResult<JToken>(new JObject { ["ok"] = true });
            case "queued-follow-up-send-lock-acquire":
                var claim = SendLocks.Acquire(_sendLockOwner, (string?)args["conversationId"] ?? "",
                    (string?)args["messageId"] ?? "", (string?)args["lockId"] ?? "");
                return Task.FromResult<JToken>(new JObject { ["acquired"] = claim.Acquired, ["alreadySent"] = claim.AlreadySent });
            case "queued-follow-up-send-lock-release":
                var released = SendLocks.Release(_sendLockOwner, (string?)args["conversationId"] ?? "",
                    (string?)args["messageId"] ?? "", (string?)args["lockId"] ?? "", (bool?)args["sent"] == true);
                return Task.FromResult<JToken>(new JObject { ["released"] = released });
            case "list-pinned-threads":
                return Task.FromResult<JToken>(new JObject { ["threadIds"] = _state["pinnedThreadIds"] ?? new JArray() });
            case "set-pinned-threads-order":
                SaveAsync("pinnedThreadIds", args["threadIds"]).FileAndForget("ClaudeVsix/Pin");
                return Task.FromResult<JToken>(new JObject { ["threadIds"] = args["threadIds"] });
            case "ide-context":
                if ((bool?)_state["claude-context"] == false) return Task.FromResult<JToken>(new JObject { ["ideContext"] = new JObject() });
                return Task.FromResult<JToken>(_ideContext(Root));
            case "open-file":
                var file = (string?)args["path"];
                return Task.FromResult<JToken>(new JObject { ["success"] = file != null && _openFile(file, (int?)args["line"], (int?)args["column"]) });
            case "send-cli-request-for-host":
                return EngineRequestAsync((string?)args["method"] ?? "", args["params"] as JObject ?? new JObject());
            case "refresh-recent-conversations-for-host":
                return _engine.RequestAsync("thread/list", args, "");
            case "account-info":
                return _engine.RequestAsync("account/read", args, "");
            case "set-default-model-config-for-host":
            case "update-thread-settings-for-next-turn":
                return SaveHostSelectionAsync(args["threadSettings"] ?? args);
            case "read-config-for-host":
                return _engine.RequestAsync("config/read", args, "");
            case "get-config-requirements-for-host":
                return Task.FromResult<JToken>(new JObject { ["requirements"] = null });
            case "list-mcp-server-status":
                return Task.FromResult<JToken>(new JObject { ["data"] = new JArray() });
            default:
                return Task.FromResult<JToken>(new JObject());
        }
    }

    private async Task<JToken> ReadQueueAsync()
    {
        var queues = await _store.GetAsync(WebViewStateStore.QueuedFollowUpsKey) as JObject ?? new JObject();
        return new JObject { ["value"] = queues };
    }

    private async Task<JToken> SaveQueueAsync(JObject queues, JArray ids)
    {
        await _store.SetQueuedFollowUpsAsync(queues, ids.Values<string>().OfType<string>());
        return new JObject { ["ok"] = true };
    }

    private string FollowUpMode => (string?)_state["followUpQueueMode"] is "interrupt" or "steer" ? "steer" : "queue";

    private string ReviewDelivery => (string?)_state["reviewDelivery"] == "inline" ? "inline" : "detached";

    private string ComposerBehavior => WebViewStateStore.GetComposerEnterBehavior(_state);

    private async Task<JToken> SetChoiceAsync(string key, JToken? value, params string[] choices)
    {
        if (value?.Type != JTokenType.String || !choices.Contains((string)value!))
            throw new InvalidOperationException(ClaudeLanguage.T("unsupported"));
        return await SaveSettingAsync(key, value);
    }

    private async Task<JToken> SaveSettingAsync(string key, JToken? value)
    {
        await SaveAsync(key, value);
        return new JObject { ["ok"] = true };
    }

    private async Task<JToken> SetLanguageAsync(string? value)
    {
        var previous = ClaudeLanguage.Resolve(ClaudeLanguage.Preference(_state));
        var selected = ClaudeLanguage.Normalize(value);
        await Task.WhenAll(SaveAsync("language", new JValue(selected ?? "")), SaveAsync("localeOverride", null),
            SaveAsync("chatgpt.localeOverride", null));
        ClaudeLanguage.Selected = selected;
        var locale = ClaudeLanguage.Resolve(selected);
        if (locale != previous)
            _post(new JObject { ["type"] = "claude-language-changed", ["previous"] = previous, ["locale"] = locale });
        return new JObject { ["ok"] = true };
    }

    private async Task<JToken> GetOriginsAsync(JObject args, string directory)
    {
        return await _git.GetOriginsAsync(args, directory, CancellationToken.None);
    }

    public void Dispose()
    {
        _quotaLifetime.Cancel();
        SendLocks.ReleaseOwner(_sendLockOwner);
        foreach (var turn in _activeTurns.Values) turn.Completion.TrySetCanceled();
        _activeTurns.Clear();
        foreach (var source in _suggestions.Values.ToArray()) source.Cancel();
        _engine.Dispose();
        _snapshots.Dispose();
        _diffs.Dispose();
    }
}
