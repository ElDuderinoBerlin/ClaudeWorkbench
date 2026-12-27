using ClaudeWorkbench;
using Newtonsoft.Json.Linq;

namespace ClaudeWorker;

internal sealed class ClaudeEngine
{
    private readonly Action<JObject> _post;
    private readonly ClaudeModels _models;
    private readonly JObject _state;
    private string? _workspace;
    private readonly object _sync = new();
    private readonly string _historyPath;
    private readonly Dictionary<string, Task> _running = new();
    private readonly JObject _threads;
    private readonly Dictionary<string, CancellationTokenSource> _active = new();

    public ClaudeEngine(Action<JObject> post, ClaudeModels models, string? directory = null)
    {
        _post = post;
        _models = models;
        _state = new JObject();
        directory ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClaudeVsix");
        Directory.CreateDirectory(directory);
        _historyPath = Path.Combine(directory, "threads.json");
        _threads = File.Exists(_historyPath) ? JObject.Parse(File.ReadAllText(_historyPath)) : new JObject();
    }

    private static string Id() => Guid.NewGuid().ToString("D");
    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    private string Model => (string?)_state["claude-model"] ?? "sonnet";
    private string Effort => (string?)_state["claude-effort"] ?? "medium";
    private string Permission => (string?)_state["claude-permission"] ?? "read";
    private string Sandbox => Permission == "edit" ? "workspace-write" : "read-only";

    private JObject Config() => new()
    {
        ["model"] = Model, ["model_provider"] = "anthropic",
        ["model_reasoning_effort"] = Effort, ["approval_policy"] = "on-request", ["sandbox_mode"] = Sandbox
    };

    private JObject Options(string cwd) => new()
    {
        ["model"] = Model, ["modelProvider"] = "anthropic", ["reasoningEffort"] = Effort,
        ["approvalPolicy"] = "on-request",
        ["sandbox"] = Permission == "edit"
            ? new JObject
            {
                ["type"] = "workspaceWrite",
                ["writableRoots"] = new JArray(cwd),
                ["networkAccess"] = false,
                ["excludeTmpdirEnvVar"] = true,
                ["excludeSlashTmp"] = true
            }
            : new JObject { ["type"] = "readOnly" }
    };

    private JObject Thread(string id)
    {
        if (_threads[id] is JObject thread && ClaudeWorkspace.Matches(thread, _workspace)) return thread;
        throw new InvalidOperationException(ClaudeLanguage.T("sessionMissing"));
    }

    private IEnumerable<JObject> SavedThreads() => _threads.Properties().Select(item => (JObject)item.Value)
        .Where(item => item["turns"]?.HasValues == true || !string.IsNullOrWhiteSpace((string?)item["name"]));

    private IEnumerable<JObject> Threads() => SavedThreads()
        .Where(item => ClaudeWorkspace.Matches(item, _workspace))
        .OrderByDescending(item => (long?)item["updatedAt"]);

    public JArray History() => new(Threads().Select(item => new JObject
    {
        ["id"] = item["id"], ["threadId"] = item["id"], ["title"] = item["name"] ?? item["preview"],
        ["preview"] = item["preview"], ["cwd"] = item["cwd"], ["workspaceName"] = Path.GetFileName((string?)item["cwd"]),
        ["updatedAt"] = item["updatedAt"]
    }));

    public JToken Request(string method, JObject args, string root, JObject settings, string? workspace)
    {
        lock (_sync)
        {
            _workspace = workspace == null ? null : ClaudeWorkspace.Normalize(workspace);
            _state.RemoveAll();
            _state.Merge(settings);
            return Handle(method, args, root);
        }
    }

