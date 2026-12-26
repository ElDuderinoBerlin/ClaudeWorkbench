using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ClaudeWorker;

internal static class AppServerProcess
{
    internal static async Task<int> RunAsync()
    {
        Console.InputEncoding = new System.Text.UTF8Encoding(false);
        var engine = new ClaudeEngine(Post);
        var account = new ClaudeAccount();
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
                    response["result"] = method == "account/read"
                        ? await account.ReadAsync(settings, (bool?)args["refresh"] == true)
                        : engine.Request(method, args, (string?)request["cwd"] ?? "", settings);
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
            await engine.ShutdownAsync();
        }
    }

    private static void Post(JObject message) => Console.WriteLine(message.ToString(Formatting.None));
}
