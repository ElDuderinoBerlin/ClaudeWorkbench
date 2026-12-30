using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ClaudeWorker;

internal static class AppServerProcess
{
    internal static async Task<int> RunAsync()
    {
        Console.InputEncoding = new System.Text.UTF8Encoding(false);
        return await ServeAsync(Console.In, Console.Out, shared: false);
    }

    internal static async Task<int> ServeAsync(TextReader input, TextWriter output, bool shared)
    {
        using var shutdown = new CancellationTokenSource();
        using var pool = shared ? new ClaudeSessionPool() : null;
        var writer = TextWriter.Synchronized(output);
        void Post(JObject message)
        {
            if (shutdown.IsCancellationRequested) return;
            try { writer.WriteLine(message.ToString(Formatting.None)); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException) { shutdown.Cancel(); }
        }
        var account = new ClaudeAccount();
        var models = new ClaudeModels(account);
        var engine = new ClaudeEngine(Post) { Pool = pool };
        try
        {
            Post(new JObject { ["jsonrpc"] = "2.0", ["method"] = "runtime/ready",
                ["params"] = new JObject { ["executable"] = ClaudeClient.FindExecutable() } });
        }
        catch (FileNotFoundException) { }
        // Account and model lookups start the CLI and can take seconds. They run beside the
        // chat requests, which keep their order. An interrupt never waits for either.
        var chat = Task.CompletedTask;
        try
        {
            while (!shutdown.IsCancellationRequested && await input.ReadLineAsync() is { } line)
            {
                var response = new JObject { ["jsonrpc"] = "2.0" };
                try
                {
                    var request = JObject.Parse(line);
                    response["id"] = request["id"];
                    var method = (string?)request["method"] ?? throw new InvalidDataException("Missing method");
                    var args = request["params"] as JObject ?? new JObject();
                    var settings = request["settings"] as JObject ?? new JObject();
                    ClaudeLanguage.Selected = (string?)settings["language"];
                    if (method == "account/usage")
                    {
                        // A slow usage lookup must not block chat, cancellation or model changes.
                        _ = PostUsageAsync(response, settings, shutdown.Token, Post);
                        continue;
                    }
                    JToken Handle() => engine.Request(method, args, (string?)request["cwd"] ?? "", settings, (string?)request["workspace"]);
                    switch (method)
                    {
                        case "account/read":
                            var refresh = (bool?)args["refresh"] == true;
                            if (refresh) models.Invalidate();
                            _ = ReplyAsync(response, async () => await account.ReadAsync(settings, refresh), Post);
                            break;
                        case "model/list":
                            _ = ReplyAsync(response, async () => await models.ListAsync(settings), Post);
                            break;
                        case "turn/interrupt":
                            response["result"] = Handle();
                            Post(response);
                            break;
                        default:
                            var earlier = chat;
                            chat = ReplyAsync(response, async () =>
                            {
                                await earlier;
                                if (method is "config/read" or "thread/start" or "thread/resume" or "thread/read" or "turn/start"
                                    && (string?)settings["claude-model"] == "fable" && !await models.IsFableAvailableAsync(settings))
                                    settings["claude-model"] = "sonnet";
                                return Handle();
                            }, Post);
                            break;
                    }
                }
                catch (Exception ex)
                {
                    response["error"] = new JObject { ["code"] = -32000, ["message"] = ex.Message };
                    Post(response);
                }
            }
            return 0;
        }
        finally
        {
            shutdown.Cancel();
            await engine.ShutdownAsync();
        }
    }

    // Never faults, so a failed request cannot hold up the next one.
    private static async Task ReplyAsync(JObject response, Func<Task<JToken>> handle, Action<JObject> post)
    {
        try { response["result"] = await handle(); }
        catch (Exception ex) { response["error"] = new JObject { ["code"] = -32000, ["message"] = ex.Message }; }
        post(response);
    }

    private static async Task PostUsageAsync(JObject response, JObject settings, CancellationToken cancellation, Action<JObject> post)
    {
        try { response["result"] = await ClaudeQuota.ReadUsageAsync(settings, cancellation); }
        catch (Exception) { response["result"] = new JObject(); }
        if (!cancellation.IsCancellationRequested) post(response);
    }

}
