// Simulated Claude Code CLI for the worker tests. It sends no model request.
using System.Text.Json;
using System.Text.Json.Nodes;

var folder = Environment.GetEnvironmentVariable("FIXTURE_DIR") ?? throw new InvalidOperationException("FIXTURE_DIR is missing.");
var file = Path.Combine(folder, "fixture.json");
var fixture = File.Exists(file) ? JsonNode.Parse(File.ReadAllText(file))! : new JsonObject();
int Delay(string name) => (int?)fixture[name] ?? 0;
void Send(object message) => Console.WriteLine(JsonSerializer.Serialize(message));

var kind = args.FirstOrDefault() == "auth" ? "auth" : args.Contains("--no-session-persistence") ? "isolated" : "chat";
File.AppendAllText(Path.Combine(folder, $"{kind}-{Environment.ProcessId}.launch"), string.Join(" ", args));

if (kind == "auth")
{
    Thread.Sleep(Delay("authDelay"));
    Send(new { loggedIn = true, authMethod = "claude.ai", subscriptionType = "max" });
    return 0;
}
if (kind == "chat" && (string?)fixture["error"] is { } error)
{
    Console.Error.WriteLine(error);
    return 3;
}

var resume = Array.IndexOf(args, "--resume");
var session = resume >= 0 ? args[resume + 1] : Guid.NewGuid().ToString("D");
string? previous = null;
while (Console.ReadLine() is { } line)
{
    if (fixture["events"] is JsonArray events)
    {
        foreach (var entry in events) Send(entry!);
        Send(new { type = "result", subtype = "success", is_error = false, session_id = session, result = (string)fixture["result"]! });
        continue;
    }
    if (!args.Contains("--input-format"))
    {
        Send(new { type = "result", subtype = "success", session_id = session, result = "" });
        if (fixture["onlyEmpty"] == null)
            Send(new { type = "result", subtype = "success", session_id = session, result = "Reply to " + line });
        continue;
    }
    var message = JsonNode.Parse(line)!;
    if ((string?)message["type"] == "control_request")
    {
        Thread.Sleep(Delay("modelDelay"));
        Send(new { type = "control_response", response = new { request_id = (string?)message["request_id"], subtype = "success",
            response = new { models = new[] { new { value = "sonnet" }, new { value = "fable" } } } } });
        continue;
    }
    Send(new { type = "system", subtype = "init", session_id = session });
    Thread.Sleep(Delay("turnDelay"));
    var text = message["message"]!["content"]!.AsArray().Select(item => (string?)item!["text"]).FirstOrDefault(item => item != null);
    var id = (string?)message["uuid"];
    if (fixture["taskResults"] != null)
    {
        if (!Guid.TryParse(id, out _) || previous == id) return 7;
        Send(new { type = "system", subtype = "task_notification" });
        Send(new { type = "result", subtype = "success", session_id = session, result = " " });
        Send(new { type = "result", subtype = "success", session_id = session, user_message_uuids = Array.Empty<string>(), result = "task done" });
        var other = previous ?? Guid.NewGuid().ToString();
        Send(new { type = "result", subtype = "success", session_id = session, user_message_uuid = other, result = "stale" });
        Send(new { type = "result", subtype = "error", is_error = true, user_message_uuids = new[] { other }, result = "foreign error" });
        Thread.Sleep(100);
        Send(new { type = "result", subtype = "success", session_id = session,
            user_message_uuids = new[] { other, id }, result = "Reply to " + text });
        previous = id;
        continue;
    }
    Send(new { type = "result", subtype = "success", is_error = false, session_id = session,
        user_message_uuid = id, result = fixture["onlyEmpty"] != null ? " " : "Reply to " + text });
}
return 0;
