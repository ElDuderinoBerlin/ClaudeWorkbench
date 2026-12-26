using Newtonsoft.Json.Linq;

namespace ClaudeWorker;

internal static class ClaudeQuota
{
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