    private JToken Handle(string method, JObject args, string root)
    {
        var id = (string?)args["threadId"] ?? "";
        switch (method)
        {
            case "history/list":
                return History();
            case "initialize":
                return new JObject { ["protocolVersion"] = "1.0", ["serverCapabilities"] = new JObject(), ["userCapabilities"] = new JObject() };
            case "config/read":
                return new JObject { ["config"] = Config(), ["origins"] = new JObject(), ["layers"] = new JArray() };
            case "configRequirements/read":
                return new JObject { ["requirements"] = null };
            case "thread/list":
                return new JObject { ["data"] = new JArray(Threads().Select(thread => Summary(thread))), ["nextCursor"] = null };
            case "thread/loaded/list":
                return new JObject { ["data"] = new JArray(_active.Keys.Where(key => ClaudeWorkspace.Matches((JObject)_threads[key]!, _workspace))), ["nextCursor"] = null };
            case "thread/start":
                if (!Directory.Exists(root)) throw new InvalidOperationException(ClaudeLanguage.T("openWorkspace"));
                var thread = new JObject
                {
                    ["id"] = Id(), ["preview"] = "", ["cwd"] = root, ["workspace"] = _workspace, ["createdAt"] = Now(), ["updatedAt"] = Now(),
                    ["status"] = new JObject { ["type"] = "idle" }, ["modelProvider"] = "anthropic", ["source"] = "vscode",
                    ["cliVersion"] = ClaudeVersion.Value, ["turns"] = new JArray(), ["ephemeral"] = false
                };
                _threads[(string)thread["id"]!] = thread;
                var start = Options(root);
                start["thread"] = thread.DeepClone();
                Notify("thread/started", new JObject { ["thread"] = thread });
                return start;
            case "thread/read":
            case "thread/resume":
                var saved = Thread(id);
                var read = Options((string)saved["cwd"]!);
                read["thread"] = saved.DeepClone();
                return read;
            case "thread/settings/update":
                var cwd = (string)Thread(id)["cwd"]!;
                var settings = Options(cwd);
                settings["cwd"] = cwd;
                settings["effort"] = Effort;
                settings["collaborationMode"] = new JObject
                {
                    ["mode"] = Permission == "plan" ? "plan" : "default",
                    ["settings"] = new JObject { ["model"] = Model, ["reasoning_effort"] = Effort, ["developer_instructions"] = null }
                };
                Notify("thread/settings/updated", new JObject { ["threadId"] = id, ["threadSettings"] = settings });
                return new JObject();
            case "thread/name/set":
                Thread(id)["updatedAt"] = Now();
                Thread(id)["name"] = args["name"];
                Notify("thread/name/updated", new JObject { ["threadId"] = id, ["threadName"] = args["name"] });
                Save();
                return new JObject();
            case "thread/compact/start":
                var current = Thread(id);
                if (!Guid.TryParse((string?)current["sessionId"], out _))
                    throw new InvalidOperationException(ClaudeLanguage.T("sessionMissing"));
                StartTurn(current, new JObject
                {
                    ["input"] = new JArray(new JObject { ["type"] = "text", ["text"] = "/compact" }),
                    ["sandboxPolicy"] = new JObject { ["type"] = "readOnly" }
                });
                return new JObject();
            case "turn/start":
                return StartTurn(Thread(id), args);
            case "turn/interrupt":
                return InterruptTurn(id, args);
            case "hooks/list":
            case "skills/list":
            case "mcpServerStatus/list":
            case "plugin/list":
            case "thread/turns/list":
            case "app/list":
            case "collaborationMode/list":
            case "experimentalFeature/list":
                return new JObject { ["data"] = new JArray(), ["nextCursor"] = null };
            default:
                return new JObject();
        }
    }

    private static JObject Summary(JObject thread)
    {
        var copy = new JObject(thread.Properties().Where(property => property.Name != "turns"));
        copy["turns"] = new JArray();
        return copy;
    }

    private JObject InterruptTurn(string id, JObject args)
    {
        if (!_active.TryGetValue(id, out var source)) return new JObject { ["accepted"] = false };
        var turn = Thread(id)["turns"]?.Last;
        var turnId = (string?)turn?["id"];
        if ((string?)turn?["status"] != "inProgress" || ((string?)args["turnId"] is { } expected && turnId != expected))
            return new JObject { ["accepted"] = false };

        if (args["replacementInput"] is JArray input)
        {
            // Acknowledge the pending message before the renderer sees the interrupted turn.
            // Otherwise it restores the same message to the queue as a failed send.
            Notify("item/completed", new JObject
            {
                ["threadId"] = id, ["turnId"] = turnId,
                ["item"] = new JObject { ["id"] = Id(), ["type"] = "userMessage", ["content"] = input.DeepClone() }
            });
        }
        source.Cancel();
        return new JObject { ["accepted"] = true };
    }

