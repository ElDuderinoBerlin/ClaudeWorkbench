#:project ../ClaudeWorker/ClaudeWorker.csproj
#:property RuntimeIdentifier=win-x64
#:property SelfContained=true

using System.Reflection;
using Newtonsoft.Json.Linq;

var account = Type.GetType("ClaudeWorker.ClaudeAccount, ClaudeWorker", throwOnError: true)!;
var parse = account.GetMethod("Parse", BindingFlags.Static | BindingFlags.NonPublic)!;
var now = DateTimeOffset.Parse("2026-01-01T00:00:00Z");
JObject Read(string json) => (JObject)parse.Invoke(null, [json, now])!;

var signedIn = Read("""{"loggedIn":true,"authMethod":"claude.ai","subscriptionType":"pro","email":"example@example.org","loginExpiresAt":"2026-02-01T00:00:00Z"}""");
if ((bool?)signedIn["loggedIn"] != true || (string?)signedIn["account"]?["type"] != "claude"
    || (string?)signedIn["account"]?["subscriptionType"] != "pro" || signedIn.ToString().Contains("example@example.org"))
    throw new Exception("Incorrect subscription status or personal data exposed");
var apiKey = Read("""{"loggedIn":true,"authMethod":"api_key"}""");
if ((string?)apiKey["account"]?["type"] != "apiKey") throw new Exception("Expected API key login");
foreach (var json in new[] {
    """{"loggedIn":false,"authMethod":"none"}""",
    """{"loggedIn":true,"authMethod":"claude.ai","loginExpiresAt":"2025-12-31T23:59:59Z"}"""
})
{
    var status = Read(json);
    if ((bool?)status["loggedIn"] != false || status["account"]?.Type != JTokenType.Null)
        throw new Exception("Expired or missing login was accepted");
}
var catalog = Type.GetType("ClaudeWorker.ClaudeModels, ClaudeWorker", throwOnError: true)!;
var offersFable = catalog.GetMethod("OffersFable", BindingFlags.Static | BindingFlags.NonPublic)!;
bool Offers(JObject status, JArray? models) => (bool)offersFable.Invoke(null, [status, models])!;
var fable = JObject.Parse("""
{"value":"fable","resolvedModel":"claude-fable-5-2","displayName":"Fable 5.2","supportsEffort":true,
 "supportedEffortLevels":["low","medium","high","xhigh","max"]}
""");
var available = new JArray(fable);
var max = Read("""{"loggedIn":true,"authMethod":"claude.ai","subscriptionType":"max"}""");
foreach (var status in new[] { signedIn, max, apiKey })
{
    if (!Offers(status, available) || Offers(status, null) || Offers(status, new JArray())
        || Offers(status, JArray.Parse("""[{"value":"sonnet"}]"""))
        || Offers(status, JArray.Parse("""[{"value":"fable","hidden":true}]"""))
        || Offers(status, JArray.Parse("""[{"value":"fable","available":false}]""")))
        throw new Exception("Fable must follow the CLI catalog without requiring a previous turn or usage credits");
}
if (Offers(Read("""{"loggedIn":false}"""), available))
    throw new Exception("Signed-out Fable access");

