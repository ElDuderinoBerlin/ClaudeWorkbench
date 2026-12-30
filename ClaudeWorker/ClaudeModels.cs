using System.Diagnostics;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ClaudeWorker;

internal sealed class ClaudeModels
{
    private readonly ClaudeAccount _account;
    private string? _executable;
    private DateTimeOffset _checkedAt;
    private JArray? _offered;
    private volatile bool _stale;
    private readonly SemaphoreSlim _gate = new(1, 1);

    internal ClaudeModels(ClaudeAccount account) => _account = account;

    internal void Invalidate() => _stale = true;

    // Overage status describes extra usage, not which models the signed-in CLI offers.
    internal static bool OffersFable(JObject status, JArray? offered)
        => (bool?)status["loggedIn"] == true && status["account"] is JObject
            && offered?.OfType<JObject>().Any(model => (string?)model["value"] == "fable"
                && (bool?)model["hidden"] != true && (bool?)model["available"] != false) == true;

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
            await _gate.WaitAsync();
            try
            {
                if (_stale || executable != _executable || DateTimeOffset.UtcNow - _checkedAt > TimeSpan.FromMinutes(5))
                {
                    _stale = false;
                    _offered = await ReadModelsAsync(executable);
                    _executable = executable;
                    _checkedAt = DateTimeOffset.UtcNow;
                }
            }
            finally { _gate.Release(); }
            return OffersFable(await _account.ReadAsync(settings, false), _offered);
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