    private JObject StartTurn(JObject thread, JObject args)
    {
        var id = (string)thread["id"]!;
        if (_active.ContainsKey(id)) throw new InvalidOperationException(ClaudeLanguage.T("active"));
        if (ClaudeTurnAccess.RequestsFullAccess(args, _state) && (bool?)args["fullAccessConfirmed"] != true)
            throw new InvalidOperationException(ClaudeLanguage.T("fullAccessCancelled"));
        var input = args["input"] as JArray ?? new JArray();
        var prompt = string.Join("\n", input.Select(item => (string?)item["text"]).Where(text => !string.IsNullOrWhiteSpace(text)));
        var attachments = args["attachmentData"] as JArray;
        if (prompt.Length == 0 && attachments?.Count is not > 0) throw new InvalidOperationException(ClaudeLanguage.T("empty"));
        // A follow-up may arrive before the first CLI process has announced its session.
        // In that case carry the original request into the replacement process.
        if (args["expectedTurnId"] is { } replaced && thread["sessionId"] == null &&
            (string?)thread["turns"]?.Last?["id"] == (string?)replaced &&
            thread["turns"]?.Last?["items"]?.First?["content"] is JArray original)
        {
            var previous = string.Join("\n", original.Select(item => (string?)item["text"]).Where(text => !string.IsNullOrWhiteSpace(text)));
            if (previous.Length > 0) prompt = previous + "\n\n" + prompt;
        }
        var turn = new JObject { ["id"] = Id(), ["status"] = "inProgress", ["items"] = new JArray(), ["error"] = null, ["startedAt"] = Now() };
        var user = new JObject { ["id"] = Id(), ["type"] = "userMessage", ["content"] = input.DeepClone() };
        if (args["attachments"] is JArray files) user["attachments"] = files.DeepClone();
        ((JArray)turn["items"]!).Add(user);
        ((JArray)thread["turns"]!).Add(turn);
        if ((string?)thread["preview"] == "")
            thread["preview"] = prompt.Length == 0
                ? (string?)attachments?.First?["title"] ?? ClaudeLanguage.T("images")
                : prompt.Substring(0, Math.Min(120, prompt.Length));
        thread["updatedAt"] = Now();
        var cancel = new CancellationTokenSource();
        _active.Add(id, cancel);
        _running[id] = RunAsync(thread, turn, prompt, args, cancel, (JObject)_state.DeepClone());
        return new JObject { ["turn"] = turn.DeepClone() };
    }

    private void ObserveQuota(JObject settings, JObject quota)
    {
        if ((string?)quota["overageStatus"] is { } status)
        {
            quota.Remove("overageStatus");
            if (_models.ObserveCredits(ClaudeClient.ResolveExecutable(settings), status))
                Notify("runtime/models-changed", new JObject());
        }
        if (quota.HasValues) Notify("runtime/quota", quota);
    }