var buildList = catalog.GetMethod("BuildList", BindingFlags.Static | BindingFlags.NonPublic)!;
foreach (var offered in new[] { false, true })
{
    var models = new JArray(new JObject { ["value"] = "sonnet" });
    if (offered) models.Add(fable.DeepClone());
    models[0]!["supportedEffortLevels"] = new JArray("low", "medium", "high", "xhigh", "max", "invalid");
    models.Add(new JObject { ["value"] = "haiku", ["supportedEffortLevels"] = new JArray("low", "medium") });
    var list = (JObject)buildList.Invoke(null, ["fable", Offers(signedIn, models), "max", models])!;
    var choices = list["data"]!.Children<JObject>().ToList();
    if (choices.Any(item => (string?)item["model"] == "fable") != offered
        || (string?)choices.Single(item => (bool)item["isDefault"]!)["model"] != (offered ? "fable" : "sonnet"))
        throw new Exception("Incorrect Fable availability or default");
    foreach (var choice in choices)
    {
        if (choice["inputModalities"] is not JArray modalities || !modalities.Values<string>().Contains("image")
            || !modalities.Values<string>().Contains("text"))
            throw new Exception($"Missing text or image support for {choice["model"]}");
    }
    if (offered && (string?)choices.Single(item => (string?)item["model"] == "fable")["defaultReasoningEffort"] != "max")
        throw new Exception("Fable lost its supported effort levels");
    var sonnet = choices.Single(item => (string?)item["model"] == "sonnet");
    var haiku = choices.Single(item => (string?)item["model"] == "haiku");
    if (sonnet["supportedReasoningEfforts"]!.Count() != 5 || (string?)sonnet["defaultReasoningEffort"] != "max"
        || haiku["supportedReasoningEfforts"]!.Count() != 2 || (string?)haiku["defaultReasoningEffort"] != "medium")
        throw new Exception("Incorrect model-specific effort levels");
}
var language = Type.GetType("ClaudeWorkbench.ClaudeLanguage, ClaudeWorker", true)!;
var strings = language.GetMethod("Strings", BindingFlags.Static | BindingFlags.NonPublic)!;
var preference = language.GetMethod("Preference", BindingFlags.Static | BindingFlags.NonPublic)!;
var client = Type.GetType("ClaudeWorker.ClaudeClient, ClaudeWorker", true)!;
var arguments = client.GetMethod("BuildArguments", BindingFlags.Static | BindingFlags.NonPublic)!;
var locales = new[] { "de-DE", "en-US", "es-ES", "fr-FR", "pt-BR" };
var translations = locales.Select(locale => (JObject)strings.Invoke(null, [locale])!).ToArray();
foreach (var entry in translations[0].Properties())
{
    if (translations.Any(map => string.IsNullOrWhiteSpace((string?)map[entry.Name])))
        throw new Exception($"Missing translation for {entry.Name}");
}
foreach (var (key, value, expected) in new[] {
    ("language", "de", "de-DE"), ("localeOverride", "fr_FR", "fr-FR"),
    ("chatgpt.localeOverride", "pt-BR", "pt-BR"), ("language", "es", "es-ES"), ("language", "en", "en-US")
})
{
    if ((string?)preference.Invoke(null, [new JObject { [key] = value }]) != expected)
        throw new Exception($"Incorrect locale for {key}");
}
var session = Guid.NewGuid();
foreach (var (model, effort) in new[] { ("sonnet", "medium"), ("opus", "xhigh"), ("haiku", "max"), ("fable", "xhigh") })
{
    var cli = (string)arguments.Invoke(null, [model, false, session, new JObject { ["claude-effort"] = effort }, false, false])!;
    if (!cli.Contains($"--model {model}") || !cli.Contains($"--effort {effort}") || !cli.Contains($"--resume {session:D}"))
        throw new Exception("The resumed session did not receive the selected model and effort");
}
var access = Type.GetType("ClaudeWorkbench.ClaudeTurnAccess, ClaudeWorker", true)!;
var request = JObject.Parse("""{"sandboxPolicy":{"type":"dangerFullAccess"}}""");
var settings = new JObject { ["claude-permission"] = "read" };
bool Full() => (bool)access.GetMethod("RequestsFullAccess", BindingFlags.Static | BindingFlags.NonPublic)!
    .Invoke(null, [request, settings])!;
string Flags(bool suggestion) => (string)arguments.Invoke(null, ["opus", true, session, settings, suggestion, Full()])!;
var full = Flags(false);
if (!Full() || full.Contains("--restricted") || !full.Contains("Read,Glob,Grep,Edit,Write,PowerShell,Bash,WebFetch,WebSearch")
    || !Flags(true).Contains("--restricted") || Flags(true).Contains("PowerShell"))
    throw new Exception("Full access or isolated request restrictions are incorrect");
