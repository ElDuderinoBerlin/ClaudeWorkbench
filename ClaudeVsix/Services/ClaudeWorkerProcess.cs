using System.Diagnostics;
using System.IO;
using System.Text;

namespace ClaudeVsix.Services;

internal static class ClaudeWorkerProcess
{
    internal const string InlineEditMode = "inline-edit";
    internal const string AppServerMode = "app-server";
    internal const string FollowUpSuggestionMode = "follow-up-suggestion";

    internal static string ExecutablePath => Path.Combine(
        Path.GetDirectoryName(typeof(ClaudeWorkerProcess).Assembly.Location)!, "claude-worker", "ClaudeWorker.exe");

    internal static ProcessStartInfo? CreateStartInfo(string workingDirectory, string arguments = "")
    {
        var executable = ExecutablePath;
        if (!File.Exists(executable)) return null;

        return new ProcessStartInfo(executable, arguments)
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            StandardOutputEncoding = Encoding.UTF8
        };
    }
}
