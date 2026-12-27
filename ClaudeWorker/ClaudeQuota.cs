using System.Diagnostics;
using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ClaudeWorker;

internal static class ClaudeQuota
{
    internal static async Task<JObject> ReadUsageAsync(JObject settings, CancellationToken cancellation)
    {
        var start = ClaudeClient.CreateStartInfo(ClaudeClient.ResolveExecutable(settings),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "--print --verbose --input-format stream-json --output-format stream-json --no-session-persistence --tools \"\" --strict-mcp-config");
        using var process = Process.Start(start) ?? throw new InvalidOperationException(ClaudeLanguage.T("start"));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        try
        {
            var errors = process.StandardError.ReadToEndAsync(token);
            await process.StandardInput.WriteLineAsync("""{"type":"control_request","request_id":"init","request":{"subtype":"initialize"}}""");
            await process.StandardInput.WriteLineAsync("""{"type":"control_request","request_id":"usage","request":{"subtype":"get_usage"}}""");
            process.StandardInput.Close();
            var limits = new JObject();
            while (await process.StandardOutput.ReadLineAsync(token) is { } line)
            {
                using var reader = new JsonTextReader(new StringReader(line)) { DateParseHandling = DateParseHandling.None };
                var message = JObject.Load(reader);
                if ((string?)message["type"] == "control_response" && (string?)message["response"]?["request_id"] == "usage")
                    limits = ParseUsage((JObject)message["response"]!);
            }
            await process.WaitForExitAsync(token);
            await errors;
            return process.ExitCode == 0 ? limits : new JObject();
        }
        finally
        {
            ClaudeClient.Stop(process);
        }
    }

    internal static JObject ParseUsage(JObject response)
    {
        var result = new JObject();
        if ((string?)response["subtype"] != "success" || response["response"]?["rate_limits"] is not JObject windows)
            return result;
        foreach (var name in new[] { "five_hour", "seven_day" })
        {
            if (windows[name] is not JObject window) continue;
            var percent = window["utilization_precise"] ?? window["utilization"];
            if (percent?.Type is not (JTokenType.Integer or JTokenType.Float)) continue;
            var value = (double)percent;
            if (!double.IsFinite(value) || value < 0 || value > 100) continue;
            var data = new JObject { ["percent"] = value, ["updatedAt"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds() };
            if (window["resets_at"]?.Type == JTokenType.Date)
                data["resetsAt"] = ((DateTimeOffset)window["resets_at"]!).ToUnixTimeSeconds();
            else if (window["resets_at"]?.Type == JTokenType.String &&
                DateTimeOffset.TryParse((string?)window["resets_at"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var reset))
                data["resetsAt"] = reset.ToUnixTimeSeconds();
            result[name] = data;
        }
        return result;
    }

    internal static JObject Parse(JObject info)
    {
        var result = new JObject();
        var overage = (string?)info["overageStatus"] ?? (string?)info["unifiedWindows"]?["overage"]?["status"];
        if (overage is "allowed" or "allowed_warning" or "rejected") result["overageStatus"] = overage;
        var windows = info["unifiedWindows"] as JObject;
        var primary = info["rateLimitType"]?.Type == JTokenType.String ? (string?)info["rateLimitType"] : null;
        foreach (var name in new[] { "five_hour", "seven_day" })
        {
            var window = windows?[name] as JObject;
            if (window == null && name == primary) window = info;
            if (window == null) continue;

            var status = window["status"]?.Type == JTokenType.String ? (string?)window["status"] : null;
            var fraction = window["utilization"];
            var reset = window["resetsAt"];
            var data = new JObject();
            if (fraction?.Type is JTokenType.Float or JTokenType.Integer)
            {
                var value = (double)fraction;
                if (double.IsFinite(value) && value >= 0 && value <= 1)
                    data["percent"] = Math.Round(value * 100, 1, MidpointRounding.AwayFromZero);
            }
            if (reset?.Type == JTokenType.Integer && long.TryParse(reset.ToString(), out var seconds)
                && seconds > 0 && seconds <= DateTimeOffset.MaxValue.ToUnixTimeSeconds())
                data["resetsAt"] = seconds;
            if (status is "allowed_warning" or "rejected") data["warning"] = true;
            if (data.HasValues)
            {
                data["updatedAt"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                result[name] = data;
            }
        }
        return result;
    }
}
