#:project ../ClaudeWorker/ClaudeWorker.csproj
#:property RuntimeIdentifier=win-x64
#:property SelfContained=true

using System.Reflection;
using Newtonsoft.Json.Linq;

var events = """
{"type":"system","subtype":"init","session_id":"53d6720f-a0b8-48a0-964b-d900ccacf08d"}
{"type":"rate_limit_event","rate_limit_info":{"rateLimitType":"five_hour","overageStatus":"allowed","unifiedWindows":{"five_hour":{"utilization":0.92,"resetsAt":1900000000,"status":"allowed_warning"},"seven_day":{"utilization":0.36,"resetsAt":1900100000},"seven_day_opus":{"utilization":0.8}}}}
{"type":"rate_limit_event","rate_limit_info":{"rateLimitType":"seven_day","utilization":0,"resetsAt":1900100000,"overageStatus":"rejected"}}
{"type":"rate_limit_event","rate_limit_info":{"rateLimitType":"five_hour","utilization":-1,"resetsAt":"invalid"}}
{"type":"rate_limit_event","rate_limit_info":{"rateLimitType":"five_hour","status":"rejected","resetsAt":1900000000}}
{"type":"result","subtype":"success","session_id":"53d6720f-a0b8-48a0-964b-d900ccacf08d","is_error":false,"result":"OK","structured_output":{"replacement":"  int a = 2;\n"}}
""";

var client = Type.GetType("ClaudeWorker.ClaudeClient, ClaudeWorker", throwOnError: true)!;
var method = client.GetMethod("ReadEventsAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
var received = new List<JObject>();
Guid? started = null;
var task = (Task)method.Invoke(null, [new StringReader(events), new Progress<string>(), (Action<JObject>)received.Add,
    (Action<Guid>)(session => started = session)])!;
await task;
if (started != Guid.Parse("53d6720f-a0b8-48a0-964b-d900ccacf08d")) throw new Exception("Missing active session");
var replyType = Type.GetType("ClaudeWorker.ClaudeReply, ClaudeWorker", throwOnError: true)!;
var replyTask = Type.GetType("System.Threading.Tasks.Task`1[[ClaudeWorker.ClaudeReply, ClaudeWorker]]", throwOnError: true)!;
var reply = replyTask.GetProperty("Result")!.GetValue(task)!;
if ((string?)replyType.GetProperty("Replacement")!.GetValue(reply) != "  int a = 2;\n")
    throw new Exception("Inline replacement lost whitespace or line endings");
if (received.Count != 3) throw new Exception("Unexpected quota event count");
var combined = received[0];
if ((string?)combined["overageStatus"] != "allowed") throw new Exception("Usage credit availability lost");
if ((int?)combined["five_hour"]?["percent"] != 92 || (bool?)combined["five_hour"]?["warning"] != true
    || (long?)combined["five_hour"]?["resetsAt"] != 1900000000)
    throw new Exception("Five-hour quota was not parsed correctly");
if ((int?)combined["seven_day"]?["percent"] != 36 || combined["seven_day_opus"] != null)
    throw new Exception("Unexpected weekly quota");
if ((string?)received[1]["overageStatus"] != "rejected") throw new Exception("Unavailable usage credits were ignored");
if ((int?)received[1]["seven_day"]?["percent"] != 0 || received[1]["five_hour"] != null)
    throw new Exception("Partial quota should preserve zero");
if ((bool?)received[2]["five_hour"]?["warning"] != true || received[2]["five_hour"]?["percent"] != null)
    throw new Exception("Missing quota cannot be inferred");
var quota = Type.GetType("ClaudeWorker.ClaudeQuota, ClaudeWorker", throwOnError: true)!;
var parse = quota.GetMethod("ParseUsage", BindingFlags.Static | BindingFlags.NonPublic)!;
var usage = (JObject)parse.Invoke(null, [JObject.Parse("""
{"subtype":"success","response":{"rate_limits":{"five_hour":{"utilization":10,"utilization_precise":9.3,"resets_at":"2030-03-17T12:00:00+01:00"},"seven_day":{"utilization":0},"seven_day_opus":{"utilization":80}}}}
""")])!;
if ((double?)usage["five_hour"]?["percent"] != 9.3 || (int?)usage["seven_day"]?["percent"] != 0 ||
    (long?)usage["five_hour"]?["resetsAt"] != DateTimeOffset.Parse("2030-03-17T11:00:00Z").ToUnixTimeSeconds() ||
    usage["seven_day_opus"] != null)
    throw new Exception("Incorrect background quota values");
if (((JObject)parse.Invoke(null, [JObject.Parse("""{"subtype":"error"}""")])!).HasValues)
    throw new Exception("Invalid usage response replaced the last limits");
Console.WriteLine("Quota stream and background usage checks passed");
