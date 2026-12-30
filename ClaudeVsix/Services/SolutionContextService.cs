using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EnvDTE;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.TextManager.Interop;

namespace ClaudeVsix.Services;

public sealed class SolutionContextService
{
    private string? _lastActiveDocumentPath;

    public string? TryGetBestWorkspaceDirectory()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        return TryGetSolutionDirectory()
            ?? TryGetActiveProjectDirectory()
            ?? TryGetFirstProjectDirectory()
            ?? TryGetActiveDocumentDirectory();
    }

    internal string? TryGetSolutionPath()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var dte = Package.GetGlobalService(typeof(DTE)) as DTE;
        var path = dte?.Solution?.FullName;
        return !string.IsNullOrWhiteSpace(path) && File.Exists(path) ? path : null;
    }

    public string? TryGetSolutionDirectory()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var path = TryGetSolutionPath();
        return path == null ? null : Path.GetDirectoryName(path);
    }

    public string BuildIdeContextSummary(string workingDirectory)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        var sections = new List<string>();
        var solutionDirectory = TryGetSolutionDirectory();
        if (!string.IsNullOrWhiteSpace(solutionDirectory))
        {
            sections.Add("## Solution: " + FormatPath(workingDirectory, solutionDirectory));
        }

        var activeDocument = TryGetActiveDocumentPath();
        if (!string.IsNullOrWhiteSpace(activeDocument))
        {
            sections.Add("## Active file: " + FormatPath(workingDirectory, activeDocument));
        }

        var selectedItems = GetSelectedPaths(workingDirectory);
        if (selectedItems.Count > 0)
        {
            sections.Add("## Selected items:" + Environment.NewLine
                + string.Join(Environment.NewLine, selectedItems.Take(5).Select(path => "- " + path)));
        }

        var openDocuments = GetOpenDocumentPaths(workingDirectory);
        if (openDocuments.Count > 0)
        {
            sections.Add("## Open tabs:" + Environment.NewLine
                + string.Join(Environment.NewLine, openDocuments.Take(6).Select(path => "- " + path)));
        }

        var selectionSnippet = TryGetActiveSelectionSnippet();
        if (!string.IsNullOrWhiteSpace(selectionSnippet))
        {
            sections.Add("## Active selection of the file:" + Environment.NewLine + selectionSnippet);
        }

        return string.Join(
            Environment.NewLine + Environment.NewLine,
            sections.Where(section => !string.IsNullOrWhiteSpace(section)));
    }

    public JObject BuildWebViewContext(string root)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        return WebViewIdeContext.BuildResponse(root, TryGetActiveDocumentPath(), TryGetActiveSelectionSnippet(6000),
            GetOpenDocumentPathsRaw());
    }

    public bool OpenFileInVisualStudio(string path, int? line = null, int? column = null)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return false;
        }

        if (!TryOpenDocumentInVisualStudio(path))
        {
            return false;
        }

        if (line is > 0)
        {
            NavigateActiveDocument(line.Value, column);
        }

        return true;
    }

    private static bool TryOpenDocumentInVisualStudio(string path)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        if (TryOpenDocumentWithDte(path))
        {
            return true;
        }

        try
        {
            VsShellUtilities.OpenDocument(Microsoft.VisualStudio.Shell.ServiceProvider.GlobalProvider, path);
            return true;
        }
        catch
        {
        }

        return false;
    }

    private static bool TryOpenDocumentWithDte(string path)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        try
        {
            var dte = Package.GetGlobalService(typeof(DTE)) as DTE;
            if (dte?.ItemOperations is null)
            {
                return false;
            }

            var window = dte.ItemOperations.OpenFile(path, EnvDTE.Constants.vsViewKindTextView);
            if (window is null)
            {
                return false;
            }

            window.Activate();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void NavigateActiveDocument(int line, int? column)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        try
        {
            var dte = Package.GetGlobalService(typeof(DTE)) as DTE;
            var selection = dte?.ActiveDocument?.Selection as TextSelection;
            if (selection is null)
            {
                return;
            }

            if (column is > 0)
            {
                selection.MoveToLineAndOffset(line, column.Value, false);
            }
            else
            {
                selection.GotoLine(line, false);
            }
        }
        catch
        {
        }
    }

    private static string? TryGetActiveProjectDirectory()
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        try
        {
            var dte = Package.GetGlobalService(typeof(DTE)) as DTE;
            if (dte?.ActiveSolutionProjects is not Array activeProjects)
            {
                return null;
            }

            foreach (var entry in activeProjects)
            {
                if (entry is Project project)
                {
                    var directory = TryGetProjectDirectory(project);
                    if (!string.IsNullOrWhiteSpace(directory))
                    {
                        return directory;
                    }
                }
            }
        }
        catch
        {
        }

        return null;
    }

    private static string? TryGetFirstProjectDirectory()
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        try
        {
            var dte = Package.GetGlobalService(typeof(DTE)) as DTE;
            var projects = dte?.Solution?.Projects;
            if (projects is null)
            {
                return null;
            }

            foreach (Project project in projects)
            {
                var directory = TryGetProjectDirectory(project);
                if (!string.IsNullOrWhiteSpace(directory))
                {
                    return directory;
                }
            }
        }
        catch
        {
        }

        return null;
    }

    private string? TryGetActiveDocumentDirectory()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var path = TryGetActiveDocumentPath();
        return string.IsNullOrWhiteSpace(path) ? null : Path.GetDirectoryName(path);
    }

    internal async Task<bool> HasUnsavedChangesAsync(string path)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        var dte = Package.GetGlobalService(typeof(DTE)) as DTE;
        if (dte?.Documents is null) return true;
        foreach (Document document in dte.Documents)
        {
            if (string.Equals(document.FullName, path, StringComparison.OrdinalIgnoreCase)) return !document.Saved;
        }

        return false;
    }

    // Capture the tab's frame before showing the chat changes the shell selection.
    // The usual editor helper can fall back to a previously active file.
    internal static string? GetDocumentTabPath()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (Package.GetGlobalService(typeof(SVsShellMonitorSelection)) is not IVsMonitorSelection selection ||
            ErrorHandler.Failed(selection.GetCurrentElementValue((uint)VSConstants.VSSELELEMID.SEID_WindowFrame, out var current)) ||
            current is not IVsWindowFrame frame ||
            ErrorHandler.Failed(frame.GetProperty((int)__VSFPROPID.VSFPROPID_pszMkDocument, out var document)))
            return null;

        return document is string path && Path.IsPathRooted(path) && File.Exists(path) ? path : null;
    }

    internal string? TryGetActiveDocumentPath()
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        var path = TryGetDteActiveDocumentPath() ?? TryGetActiveTextViewDocumentPath();
        if (!string.IsNullOrWhiteSpace(path))
        {
            _lastActiveDocumentPath = path;
            return path;
        }

        if (!string.IsNullOrWhiteSpace(_lastActiveDocumentPath) && File.Exists(_lastActiveDocumentPath))
        {
            return _lastActiveDocumentPath;
        }

        _lastActiveDocumentPath = null;
        return null;
    }

    private static string? TryGetDteActiveDocumentPath()
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        try
        {
            var dte = Package.GetGlobalService(typeof(DTE)) as DTE;
            return NormalizeExistingDocumentPath(dte?.ActiveDocument?.FullName);
        }
        catch
        {
            return null;
        }
    }

    private static string? TryGetActiveTextViewDocumentPath()
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        try
        {
            if (!TryGetActiveTextView(out var textView)
                || ErrorHandler.Failed(textView!.GetBuffer(out var textLines))
                || textLines is not IPersistFileFormat persistFileFormat
                || ErrorHandler.Failed(persistFileFormat.GetCurFile(out var filePath, out _)))
            {
                return null;
            }

            return NormalizeExistingDocumentPath(filePath);
        }
        catch
        {
            return null;
        }
    }

    private static string? NormalizeExistingDocumentPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            var fullPath = Path.GetFullPath(path!);
            return File.Exists(fullPath) ? fullPath : null;
        }
        catch
        {
            return null;
        }
    }

    internal static bool TryGetActiveTextView(out IVsTextView? textView)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        textView = null;

        var textManager = Package.GetGlobalService(typeof(SVsTextManager)) as IVsTextManager;
        return textManager is not null
            && ErrorHandler.Succeeded(textManager.GetActiveView(0, null, out textView))
            && textView is not null;
    }

    private static string? TryGetProjectDirectory(Project? project)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        if (project is null)
        {
            return null;
        }

        try
        {
            var fullName = project.FullName;
            if (!string.IsNullOrWhiteSpace(fullName))
            {
                if (File.Exists(fullName))
                {
                    return Path.GetDirectoryName(fullName);
                }

                if (Directory.Exists(fullName))
                {
                    return fullName;
                }
            }
        }
        catch
        {
        }

        try
        {
            var fullPath = project.Properties?.Item("FullPath")?.Value as string;
            if (!string.IsNullOrWhiteSpace(fullPath) && Directory.Exists(fullPath))
            {
                return fullPath;
            }
        }
        catch
        {
        }

        try
        {
            if (project.ProjectItems is null)
            {
                return null;
            }

            foreach (ProjectItem item in project.ProjectItems)
            {
                var nested = TryGetProjectDirectory(item.SubProject);
                if (!string.IsNullOrWhiteSpace(nested))
                {
                    return nested;
                }
            }
        }
        catch
        {
        }

        return null;
    }

    private static string MakeRelative(string root, string file)
    {
        var normalizedRoot = NormalizeFullPath(root);
        var normalizedFile = NormalizeFullPath(file);
        var rootWithSeparator = EnsureTrailingDirectorySeparator(normalizedRoot);
        if (!normalizedFile.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase))
        {
            return normalizedFile.Replace('\\', '/');
        }

        return normalizedFile.Substring(rootWithSeparator.Length).Replace('\\', '/');
    }

    internal static string FormatPath(string? root, string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        var normalizedPath = NormalizeFullPath(path);
        if (!string.IsNullOrWhiteSpace(root))
        {
            var normalizedRoot = NormalizeFullPath(root);
            if (string.Equals(normalizedPath, normalizedRoot, StringComparison.OrdinalIgnoreCase))
            {
                return ".";
            }

            if (normalizedPath.StartsWith(EnsureTrailingDirectorySeparator(normalizedRoot), StringComparison.OrdinalIgnoreCase))
            {
                return MakeRelative(normalizedRoot, normalizedPath);
            }
        }

        return normalizedPath.Replace('\\', '/');
    }

    private static string NormalizeFullPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        try
        {
            var fullPath = Path.GetFullPath(path!.Trim());
            var root = Path.GetPathRoot(fullPath);
            return !string.IsNullOrWhiteSpace(root) && string.Equals(fullPath, root, StringComparison.OrdinalIgnoreCase)
                ? root!
                : fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch
        {
            return path!.Trim();
        }
    }

    private static string EnsureTrailingDirectorySeparator(string path)
    {
        return path.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
            || path.EndsWith(Path.AltDirectorySeparatorChar.ToString(), StringComparison.Ordinal)
                ? path
                : path + Path.DirectorySeparatorChar;
    }

    private static IReadOnlyList<string> GetOpenDocumentPaths(string workingDirectory)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        return GetOpenDocumentPathsRaw()
            .Select(path => FormatPath(workingDirectory, path))
            .ToList();
    }

    private static IReadOnlyList<string> GetOpenDocumentPathsRaw()
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        try
        {
            var dte = Package.GetGlobalService(typeof(DTE)) as DTE;
            if (dte?.Documents is null)
            {
                return Array.Empty<string>();
            }

            var paths = new List<string>();
            foreach (Document document in dte.Documents)
            {
                var path = NormalizeExistingDocumentPath(document.FullName);
                if (!string.IsNullOrWhiteSpace(path))
                {
                    paths.Add(path!);
                }
            }

            return paths.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    internal static IReadOnlyList<string> GetSelectedPaths(string workingDirectory)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        try
        {
            var dte = Package.GetGlobalService(typeof(DTE)) as DTE;
            if (dte?.SelectedItems is null)
            {
                return Array.Empty<string>();
            }

            var items = new List<string>();
            foreach (SelectedItem selectedItem in dte.SelectedItems)
            {
                var item = selectedItem.ProjectItem;
                var path = item != null && item.FileCount > 0 ? item.FileNames[1] : selectedItem.Project?.FullName;
                if (string.IsNullOrWhiteSpace(path))
                {
                    continue;
                }

                items.Add(FormatPath(workingDirectory, path));
            }

            return items.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    internal static string TryGetActiveSelectionSnippet(int maxLength = 900)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        try
        {
            var dte = Package.GetGlobalService(typeof(DTE)) as DTE;
            var textSelection = dte?.ActiveDocument?.Selection as TextSelection;
            var selectedText = textSelection?.Text;
            if (!string.IsNullOrWhiteSpace(selectedText))
            {
                return NormalizeSelectionSnippet(selectedText!, maxLength);
            }
        }
        catch
        {
        }

        try
        {
            if (!TryGetActiveTextView(out var textView)
                || ErrorHandler.Failed(textView!.GetSelection(
                    out var startLine,
                    out var startIndex,
                    out var endLine,
                    out var endIndex))
                || (startLine == endLine && startIndex == endIndex)
                || ErrorHandler.Failed(textView.GetBuffer(out var textLines)))
            {
                return string.Empty;
            }

            NormalizeSelectionRange(ref startLine, ref startIndex, ref endLine, ref endIndex);
            return ErrorHandler.Succeeded(textLines.GetLineText(
                startLine,
                startIndex,
                endLine,
                endIndex,
                out var selectedText))
                ? NormalizeSelectionSnippet(selectedText, maxLength)
                : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static void NormalizeSelectionRange(
        ref int startLine,
        ref int startIndex,
        ref int endLine,
        ref int endIndex)
    {
        if (startLine < endLine || (startLine == endLine && startIndex <= endIndex))
        {
            return;
        }

        (startLine, endLine) = (endLine, startLine);
        (startIndex, endIndex) = (endIndex, startIndex);
    }

    private static string NormalizeSelectionSnippet(string? text, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(text) || maxLength <= 0)
        {
            return string.Empty;
        }

        var normalized = text!.Replace("\r\n", "\n").Trim();
        if (normalized.Length <= maxLength)
        {
            return normalized;
        }

        return normalized.Substring(0, maxLength).TrimEnd() + Environment.NewLine + "...";
    }

}