request["collaborationMode"] = new JObject { ["mode"] = "plan" };
if (Full()) throw new Exception("Plan mode allowed full access");
request.Remove("collaborationMode");
request["sandboxPolicy"]!["type"] = "readOnly";
if (Full() || !Flags(false).Contains("--restricted") || Flags(false).Contains("PowerShell"))
    throw new Exception("Full access persisted into a restricted turn");
var attachmentMessage = client.GetMethod("BuildAttachmentMessage", BindingFlags.Static | BindingFlags.NonPublic)!;
const string data = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=";
var images = new JArray(new JObject { ["type"] = "image", ["url"] = "data:image/png;base64," + data });
foreach (var prompt in new[] { "", "Describe the image" })
{
    var json = (string)attachmentMessage.Invoke(null, [prompt, images])!;
    var message = JObject.Parse(json);
    var content = (JArray)message["message"]!["content"]!;
    if (!json.EndsWith("\n") || (string?)message["type"] != "user" || (string?)message["message"]?["role"] != "user"
        || content.Count != (prompt.Length == 0 ? 1 : 2) || (string?)content.Last?["source"]?["media_type"] != "image/png"
        || (string?)content.Last?["source"]?["data"] != data || (prompt.Length > 0 && (string?)content[0]["text"] != prompt))
        throw new Exception("Incorrect Claude image message");
}
var pdf = new JObject { ["type"] = "document", ["title"] = "Report.pdf", ["url"] = "data:application/pdf;base64,JVBERi0xLjQ=" };
var mixed = JObject.Parse((string)attachmentMessage.Invoke(null, ["Review", new JArray(pdf, images[0])])!);
var blocks = (JArray)mixed["message"]!["content"]!;
if (blocks.Count != 3 || (string?)blocks[1]["type"] != "document" || (string?)blocks[1]["title"] != "Report.pdf"
    || (string?)blocks[1]["source"]?["media_type"] != "application/pdf" || (string?)blocks[1]["source"]?["data"] != "JVBERi0xLjQ="
    || (string?)blocks[2]["type"] != "image")
    throw new Exception("Incorrect mixed PDF and image message");
