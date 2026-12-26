using System;
using System.ComponentModel.Design;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ClaudeVsix.Services;
using EnvDTE;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace ClaudeVsix;

internal sealed class ClaudeIdeCommands
{
    private enum Command
    {
        InlineEdit = 0x0110, AddSelection, Add, Explain, WriteUnitTests, Review,
        ReviewChanges, SuggestCommitMessage, WritePullRequestDescription
    }

    private readonly ClaudePackage _package;
    private readonly SolutionContextService _context = new();

    internal ClaudeIdeCommands(ClaudePackage package, OleMenuCommandService service, Guid commandSet)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        _package = package;
        foreach (Command command in Enum.GetValues(typeof(Command)))
        {
            var menu = new OleMenuCommand((_, _) =>
                package.JoinableTaskFactory.RunAsync(() => ExecuteAsync(command)).FileAndForget("ClaudeVsix/IdeCommand"),
                new CommandID(commandSet, (int)command));
            menu.BeforeQueryStatus += (_, _) => UpdateStatus(menu, command);
            service.AddCommand(menu);
        }
    }

    private static void UpdateStatus(OleMenuCommand menu, Command command)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var dte = Package.GetGlobalService(typeof(DTE)) as DTE;
        var editor = dte?.ActiveDocument != null && !InExplorer(dte);
        menu.Enabled = command switch
        {
            Command.InlineEdit => editor && !dte!.ActiveDocument.ReadOnly && SolutionContextService.TryGetActiveTextView(out _),
            Command.AddSelection => editor && SolutionContextService.TryGetActiveSelectionSnippet(1).Length > 0,
            _ => editor || dte?.SelectedItems?.Count > 0 || InExplorer(dte)
        };
    }

    private static bool InExplorer(DTE? dte)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        return string.Equals(dte?.ActiveWindow?.ObjectKind, EnvDTE.Constants.vsWindowKindSolutionExplorer,
            StringComparison.OrdinalIgnoreCase);
    }

    private async Task ExecuteAsync(Command command)
    {
        await _package.JoinableTaskFactory.SwitchToMainThreadAsync(_package.DisposalToken);
        try
        {
            var root = _context.TryGetBestWorkspaceDirectory()
                ?? throw new InvalidOperationException("Öffne zuerst eine Lösung, ein Projekt oder eine Datei.");
            if (command == Command.InlineEdit)
            {
                InlineEdit.Open(root);
                return;
            }

            var isGit = command >= Command.ReviewChanges;
            var context = isGit ? await GitContextAsync(root, command, _package.DisposalToken) : EditorContext(root, command);
            var prompt = command switch
            {
                Command.Explain => "Erkläre den folgenden Code und seine wichtigsten Abhängigkeiten.",
                Command.WriteUnitTests => "Schreibe passende Unit-Tests für den folgenden Code. Verwende das Testframework des Projekts.",
                Command.Review => "Prüfe den folgenden Code auf Fehler und Regressionen. Nenne konkrete Fundstellen und ändere keine Dateien.",
                Command.ReviewChanges => "Prüfe die folgenden Git-Änderungen auf Fehler und Regressionen. Nenne konkrete Fundstellen und ändere keine Dateien.",
                Command.SuggestCommitMessage => "Formuliere eine prägnante Commit-Nachricht für diese Änderungen. Erstelle keinen Commit.",
                Command.WritePullRequestDescription => "Schreibe eine Pull-Request-Beschreibung mit Zusammenfassung und Testhinweisen für diese Änderungen. Erstelle keinen Pull Request.",
                _ => ""
            };
            var chat = await _package.ShowWindowAsync();
            await chat.AppendPromptAsync(prompt.Length == 0 ? context : prompt + "\n\n" + context,
                prompt.Length > 0, _package.DisposalToken);
        }
        catch (OperationCanceledException) when (_package.DisposalToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            await _package.JoinableTaskFactory.SwitchToMainThreadAsync();
            VsShellUtilities.ShowMessageBox(_package, ex.Message, "Claude Workbench", OLEMSGICON.OLEMSGICON_WARNING,
                OLEMSGBUTTON.OLEMSGBUTTON_OK, OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST);
        }
    }

    private string EditorContext(string root, Command command)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var dte = Package.GetGlobalService(typeof(DTE)) as DTE;
        var path = _context.TryGetActiveDocumentPath();
        if (command != Command.AddSelection && (InExplorer(dte) || path == null))
        {
            var selected = SolutionContextService.GetSelectedPaths(root);
            if (selected.Count > 0) return string.Join("\n", selected.Select(Reference));
            if (InExplorer(dte)) return Reference(".");
        }

        var selection = (dte?.ActiveDocument?.Selection as TextSelection)?.Text
            ?? SolutionContextService.TryGetActiveSelectionSnippet(64000);
        if (selection.Length > 64000)
            throw new InvalidOperationException("Wähle höchstens 64.000 Zeichen aus.");
        if (command == Command.AddSelection && selection.Length == 0)
            throw new InvalidOperationException("Markiere zuerst Text im Editor.");
        if (path == null) throw new InvalidOperationException("Wähle eine Datei oder ein Projekt aus.");
        var reference = Reference(SolutionContextService.FormatPath(root, path));
        if (selection.Length == 0) return reference;

        var fence = "```";
        while (selection.Contains(fence)) fence += "`";
        return reference + "\n" + fence + "\n" + selection + "\n" + fence;
    }

    private static string Reference(string path) => "@" + (path.Contains(" ") ? "\"" + path + "\"" : path);

    private static Task<string> GitContextAsync(string root, Command command, CancellationToken token)
        => new ClaudeGitService().GetCommandDiffAsync(root, command == Command.WritePullRequestDescription,
            command == Command.SuggestCommitMessage, token);
}