    private async Task RunAsync(JObject thread, JObject turn, string prompt, JObject args, CancellationTokenSource cancel, JObject settings)
    {
        await Task.Yield();
        var id = (string)thread["id"]!;
        var turnId = (string)turn["id"]!;
        var assistant = new JObject { ["id"] = Id(), ["type"] = "agentMessage", ["text"] = "" };
        var mode = args["collaborationMode"] as JObject;
        var model = (string?)args["model"] ?? (string?)mode?["settings"]?["model"] ?? (string?)settings["claude-model"] ?? "sonnet";
        if (((string?)args["effort"] ?? (string?)mode?["settings"]?["reasoning_effort"]) is { } level)
            settings["claude-effort"] = level;
        if ((string?)mode?["mode"] == "plan") settings["claude-permission"] = "plan";
        var directory = (string)thread["cwd"]!;
        Guid? session = Guid.TryParse((string?)thread["sessionId"], out var existing) ? existing : null;
        var writable = ClaudeTurnAccess.CanEdit(args, settings);
        var fullAccess = ClaudeTurnAccess.RequestsFullAccess(args, settings) && (bool?)args["fullAccessConfirmed"] == true;
        Notify("turn/started", new JObject { ["threadId"] = id, ["turn"] = turn });
        Notify("item/started", new JObject { ["threadId"] = id, ["turnId"] = turnId, ["item"] = assistant });
        var progress = new TextProgress(text => Notify("item/agentMessage/delta", new JObject
        {
            ["threadId"] = id, ["turnId"] = turnId, ["itemId"] = assistant["id"], ["delta"] = text
        }));
        try
        {
            var reply = await Task.Run(() => ClaudeClient.SendAsync(directory, prompt, model, writable, session, progress, cancel.Token, settings,
                onQuota: quota => ObserveQuota(settings, quota), attachments: args["attachmentData"] as JArray, fullAccess: fullAccess,
                onSession: activeSession =>
                {
                    lock (_sync) thread["sessionId"] = activeSession.ToString("D");
                }));
            if (prompt == "/compact" && reply.Text.StartsWith("Error: ", StringComparison.Ordinal))
                throw new InvalidOperationException(reply.Text);
            lock (_sync)
            {
                thread["sessionId"] = reply.Session.ToString("D");
                assistant["text"] = prompt == "/compact" && string.IsNullOrWhiteSpace(reply.Text)
                    ? ClaudeLanguage.T("compacted")
                    : reply.Text;
                turn["status"] = "completed";
            }
        }
        catch (Exception) when (cancel.IsCancellationRequested)
        {
            lock (_sync) turn["status"] = "interrupted";
        }
        catch (Exception ex)
        {
            lock (_sync)
            {
                turn["status"] = "failed";
                turn["error"] = new JObject { ["message"] = ex.Message };
            }
            assistant["text"] = ex.Message;
        }
        finally
        {
            lock (_sync)
            {
                turn["completedAt"] = Now();
                turn["durationMs"] = (Now() - (long)turn["startedAt"]!) * 1000;
                _running.Remove(id);
                _active.Remove(id);
                cancel.Dispose();
                ((JArray)turn["items"]!).Add(assistant);
                Notify("item/completed", new JObject { ["threadId"] = id, ["turnId"] = turnId, ["item"] = assistant });
                Notify("turn/completed", new JObject { ["threadId"] = id, ["turn"] = turn });
                Save();
            }
        }
    }

    private void Save()
    {
        var temp = _historyPath + "." + Id() + ".tmp";
        using var mutex = new Mutex(false, @"Local\ClaudeVsix.Threads");
        try { mutex.WaitOne(); }
        catch (AbandonedMutexException) { }
        try
        {
            var stored = File.Exists(_historyPath) ? JObject.Parse(File.ReadAllText(_historyPath)) : new JObject();
            // Another solution may have been opened while an earlier turn was running.
            foreach (var thread in SavedThreads())
            {
                var id = (string)thread["id"]!;
                if ((long?)stored[id]?["updatedAt"] > (long?)thread["updatedAt"]) continue;
                stored[id] = thread;
            }
            File.WriteAllText(temp, stored.ToString(Newtonsoft.Json.Formatting.None));
            File.Move(temp, _historyPath, true);
        }
        finally
        {
            mutex.ReleaseMutex();
            File.Delete(temp);
        }
    }

    private void Notify(string method, JObject args) => _post(new JObject
    {
        ["jsonrpc"] = "2.0", ["method"] = method, ["params"] = args
    });

    private sealed class TextProgress(Action<string> report) : IProgress<string>
    {
        public void Report(string text) => report(text);
    }

    public Task ShutdownAsync()
    {
        lock (_sync)
        {
            foreach (var source in _active.Values.ToArray()) source.Cancel();
            return Task.WhenAll(_running.Values);
        }
    }
}
