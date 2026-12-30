using System.Diagnostics;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ClaudeWorker;

internal sealed class ClaudeAccount
{
    private string? _executable;
    private DateTimeOffset _checkedAt;
    private JObject? _status;
    private readonly SemaphoreSlim _gate = new(1, 1);

    internal async Task<JObject> ReadAsync(JObject settings, bool refresh)
    {
        var executable = ClaudeClient.ResolveExecutable(settings);
        var requested = DateTimeOffset.UtcNow;
        await _gate.WaitAsync();
        try
        {
            // Requests that waited for the same lookup share its result.
            var fresh = refresh ? _checkedAt >= requested : DateTimeOffset.UtcNow - _checkedAt < TimeSpan.FromSeconds(10);
            if (fresh && _status != null && executable == _executable) return (JObject)_status.DeepClone();
            return (JObject)(await LookUpAsync(executable)).DeepClone();
        }
        finally { _gate.Release(); }
    }

    private async Task<JObject> LookUpAsync(string executable)
    {
        using var process = Process.Start(new ProcessStartInfo(executable, "auth status --json")
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        }) ?? throw new InvalidOperationException(ClaudeLanguage.T("start"));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errors = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            await errors;
            if (process.ExitCode is not (0 or 1))
                throw new InvalidOperationException(ClaudeLanguage.T("auth"));
            _status = Parse(await output, DateTimeOffset.UtcNow);
            _checkedAt = DateTimeOffset.UtcNow;
            _executable = executable;
            return _status;
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            throw new TimeoutException(ClaudeLanguage.T("timeout"));
        }
    }

    internal static JObject Parse(string output, DateTimeOffset now)
    {
        using var reader = new JsonTextReader(new StringReader(output)) { DateParseHandling = DateParseHandling.DateTimeOffset };
        var status = JObject.Load(reader);
        if (status["loggedIn"]?.Type != JTokenType.Boolean)
            throw new InvalidDataException(ClaudeLanguage.T("invalidAuth"));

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
