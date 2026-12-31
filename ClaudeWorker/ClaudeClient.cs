using System.Diagnostics;
using System.Text;
using Newtonsoft.Json.Linq;

namespace ClaudeWorker;

internal delegate void ClaudeTextHandler(string text, bool startsMessage);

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
            ?? throw new FileNotFoundException(ClaudeLanguage.T("missingCli"));
    }

    internal static string ResolveExecutable(JObject settings)
    {
        var executable = (string?)settings["claude-executable"];
        if (string.IsNullOrWhiteSpace(executable)) executable = FindExecutable();
        if (!Path.IsPathFullyQualified(executable) || !File.Exists(executable) || !string.Equals(Path.GetFileName(executable), "claude.exe", StringComparison.OrdinalIgnoreCase))
            throw new FileNotFoundException(ClaudeLanguage.T("path"));
        return executable;
    }

    internal static string BuildArguments(string model, bool allowEdits, Guid? session, JObject settings, bool suggestion = false, bool fullAccess = false)
    {
        if (model is not ("default" or "sonnet" or "opus" or "haiku" or "fable"))
        {
            throw new ArgumentException(ClaudeLanguage.T("unknown"), nameof(model));
        }

        var plan = (string?)settings["claude-permission"] == "plan";
        fullAccess = fullAccess && allowEdits && !suggestion && !plan;
        var tools = allowEdits && !plan ? "Read,Glob,Grep,Edit,Write" : "Read,Glob,Grep";
        if (fullAccess) tools += ",PowerShell,Bash,WebFetch,WebSearch";
        var args = "--print --verbose --output-format stream-json --include-partial-messages"
            + (fullAccess ? "" : " --restricted")
            + " --strict-mcp-config --disallowedTools mcp__*"
            + (suggestion ? " --tools \"\" --no-session-persistence" : $" --tools {tools} --allowedTools {tools}");
        var effort = (string?)settings["claude-effort"];
        if (effort is "low" or "medium" or "high" or "xhigh" or "max") args += " --effort " + effort;
        if (int.TryParse((string?)settings["claude-max-turns"], out var limit) && limit is >= 1 and <= 100) args += " --max-turns " + limit;
        args += plan ? " --permission-mode plan" : " --permission-mode dontAsk";
        if (model != "default") args += " --model " + model;
        if (session.HasValue) args += " --resume " + session.Value.ToString("D");
        return args;
    }

    public static async Task<ClaudeReply> SendAsync(
        string directory, string prompt, string model, bool allowEdits, Guid? session,
        ClaudeTextHandler? progress, CancellationToken cancellation, JObject settings, bool suggestion = false,
        Action<JObject>? onQuota = null, bool inlineEdit = false, JArray? attachments = null, bool fullAccess = false,
        Action<Guid>? onSession = null, ClaudeSessionPool? pool = null, string? threadId = null)
    {
        cancellation.ThrowIfCancellationRequested();
        var executable = ResolveExecutable(settings);
        var start = CreateStartInfo(executable, directory, BuildArguments(model, allowEdits, session, settings, suggestion, fullAccess));

        if (fullAccess && allowEdits && !suggestion && (string?)settings["claude-permission"] != "plan")
        {
            start.Environment["CLAUDE_CODE_USE_POWERSHELL_TOOL"] = "1";
            start.Environment["CLAUDE_CODE_POWERSHELL_RESPECT_EXECUTION_POLICY"] = "1";
        }

        if (pool != null && threadId != null && !suggestion && !inlineEdit)
        {
            start.Arguments += " --input-format stream-json";
            var requestId = Guid.NewGuid();
            return await pool.SendAsync(threadId, session, start, requestId, BuildAttachmentMessage(prompt, attachments ?? new JArray(), requestId),
                progress, onQuota, onSession, cancellation).ConfigureAwait(false);
        }

        if (attachments?.Count > 0)
        {
            start.Arguments += " --input-format stream-json";
            prompt = BuildAttachmentMessage(prompt, attachments);
        }

        if (inlineEdit)
        {
            const string schema = """{"type":"object","properties":{"replacement":{"type":"string"}},"required":["replacement"],"additionalProperties":false}""";
            start.Arguments += " --json-schema \"" + schema.Replace("\"", "\\\"") + "\"";
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException(ClaudeLanguage.T("start"));
        using var registration = cancellation.Register(() => Stop(process));
        try
        {
            var errors = process.StandardError.ReadToEndAsync();
            var output = ReadEventsAsync(process.StandardOutput, progress, onQuota, onSession);
            var input = Utf8.GetBytes(prompt);
            await process.StandardInput.BaseStream.WriteAsync(input, 0, input.Length, cancellation).ConfigureAwait(false);
            process.StandardInput.Close();

            var reply = await output.ConfigureAwait(false);
            var stderr = await errors.ConfigureAwait(false);
            await process.WaitForExitAsync(cancellation).ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();
            if (reply == null && process.ExitCode == 0 && string.IsNullOrWhiteSpace(stderr))
                throw new InvalidDataException(ClaudeLanguage.T("incomplete"));
            if (reply == null || process.ExitCode != 0)
            {
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(stderr)
                    ? ClaudeLanguage.T("exit", process.ExitCode)
                    : stderr.Trim());
            }

            return reply;
        }
        finally
        {
            Stop(process);
        }
    }

    internal static string BuildAttachmentMessage(string prompt, JArray attachments, Guid? requestId = null)
    {
        var content = new JArray();
        if (prompt.Length > 0) content.Add(new JObject { ["type"] = "text", ["text"] = prompt });
        long totalBytes = 0;
        foreach (var attachment in attachments)
        {
            var url = (string?)attachment["url"] ?? "";
            var separator = url.IndexOf(',');
            if (separator < 0 || !url.StartsWith("data:", StringComparison.Ordinal)
                || !url.Substring(0, separator).EndsWith(";base64", StringComparison.Ordinal))
                throw new InvalidDataException(ClaudeLanguage.T("invalidImage"));
            var mediaType = url.Substring(5, separator - 12);
            var pdf = (string?)attachment["type"] == "document" && mediaType == "application/pdf";
            if (!pdf && mediaType is not ("image/png" or "image/jpeg" or "image/gif" or "image/webp"))
                throw new InvalidDataException(ClaudeLanguage.T("invalidImage"));
            var data = url.Substring(separator + 1);
            if (data.Length > 28_000_000) throw new InvalidDataException(ClaudeLanguage.T("attachmentTooLarge"));
            var length = Convert.FromBase64String(data).Length;
            totalBytes += length;
            if (length == 0 || length > 20 * 1024 * 1024 || totalBytes > 40 * 1024 * 1024)
                throw new InvalidDataException(ClaudeLanguage.T("attachmentTooLarge"));
            var block = new JObject
            {
                ["type"] = pdf ? "document" : "image",
                ["source"] = new JObject { ["type"] = "base64", ["media_type"] = mediaType, ["data"] = data }
            };
            if (pdf) block["title"] = attachment["title"];
            content.Add(block);
        }
        var message = new JObject
        {
            ["type"] = "user", ["message"] = new JObject { ["role"] = "user", ["content"] = content }
        };
        if (requestId.HasValue) message["uuid"] = requestId.Value.ToString("D");
        return message.ToString(Newtonsoft.Json.Formatting.None) + "\n";
    }

    internal static Task<ClaudeReply?> ReadEventsAsync(TextReader output, ClaudeTextHandler? progress, Action<JObject>? onQuota, Action<Guid>? onSession)
        => ReadResultAsync(output, progress, onQuota, onSession, null);

    // Background task notifications on resume can produce results of their own.
    // The result's top-level uuid identifies the event, not the user message.
    private static bool? IsForRequest(JObject message, Guid requestId)
    {
        bool Matches(JToken? value) => Guid.TryParse((string?)value, out var id) && id == requestId;
        if (Matches(message["user_message_uuid"])) return true;
        if (message["user_message_uuids"] is JArray ids && ids.Any(Matches)) return true;
        if (message["user_message_uuid"]?.Type == JTokenType.String ||
            message["user_message_uuids"] is JArray { Count: > 0 }) return false;
        return null; // Older CLI versions omit correlation fields.
    }

    internal static async Task<ClaudeReply?> ReadResultAsync(TextReader output, ClaudeTextHandler? progress,
        Action<JObject>? onQuota, Action<Guid>? onSession, Guid? requestId)
    {
        ClaudeReply? reply = null;
        var awaitingInput = false;
        var startsMessage = true;
        var newParagraph = false;
        while (true)
        {
            // A legacy CLI can remain open after an empty result. Bound only this
            // ambiguous gap, never a normal model response or a long tool call.
            var read = output.ReadLineAsync();
            string? line;
            try
            {
                line = awaitingInput ? await read.WaitAsync(TimeSpan.FromSeconds(30)) : await read;
            }
            catch (TimeoutException) { throw new InvalidDataException(ClaudeLanguage.T("incomplete")); }
            if (line == null) break;
            if (string.IsNullOrWhiteSpace(line)) continue;
            var message = JObject.Parse(line);
            if ((string?)message["type"] is "stream_event" or "assistant" or "user") awaitingInput = false;
            switch ((string?)message["type"])
            {
                case "system" when (string?)message["subtype"] == "init":
                    if (Guid.TryParse((string?)message["session_id"], out var session)) onSession?.Invoke(session);
                    break;
                case "rate_limit_event":
                    if (onQuota != null && message["rate_limit_info"] is JObject info)
                    {
                        var quota = ClaudeQuota.Parse(info);
                        if (quota.HasValues) onQuota(quota);
                    }
                    break;
                case "stream_event" when progress != null && (string?)message["parent_tool_use_id"] == null:
                    // A single CLI request can contain many assistant messages separated by tool calls.
                    var part = message["event"];
                    var block = (string?)part?["content_block"]?["type"];
                    if ((string?)part?["type"] is "message_start" or "message_stop" || block is "tool_use" or "server_tool_use")
                    {
                        startsMessage = true;
                        newParagraph = false;
                    }
                    else if (block == "text")
                    {
                        newParagraph = !startsMessage;
                    }
                    else if ((string?)part?["delta"]?["type"] == "text_delta" &&
                             (string?)part["delta"]?["text"] is { Length: > 0 } text)
                    {
                        progress(newParagraph ? "\n\n" + text : text, startsMessage);
                        startsMessage = false;
                        newParagraph = false;
                    }
                    break;
                case "result":
                    var matches = requestId.HasValue ? IsForRequest(message, requestId.Value) : null;
                    if (matches == false) continue;
                    // Current CLIs can also tag internal notifications with an empty list.
                    if (requestId.HasValue && matches == null && message["user_message_uuids"] is JArray { Count: 0 }
                        && (string?)message["subtype"] == "success")
                    {
                        awaitingInput = true;
                        continue;
                    }
                    var result = (string?)message["result"];
                    if ((bool?)message["is_error"] == true || (string?)message["subtype"] != "success")
                    {
                        var reason = string.IsNullOrWhiteSpace(result) ? message["errors"]?.FirstOrDefault()?.ToString() : result;
                        throw new InvalidOperationException(reason ?? ClaudeLanguage.T("failed"));
                    }
                    if (string.IsNullOrWhiteSpace(result) && message["structured_output"]?["replacement"]?.Type != JTokenType.String)
                    {
                        if (matches == true) throw new InvalidDataException(ClaudeLanguage.T("incomplete"));
                        awaitingInput = requestId.HasValue;
                        continue;
                    }
                    if (!Guid.TryParse((string?)message["session_id"], out var id) || result == null)
                    {
                        throw new InvalidDataException(ClaudeLanguage.T("incomplete"));
                    }
                    reply = new ClaudeReply(id, result, message["permission_denials"]?.HasValues == true)
                    {
                        Replacement = message["structured_output"] is JObject structured && structured["replacement"]?.Type == JTokenType.String
                            ? (string?)structured["replacement"] : null
                    };
                    if (requestId.HasValue) return reply;
                    break;
            }
        }

        if (awaitingInput) throw new InvalidDataException(ClaudeLanguage.T("incomplete"));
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
