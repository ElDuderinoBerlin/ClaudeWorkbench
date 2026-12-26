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
    private bool _offersFable;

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
        => BuildList((string?)settings["claude-model"], await IsFableAvailableAsync(settings),
            (string?)settings["claude-effort"] ?? "medium");

    internal async Task<bool> IsFableAvailableAsync(JObject settings)
    {
        try
        {
            var executable = ClaudeClient.ResolveExecutable(settings);
            var status = await _account.ReadAsync(settings, false);
            bool creditsAvailable;
            lock (_creditsLock)
                creditsAvailable = HasCredits(executable);
            if (!EligibleForFable(status, creditsAvailable))
            {
                _executable = null;
                return false;
            }
            if (executable != _executable || DateTimeOffset.UtcNow - _checkedAt > TimeSpan.FromMinutes(5))
            {
                _offersFable = await OffersFableAsync(executable);
                _executable = executable;
                _checkedAt = DateTimeOffset.UtcNow;
            }
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException or JsonException
            or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Invalidate();
            _offersFable = false;
        }

        return _offersFable;
    }

    private static async Task<bool> OffersFableAsync(string executable)
    {
        var arguments = ClaudeClient.BuildArguments("default", false, null, new JObject(), suggestion: true)
            + " --input-format stream-json";
        var start = ClaudeClient.CreateStartInfo(executable, Environment.CurrentDirectory, arguments);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Claude Code konnte nicht starten.");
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
            return HasFable(message);
        }
        throw new InvalidDataException("Claude Code hat keine Modellliste geliefert.");
    }

    internal static bool HasFable(JObject message)
    {
        var models = message["response"]?["response"]?["models"] as JArray;
        return models?.OfType<JObject>().Any(model => (string?)model["value"] == "fable") == true;
    }

    internal static JObject BuildList(string? selected, bool offersFable, string effort)
    {
        var aliases = new List<string> { "sonnet", "opus", "haiku" };
        if (offersFable) aliases.Add("fable");
        if (selected == null || !aliases.Contains(selected)) selected = "sonnet";
        var models = new JArray();
        foreach (var model in aliases)
        {
            var name = char.ToUpperInvariant(model[0]) + model.Substring(1);
            models.Add(new JObject
            {
                ["id"] = model, ["model"] = model, ["displayName"] = "Claude " + name,
                ["description"] = "Claude " + name, ["hidden"] = false, ["isDefault"] = model == selected,
                ["inputModalities"] = new JArray("text"), ["defaultReasoningEffort"] = effort,
                ["supportedReasoningEfforts"] = new JArray(new[] { "low", "medium", "high" }.Select(level =>
                    new JObject { ["reasoningEffort"] = level, ["description"] = level }))
            });
        }
        return new JObject { ["data"] = models, ["nextCursor"] = null };
    }
}
