using System;
using ClaudeWorkbench;
using System.Diagnostics;
using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;

namespace ClaudeVsix.Services;

internal static class RuntimeDiagnostics
{
    private static readonly object Gate = new();
    private static readonly string LogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClaudeVsix", "runtime.log");
    private static int? _workerId;
    private static string? _executable;
    private static string? _failure;

    internal static void Started(int id)
    {
        lock (Gate)
        {
            _workerId = id;
            _failure = null;
        }
    }

    internal static void Stopped(int id)
    {
        lock (Gate)
        {
            if (_workerId == id) _workerId = null;
        }
    }

    internal static void SetExecutable(string path)
    {
        lock (Gate) _executable = path;
    }

    internal static void Failed(Exception error)
    {
        lock (Gate) _failure = error.Message;
    }

    internal static void Write(string eventName, JObject settings)
    {
        if ((bool?)settings["diagnostic-settings"] != true) return;
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
                if (File.Exists(LogPath) && new FileInfo(LogPath).Length >= 1024 * 1024)
                {
                    var previous = LogPath + ".1";
                    File.Delete(previous);
                    File.Move(LogPath, previous);
                }
                File.AppendAllText(LogPath, $"{DateTime.UtcNow:O} worker={_workerId} {eventName}{Environment.NewLine}", Encoding.UTF8);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    internal static string Describe()
    {
        lock (Gate)
        {
            var path = ClaudeWorkerProcess.ExecutablePath;
            var version = File.Exists(path) ? FileVersionInfo.GetVersionInfo(path).FileVersion : "–";
            return $"Claude Workbench {ClaudeVersion.Value}\nWorker {version}\nPID {_workerId?.ToString() ?? "–"}\n{path}\n\n"
                + $"Claude Code\n{_executable ?? ClaudeLanguage.T("detection")}\n\n"
                + $"{ClaudeLanguage.T("lastError")}\n{_failure ?? "–"}\n\n{ClaudeLanguage.T("log")}\n{LogPath}";
        }
    }
}
