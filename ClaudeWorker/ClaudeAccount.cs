using System.Diagnostics;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ClaudeWorker;

internal sealed class ClaudeAccount
{
    private string? _executable;
    private DateTimeOffset _checkedAt;
    private JObject? _status;

    internal async Task<JObject> ReadAsync(JObject settings, bool refresh)
    {
        var executable = ClaudeClient.ResolveExecutable(settings);
        if (!refresh && _status != null && executable == _executable
            && DateTimeOffset.UtcNow - _checkedAt < TimeSpan.FromSeconds(10))
            return _status;

        using var process = Process.Start(new ProcessStartInfo(executable, "auth status --json")
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        }) ?? throw new InvalidOperationException("Claude Code konnte nicht starten.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errors = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            await errors;
            if (process.ExitCode is not (0 or 1))
                throw new InvalidOperationException("Claude Code konnte den Anmeldestatus nicht ermitteln.");
            _status = Parse(await output, DateTimeOffset.UtcNow);
            _checkedAt = DateTimeOffset.UtcNow;
            _executable = executable;
            return _status;
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            throw new TimeoutException("Die Prüfung der Claude-Anmeldung hat zu lange gedauert.");
        }
    }

    internal static JObject Parse(string output, DateTimeOffset now)
    {
        using var reader = new JsonTextReader(new StringReader(output)) { DateParseHandling = DateParseHandling.DateTimeOffset };
        var status = JObject.Load(reader);
        if (status["loggedIn"]?.Type != JTokenType.Boolean)
            throw new InvalidDataException("Claude Code hat keinen gültigen Anmeldestatus geliefert.");

        var expires = (DateTimeOffset?)status["loginExpiresAt"];
        var loggedIn = (bool)status["loggedIn"]! && !(expires <= now);
        var method = (string?)status["authMethod"];
        return new JObject
        {
            ["loggedIn"] = loggedIn,
            ["account"] = loggedIn ? new JObject
            {
                ["type"] = method is "api_key" or "api_key_helper" ? "apiKey" : "claude",
                ["authMethod"] = method,
                ["subscriptionType"] = status["subscriptionType"],
                ["planTier"] = status["planTier"]
            } : null,
            ["requiresOpenaiAuth"] = false
        };
    }
}