var engineType = Type.GetType("ClaudeWorker.ClaudeEngine, ClaudeWorker", true)!;
var testDirectory = Directory.CreateTempSubdirectory("ClaudeWorkspace-");
try
{
    var legacyId = Guid.NewGuid().ToString("D");
    var file = Path.Combine(testDirectory.FullName, "threads.json");
    File.WriteAllText(file, new JObject
    {
        [legacyId] = new JObject { ["id"] = legacyId, ["cwd"] = testDirectory.FullName, ["name"] = "Legacy" }
    }.ToString());
    var first = Path.Combine(testDirectory.FullName, "First.sln");
    var second = Path.Combine(testDirectory.FullName, "Second.slnx");
    var other = Path.Combine(testDirectory.FullName, "Other");
    var notifications = new List<JObject>();
    object Open() => Activator.CreateInstance(engineType, (Action<JObject>)notifications.Add, testDirectory.FullName)!;
    var engine = Open();
    var requestThread = engineType.GetMethod("Request")!;
    JToken Send(string method, string workspace, JObject? input = null)
        => (JToken)requestThread.Invoke(engine, [method, input ?? new JObject(), testDirectory.FullName, new JObject(), workspace])!;
    var edit = new JObject { ["claude-permission"] = "edit" };
    var started = (JObject)requestThread.Invoke(engine, ["thread/start", new JObject(), testDirectory.FullName, edit, first])!;
    var id = (string)started["thread"]!["id"]!;
    var threadArgs = new JObject { ["threadId"] = id };
    void CheckWorkspacePolicy(JToken? policy)
    {
        if ((string?)policy?["type"] != "workspaceWrite" ||
            policy["writableRoots"] is not JArray roots || roots.Count != 1 ||
            (string?)roots[0] != testDirectory.FullName || (bool?)policy["networkAccess"] != false)
            throw new Exception("The composer needs the thread's writable roots to send a queued follow-up");
    }
    CheckWorkspacePolicy(started["sandbox"]);
    foreach (var method in new[] { "thread/read", "thread/resume", "thread/settings/update" })
    {
        var result = (JObject)requestThread.Invoke(engine, [method, threadArgs, "", edit, first])!;
        CheckWorkspacePolicy(method == "thread/settings/update"
            ? notifications.Last()["params"]?["threadSettings"]?["sandbox"] : result["sandbox"]);
    }
    if ((string?)Send("thread/resume", first, threadArgs)["sandbox"]?["type"] != "readOnly")
        throw new Exception("A read-only chat inherited edit access");
    Send("thread/name/set", first, new JObject { ["threadId"] = id, ["name"] = "First chat" });
    requestThread.Invoke(engine, ["thread/settings/update", new JObject { ["threadId"] = id }, testDirectory.FullName,
        new JObject { ["claude-model"] = "haiku", ["claude-effort"] = "high" }, first]);
    var update = notifications.Last();
    var selection = update["params"]?["threadSettings"];
    if ((string?)update["method"] != "thread/settings/updated" || (string?)selection?["model"] != "haiku"
        || (string?)selection?["effort"] != "high" || (string?)selection?["collaborationMode"]?["settings"]?["model"] != "haiku"
        || (string?)selection?["cwd"] != testDirectory.FullName)
        throw new Exception("The active composer received stale model settings");
    var active = (Dictionary<string, CancellationTokenSource>)engineType.GetField("_active", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(engine)!;
    var threads = (JObject)engineType.GetField("_threads", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(engine)!;
    var turns = (JArray)threads[id]!["turns"]!;
    turns.Add(new JObject { ["id"] = "active", ["status"] = "inProgress" });
    using var cancellation = new CancellationTokenSource();
    active[id] = cancellation;
    var replacement = new JObject
    {
        ["threadId"] = id, ["turnId"] = "old",
        ["replacementInput"] = new JArray(new JObject { ["type"] = "text", ["text"] = "Follow-up" })
    };
    if ((bool?)Send("turn/interrupt", first, replacement)["accepted"] != false || cancellation.IsCancellationRequested)
        throw new Exception("Stale replacement stopped another turn");
    replacement["turnId"] = "active";
    var before = notifications.Count;
    cancellation.Token.Register(() =>
    {
        if (notifications.Count != before + 1 || (string?)notifications.Last()["method"] != "item/completed"
            || !JToken.DeepEquals(notifications.Last()["params"]?["item"]?["content"], replacement["replacementInput"]))
            throw new Exception("Interrupted before acknowledging the replacement");
    });
    if ((bool?)Send("turn/interrupt", first, replacement)["accepted"] != true || !cancellation.IsCancellationRequested)
        throw new Exception("Active turn was not interrupted");
    active.Remove(id);
    turns.Clear();
    try
    {
        Send("thread/compact/start", first, new JObject { ["threadId"] = id });
        throw new Exception("Compaction started without a resumable session");
    }
    catch (TargetInvocationException ex) when (ex.InnerException is InvalidOperationException) { }
    engine = Open();
    if (Send("history/list", first.ToUpperInvariant()).Count() != 2 || Send("history/list", second).Count() != 1
        || Send("history/list", other).HasValues || Send("history/list", "").HasValues)
        throw new Exception("Conversation history was not scoped to the current workspace");
    if (Send("thread/list", first)["data"]!.Count() != 2 || Send("thread/list", second)["data"]!.Count() != 1)
        throw new Exception("Thread list leaked another solution");
    try
    {
        Send("thread/resume", second, new JObject { ["threadId"] = id });
        throw new Exception("A chat from another solution was resumed");
    }
    catch (TargetInvocationException ex) when (ex.InnerException is InvalidOperationException) { }
    if ((string?)Send("thread/resume", first, new JObject { ["threadId"] = id })["thread"]?["id"] != id)
        throw new Exception("The original chat could not be resumed");
}
finally
{
    File.Delete(Path.Combine(testDirectory.FullName, "threads.json"));
    testDirectory.Delete();
}
Console.WriteLine("Claude account, model, session, attachment, workspace and language checks passed");
