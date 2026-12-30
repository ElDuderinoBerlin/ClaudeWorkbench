using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;

namespace ClaudeWorker;

// Names the chat engine that runs a stored turn. A turn whose engine has gone was cut off.
internal static class TurnOwner
{
    private static readonly ConcurrentDictionary<string, byte> Engines = new();
    private static readonly string Worker = string.Create(CultureInfo.InvariantCulture,
        $"{Environment.ProcessId}:{StartOf(Process.GetCurrentProcess())}");

    internal static string Register()
    {
        var engine = Guid.NewGuid().ToString("N");
        Engines.TryAdd(engine, 0);
        return Worker + ":" + engine;
    }

    internal static void Release(string owner) => Engines.TryRemove(owner[(owner.LastIndexOf(':') + 1)..], out _);

    internal static bool IsAlive(string? owner)
    {
        if (owner?.Split(':') is not [var process, var started, var engine]) return false;
        if (owner.StartsWith(Worker + ":", StringComparison.Ordinal)) return Engines.ContainsKey(engine);
        if (!int.TryParse(process, CultureInfo.InvariantCulture, out var id) ||
            !long.TryParse(started, CultureInfo.InvariantCulture, out var start)) return false;
        try
        {
            using var other = Process.GetProcessById(id);
            // Process ids are reused.
            return Math.Abs(StartOf(other) - start) <= 2;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return false; }
        catch (Win32Exception) { return true; }
    }

    private static long StartOf(Process process) => new DateTimeOffset(process.StartTime).ToUnixTimeSeconds();
}
