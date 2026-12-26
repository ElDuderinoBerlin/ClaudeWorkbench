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
var eligible = catalog.GetMethod("EligibleForFable", BindingFlags.Static | BindingFlags.NonPublic)!;
foreach (var (plan, tier, credits, expected) in new[]
{
    ("free", "free", true, false), ("pro", "pro", false, false), ("pro", "pro", true, true),
    ("max", "max", false, true), ("ultra", "ultra", false, true), ("team", "standard", false, false),
    ("team", "premium", false, true), ("enterprise", "standard", true, true),
    ("enterprise", "premium", false, true), ("unknown", "", false, false)
})
{
    var status = Read(new JObject
    {
        ["loggedIn"] = true, ["authMethod"] = "claude.ai", ["subscriptionType"] = plan, ["planTier"] = tier
    }.ToString());
    if ((bool)eligible.Invoke(null, [status, credits])! != expected) throw new Exception($"Incorrect Fable access for {plan}/{tier}");
}
if (!(bool)eligible.Invoke(null, [apiKey, false])! || (bool)eligible.Invoke(null, [Read("""{"loggedIn":false}"""), true])!)
    throw new Exception("Incorrect Fable access for API or signed-out account");

var buildList = catalog.GetMethod("BuildList", BindingFlags.Static | BindingFlags.NonPublic)!;
foreach (var offered in new[] { false, true })
{
    var models = new JArray(new JObject { ["value"] = "sonnet" });
    if (offered) models.Add(new JObject { ["value"] = "fable" });
    models[0]!["supportedEffortLevels"] = new JArray("low", "medium", "high", "xhigh", "max", "invalid");
    models.Add(new JObject { ["value"] = "haiku", ["supportedEffortLevels"] = new JArray("low", "medium") });
    var list = (JObject)buildList.Invoke(null, ["fable", offered, "max", models])!;
    var choices = list["data"]!.Children<JObject>().ToList();
    if (choices.Any(item => (string?)item["model"] == "fable") != offered
        || (string?)choices.Single(item => (bool)item["isDefault"]!)["model"] != (offered ? "fable" : "sonnet"))
        throw new Exception("Incorrect Fable availability or default");
    var sonnet = choices.Single(item => (string?)item["model"] == "sonnet");
    var haiku = choices.Single(item => (string?)item["model"] == "haiku");
    if (sonnet["supportedReasoningEfforts"]!.Count() != 5 || (string?)sonnet["defaultReasoningEffort"] != "max"
        || haiku["supportedReasoningEfforts"]!.Count() != 2 || (string?)haiku["defaultReasoningEffort"] != "medium")
        throw new Exception("Incorrect model-specific effort levels");
}
Console.WriteLine("Claude account and model checks passed");
