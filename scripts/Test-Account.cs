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
Console.WriteLine("Claude account checks passed");
