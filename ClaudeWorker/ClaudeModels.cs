using System.Diagnostics;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ClaudeWorker;

internal sealed class ClaudeModels
{
    private readonly ClaudeAccount _account;
    private string? _executable;
    private readonly object _creditsLock = new();
    private string? _creditExecutable;
    private DateTimeOffset _creditsCheckedAt;
    private DateTimeOffset _checkedAt;
    private JArray? _offered;

    internal ClaudeModels(ClaudeAccount account) => _account = account;

    internal void Invalidate()
    {
        _executable = null;
        lock (_creditsLock) _creditExecutable = null;
    }

    internal bool ObserveCredits(string executable, string status)
    {
        var available = status is "allowed" or "allowed_warning";
        lock (_creditsLock)
        {
            var changed = HasCredits(executable) != available;
            _creditExecutable = available ? executable : null;
            _creditsCheckedAt = DateTimeOffset.UtcNow;
            return changed;
        }
    }

    private bool HasCredits(string executable)
        => executable == _creditExecutable && DateTimeOffset.UtcNow - _creditsCheckedAt < TimeSpan.FromMinutes(5);

    internal static bool EligibleForFable(JObject status, bool creditsAvailable)
    {
        if ((bool?)status["loggedIn"] != true || status["account"] is not JObject account) return false;
        if ((string?)account["type"] == "apiKey") return true;
        var plan = ((string?)account["subscriptionType"])?.ToLowerInvariant();
        var tier = ((string?)account["planTier"])?.ToLowerInvariant();
        return plan is "max" or "ultra" or "enterprise_usage_based"
            || (plan is "team" or "enterprise" && tier is "premium" or "team_premium" or "enterprise_premium")
            || (creditsAvailable && plan is "pro" or "team" or "enterprise");
    }

    internal async Task<JObject> ListAsync(JObject settings)
    {
        var fable = await IsFableAvailableAsync(settings);
        return BuildList((string?)settings["claude-model"], fable, (string?)settings["claude-effort"] ?? "medium", _offered);
    }

    internal async Task<bool> IsFableAvailableAsync(JObject settings)
    {
        try
        {
            var executable = ClaudeClient.ResolveExecutable(settings);
            if (executable != _executable || DateTimeOffset.UtcNow - _checkedAt > TimeSpan.FromMinutes(5))
            {
                _offered = await ReadModelsAsync(executable);
                _executable = executable;
                _checkedAt = DateTimeOffset.UtcNow;
            }
            if (_offered?.OfType<JObject>().Any(model => (string?)model["value"] == "fable") != true) return false;
            var status = await _account.ReadAsync(settings, false);
            lock (_creditsLock)
                return EligibleForFable(status, HasCredits(executable));
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException or JsonException
            or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Invalidate();
            _offered = null;
            return false;
        }
    }

    private static async Task<JArray> ReadModelsAsync(string executable)
    {
        var arguments = ClaudeClient.BuildArguments("default", false, null, new JObject(), suggestion: true)
            + " --input-format stream-json";
        var start = ClaudeClient.CreateStartInfo(executable, Environment.CurrentDirectory, arguments);
        using var process = Process.Start(start) ?? throw new InvalidOperationException(ClaudeLanguage.T("start"));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var registration = timeout.Token.Register(() => ClaudeClient.Stop(process));
        process.BeginErrorReadLine();
        const string request = """{"type":"control_request","request_id":"models","request":{"subtype":"initialize"}}""";
        await process.StandardInput.WriteLineAsync(request.AsMemory(), timeout.Token);
        while (await process.StandardOutput.ReadLineAsync(timeout.Token) is { } line)
        {
            var message = JObject.Parse(line);
            if ((string?)message["type"] != "control_response" || (string?)message["response"]?["request_id"] != "models")
                continue;
            process.StandardInput.Close();
            await process.WaitForExitAsync(timeout.Token);
            return message["response"]?["response"]?["models"] as JArray
                ?? throw new InvalidDataException(ClaudeLanguage.T("models"));
        }
        throw new InvalidDataException(ClaudeLanguage.T("models"));
    }

    internal static JObject BuildList(string? selected, bool offersFable, string effort, JArray? offered)
    {
        var aliases = new List<string> { "sonnet", "opus", "haiku" };
        if (offersFable) aliases.Add("fable");
        if (selected == null || !aliases.Contains(selected)) selected = "sonnet";
        var models = new JArray();
        foreach (var model in aliases)
        {
            var name = char.ToUpperInvariant(model[0]) + model.Substring(1);
            var info = offered?.OfType<JObject>().FirstOrDefault(item => (string?)item["value"] == model);
            var supported = info?["supportedEffortLevels"] as JArray;
            var levels = supported == null
                ? new[] { "low", "medium", "high" }
                : supported.Values<string>().OfType<string>()
                    .Where(level => level is "low" or "medium" or "high" or "xhigh" or "max").Distinct().ToArray();
            if ((bool?)info?["supportsEffort"] == false) levels = Array.Empty<string>();
            var defaultLevel = levels.Contains(effort) ? effort : levels.Contains("medium") ? "medium" : levels.FirstOrDefault();
            models.Add(new JObject
            {
                ["id"] = model, ["model"] = model, ["displayName"] = "Claude " + name,
                ["description"] = "Claude " + name, ["hidden"] = false, ["isDefault"] = model == selected,
                ["inputModalities"] = new JArray("text", "image"), ["defaultReasoningEffort"] = defaultLevel,
                ["supportedReasoningEfforts"] = new JArray(levels.Select(level =>
                    new JObject { ["reasoningEffort"] = level, ["description"] = ClaudeLanguage.T(level) }))
            });
        }
        return new JObject { ["data"] = models, ["nextCursor"] = null };
    }
}
