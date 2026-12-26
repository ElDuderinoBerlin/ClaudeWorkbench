using System.Diagnostics;
using System.Text;
using Newtonsoft.Json.Linq;

namespace ClaudeWorker;

internal static class ClaudeClient
{
    private static readonly UTF8Encoding Utf8 = new(false);

    public static string FindExecutable()
    {
        var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var candidates = new[]
        {
            Path.Combine(user, ".local", "bin", "claude.exe"),
            Path.Combine(appData, "npm", "node_modules", "@anthropic-ai", "claude-code", "bin", "claude.exe")
        };

        var paths = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';')
            .Select(path => path.Trim().Trim('"'))
            .Where(path => path.Length >= 3 && path[1] == ':' && path[2] == '\\')
            .Select(path => Path.Combine(path, "claude.exe"));

        return candidates.Concat(paths).FirstOrDefault(File.Exists)
            ?? throw new FileNotFoundException("Claude Code fehlt. Installiere die CLI und melde dich mit „claude auth login“ an.");
    }

    internal static string ResolveExecutable(JObject settings)
    {
        var executable = (string?)settings["claude-executable"];
        if (string.IsNullOrWhiteSpace(executable)) executable = FindExecutable();
        if (!Path.IsPathFullyQualified(executable) || !File.Exists(executable) || !string.Equals(Path.GetFileName(executable), "claude.exe", StringComparison.OrdinalIgnoreCase))
            throw new FileNotFoundException("Bitte den vollständigen Pfad zu claude.exe prüfen.");
        return executable;
    }

    internal static string BuildArguments(string model, bool allowEdits, Guid? session, JObject settings, bool suggestion = false)
    {
        if (model is not ("default" or "sonnet" or "opus" or "haiku" or "fable"))
        {
            throw new ArgumentException("Unbekanntes Modell.", nameof(model));
        }

        var tools = allowEdits ? "Read,Glob,Grep,Edit,Write" : "Read,Glob,Grep";
        var args = "--print --verbose --output-format stream-json --include-partial-messages"
            + " --restricted --strict-mcp-config --disallowedTools mcp__*"
            + (suggestion ? " --tools \"\" --no-session-persistence" : $" --tools {tools} --allowedTools {tools}");
        var effort = (string?)settings["claude-effort"];
        if (effort is "low" or "medium" or "high" or "xhigh" or "max") args += " --effort " + effort;
        if (int.TryParse((string?)settings["claude-max-turns"], out var limit) && limit is >= 1 and <= 100) args += " --max-turns " + limit;
        args += (string?)settings["claude-permission"] == "plan" ? " --permission-mode plan" : " --permission-mode dontAsk";
        if (model != "default") args += " --model " + model;
        if (session.HasValue) args += " --resume " + session.Value.ToString("D");
        return args;
    }

    public static async Task<ClaudeReply> SendAsync(
        string directory, string prompt, string model, bool allowEdits, Guid? session,
        IProgress<string> progress, CancellationToken cancellation, JObject settings, bool suggestion = false,
        Action<JObject>? onQuota = null, bool inlineEdit = false)
    {
        cancellation.ThrowIfCancellationRequested();
        var executable = ResolveExecutable(settings);
        var start = CreateStartInfo(executable, directory, BuildArguments(model, allowEdits, session, settings, suggestion));

        if (inlineEdit)
        {
            const string schema = """{"type":"object","properties":{"replacement":{"type":"string"}},"required":["replacement"],"additionalProperties":false}""";
            start.Arguments += " --json-schema \"" + schema.Replace("\"", "\\\"") + "\"";
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Claude Code konnte nicht starten.");
        using var registration = cancellation.Register(() => Stop(process));
        try
        {
            var errors = process.StandardError.ReadToEndAsync();
            var output = ReadEventsAsync(process.StandardOutput, progress, onQuota);
            var input = Utf8.GetBytes(prompt);
            await process.StandardInput.BaseStream.WriteAsync(input, 0, input.Length, cancellation).ConfigureAwait(false);
            process.StandardInput.Close();

            var reply = await output.ConfigureAwait(false);
            var stderr = await errors.ConfigureAwait(false);
            await process.WaitForExitAsync(cancellation).ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();
            if (reply == null || process.ExitCode != 0)
            {
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(stderr)
                    ? $"Claude Code hat die Anfrage ohne Ergebnis beendet (Code {process.ExitCode})."
                    : stderr.Trim());
            }

            return reply;
        }
        finally
        {
            Stop(process);
        }
    }

    internal static async Task<ClaudeReply?> ReadEventsAsync(TextReader output, IProgress<string> progress, Action<JObject>? onQuota)
    {
        ClaudeReply? reply = null;
        while (await output.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var message = JObject.Parse(line);
            switch ((string?)message["type"])
            {
                case "rate_limit_event":
                    if (onQuota != null && message["rate_limit_info"] is JObject info)
                    {
                        var quota = ClaudeQuota.Parse(info);
                        if (quota.HasValues) onQuota(quota);
                    }
                    break;
                case "stream_event":
                    var delta = message["event"]?["delta"];
                    if ((string?)delta?["type"] == "text_delta" && (string?)delta?["text"] is { } text)
                    {
                        progress.Report(text);
                    }
                    break;
                case "result":
                    var result = (string?)message["result"];
                    if ((bool?)message["is_error"] == true || (string?)message["subtype"] != "success")
                    {
                        var reason = result ?? message["errors"]?.FirstOrDefault()?.ToString();
                        throw new InvalidOperationException(reason ?? "Claude Code konnte die Anfrage nicht abschließen.");
                    }
                    if (!Guid.TryParse((string?)message["session_id"], out var id) || result == null)
                    {
                        throw new InvalidDataException("Claude Code hat ein unvollständiges Ergebnis geliefert.");
                    }
                    reply = new ClaudeReply(id, result, message["permission_denials"]?.HasValues == true)
                    {
                        Replacement = message["structured_output"] is JObject structured && structured["replacement"]?.Type == JTokenType.String
                            ? (string?)structured["replacement"] : null
                    };
                    break;
            }
        }

        return reply;
    }

    internal static ProcessStartInfo CreateStartInfo(string executable, string directory, string arguments)
        => new(executable, arguments)
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Utf8,
            StandardErrorEncoding = Utf8
        };

    internal static void Stop(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }
}

internal sealed class ClaudeReply
{
    public ClaudeReply(Guid session, string text, bool denied)
    {
        Session = session;
        Text = text;
        Denied = denied;
    }

    public Guid Session { get; }
    public string Text { get; }
    public bool Denied { get; }
    public string? Replacement { get; init; }
}
