using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ClaudeWorker;

internal static class AppServerProcess
{
    internal static async Task<int> RunAsync()
    {
        Console.InputEncoding = new System.Text.UTF8Encoding(false);
        using var shutdown = new CancellationTokenSource();
        var account = new ClaudeAccount();
        var models = new ClaudeModels(account);
        var engine = new ClaudeEngine(Post, models);
        try
        {
            Post(new JObject { ["jsonrpc"] = "2.0", ["method"] = "runtime/ready",
                ["params"] = new JObject { ["executable"] = ClaudeClient.FindExecutable() } });
        }
        catch (FileNotFoundException) { }
        try
        {
            while (await Console.In.ReadLineAsync() is { } line)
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
                        _ = PostUsageAsync(response, settings, shutdown.Token);
                        continue;
                    }
                    var refresh = (bool?)args["refresh"] == true;
                    if (method == "account/read" && refresh) models.Invalidate();
                    if (method is "config/read" or "thread/start" or "thread/resume" or "thread/read" or "turn/start"
                        && (string?)settings["claude-model"] == "fable" && !await models.IsFableAvailableAsync(settings))
                        settings["claude-model"] = "sonnet";
                    response["result"] = method switch
                    {
                        "account/read" => await account.ReadAsync(settings, refresh),
                        "model/list" => await models.ListAsync(settings),
                        _ => engine.Request(method, args, (string?)request["cwd"] ?? "", settings, (string?)request["workspace"])
                    };
                }
                catch (Exception ex)
                {
                    response["error"] = new JObject { ["code"] = -32000, ["message"] = ex.Message };
                }
                Post(response);
            }
            return 0;
        }
        finally
        {
            shutdown.Cancel();
            await engine.ShutdownAsync();
        }
    }

    private static async Task PostUsageAsync(JObject response, JObject settings, CancellationToken cancellation)
    {
        try { response["result"] = await ClaudeQuota.ReadUsageAsync(settings, cancellation); }
        catch (Exception) { response["result"] = new JObject(); }
        if (!cancellation.IsCancellationRequested) Post(response);
    }

    private static void Post(JObject message) => Console.WriteLine(message.ToString(Formatting.None));
}
