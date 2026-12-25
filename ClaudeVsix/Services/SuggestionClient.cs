using System;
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
        var start = ClaudeWorkerProcess.CreateStartInfo(root, ClaudeWorkerProcess.FollowUpSuggestionMode);
        if (start == null) return new JObject { ["suggestion"] = null };
        var input = new JObject
        {
            ["context"] = context,
            ["settings"] = new JObject(settings.Properties().Where(p => p.Name.StartsWith("claude-", StringComparison.Ordinal) && p.Name != "claude-quota"))
        };
        using var process = Process.Start(start);
        if (process == null) return new JObject { ["suggestion"] = null };
        using var writer = new StreamWriter(process.StandardInput.BaseStream, new UTF8Encoding(false)) { AutoFlush = true };
        using var registration = cancellation.Register(() => writer.Close());
        await writer.WriteLineAsync(input.ToString(Formatting.None)).ConfigureAwait(false);
        var result = await process.StandardOutput.ReadLineAsync().ConfigureAwait(false);
        return new JObject { ["suggestion"] = result == null ? null : JsonConvert.DeserializeObject<string>(result) };
    }
}
