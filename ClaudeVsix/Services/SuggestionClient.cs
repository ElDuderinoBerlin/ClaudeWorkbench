using System;
using ClaudeWorkbench;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ClaudeVsix.Services;

internal static class SuggestionClient
{
    public static async Task<JToken> GenerateAsync(string root, JObject context, JObject settings, CancellationToken cancellation)
    {
        var result = await RunAsync(root, ClaudeWorkerProcess.FollowUpSuggestionMode, context, settings, cancellation).ConfigureAwait(false);
        return new JObject { ["suggestion"] = result };
    }

    internal static async Task<string?> RunAsync(string root, string mode, JObject context, JObject settings, CancellationToken cancellation)
    {
        var start = ClaudeWorkerProcess.CreateStartInfo(root, mode);
        if (start == null) return null;
        var input = new JObject
        {
            ["context"] = context, ["cwd"] = root,
            ["settings"] = new JObject(settings.Properties().Where(p => p.Name == "language" || p.Name.StartsWith("claude-", StringComparison.Ordinal) && p.Name != "claude-quota" && !p.Name.StartsWith("claude-last-chat", StringComparison.Ordinal)))
        };
        if (mode == ClaudeWorkerProcess.FollowUpSuggestionMode && WebViewStateStore.IsEnabled(settings, "shared-worker-settings"))
        {
            using var pipe = await SharedWorkerConnection.OpenAsync(start.FileName, "", mode, cancellation).ConfigureAwait(false);
            using var cancel = cancellation.Register(pipe.Dispose);
            await pipe.Input.WriteLineAsync(input.ToString(Formatting.None)).ConfigureAwait(false);
            var line = await pipe.Output.ReadLineAsync().ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();
            return line == null ? null : (string?)JToken.Parse(line);
        }
        using var process = Process.Start(start);
        if (process == null) return null;
        using var writer = new StreamWriter(process.StandardInput.BaseStream, new UTF8Encoding(false)) { AutoFlush = true };
        using var registration = cancellation.Register(() => writer.Close());
        await writer.WriteLineAsync(input.ToString(Formatting.None)).ConfigureAwait(false);
        var result = await process.StandardOutput.ReadLineAsync().ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        if (result == null) return null;
        var reply = JToken.Parse(result);
        if (reply is JObject error && (string?)error["error"] is { } message)
            throw new InvalidOperationException(message);
        return (string?)reply;
    }
}
