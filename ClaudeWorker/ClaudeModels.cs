using System.Diagnostics;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ClaudeWorker;

internal sealed class ClaudeModels
{
    private string? _executable;
    private DateTimeOffset _checkedAt;
    private bool _offersFable;

    internal void Invalidate() => _executable = null;

    internal async Task<JObject> ListAsync(JObject settings)
    {
        try
        {
            var executable = ClaudeClient.ResolveExecutable(settings);
            if (executable != _executable || DateTimeOffset.UtcNow - _checkedAt > TimeSpan.FromMinutes(5))
            {
                _offersFable = await OffersFableAsync(executable);
                _executable = executable;
                _checkedAt = DateTimeOffset.UtcNow;
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or JsonException
            or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Invalidate();
            _offersFable = false;
        }

        return BuildList((string?)settings["claude-model"], _offersFable, (string?)settings["claude-effort"] ?? "medium");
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
