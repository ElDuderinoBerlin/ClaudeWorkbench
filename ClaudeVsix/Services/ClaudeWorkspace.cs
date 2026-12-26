using System;
using System.IO;
using Newtonsoft.Json.Linq;

namespace ClaudeWorkbench;

internal static class ClaudeWorkspace
{
    internal static string Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        var value = path!.Trim();
        if (value.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) value = @"\\" + value.Substring(8);
        else if (value.StartsWith(@"\\?\", StringComparison.OrdinalIgnoreCase)) value = value.Substring(4);
        if (!Path.IsPathRooted(value)) return "";
        try
        {
            var full = Path.GetFullPath(value);
            return string.Equals(full, Path.GetPathRoot(full), StringComparison.OrdinalIgnoreCase)
                ? full : full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return "";
        }
    }

    internal static bool Matches(JObject thread, string? workspace)
    {
        if (workspace == null) return true;
        if (workspace.Length == 0) return false;
        var saved = (string?)thread["workspace"];
        if (!string.IsNullOrEmpty(saved))
            return string.Equals(Normalize(saved), workspace, StringComparison.OrdinalIgnoreCase);

        // Older chats only recorded their working directory.
        var directory = Path.GetExtension(workspace).ToLowerInvariant() is ".sln" or ".slnx" or ".slnf"
            ? Path.GetDirectoryName(workspace) : workspace;
        return string.Equals(Normalize((string?)thread["cwd"]), directory, StringComparison.OrdinalIgnoreCase);
    }
}
