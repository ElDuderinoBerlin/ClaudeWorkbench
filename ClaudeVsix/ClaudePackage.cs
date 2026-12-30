using System;
using ClaudeWorkbench;
using System.ComponentModel.Design;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace ClaudeVsix;

[PackageRegistration(UseManagedResourcesOnly = true, AllowsBackgroundLoading = true)]
[InstalledProductRegistration("Claude Workbench for Visual Studio", "Claude Code chat", ClaudeVersion.Value)]
[ProvideAutoLoad(VSConstants.UICONTEXT.SolutionExists_string, PackageAutoLoadFlags.BackgroundLoad)]
[ProvideMenuResource("Menus.ctmenu", 7)]
[ProvideToolWindow(typeof(ClaudeToolWindow))]
[ProvideToolWindow(typeof(UI.ClaudeInlineDiffWindow), MultiInstances = true, Transient = true)]
[Guid("c8f0792b-cfd0-4bdb-a71d-4c4845e186a2")]
public sealed class ClaudePackage : AsyncPackage
{
    private static ClaudePackage? _package;

    internal static UI.ClaudeInlineDiffWindow? CreateDiffWindow(int id)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        return _package?.FindToolWindow(typeof(UI.ClaudeInlineDiffWindow), id, true) as UI.ClaudeInlineDiffWindow;
    }

    protected override async Task InitializeAsync(CancellationToken cancellationToken, IProgress<ServiceProgressData> progress)
    {
        await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        _package = this;
        var settings = await new Services.WebViewStateStore().GetSnapshotAsync();
        ClaudeLanguage.Selected = ClaudeLanguage.Preference(settings);
        var commands = await GetServiceAsync(typeof(IMenuCommandService)) as OleMenuCommandService
            ?? throw new InvalidOperationException("Visual Studio menu service unavailable.");
        var id = new CommandID(new Guid("e38f0972-68b4-4c89-acaf-e02dd1645602"), 0x0100);
        var diagnostics = new OleMenuCommand((_, _) =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            VsShellUtilities.ShowMessageBox(this, Services.RuntimeDiagnostics.Describe(), ClaudeLanguage.T("diagnostics"),
                OLEMSGICON.OLEMSGICON_INFO, OLEMSGBUTTON.OLEMSGBUTTON_OK, OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST);
        }, new CommandID(id.Guid, 0x0101));
        diagnostics.BeforeQueryStatus += (_, _) => diagnostics.Text = ClaudeLanguage.T("diagnostics");
        commands.AddCommand(diagnostics);
        new ClaudeIdeCommands(this, commands, id.Guid);
        commands.AddCommand(new MenuCommand((_, _) =>
            JoinableTaskFactory.RunAsync(ShowWindowAsync).FileAndForget("ClaudeVsix/ShowWindow"), id));

        if ((bool?)settings["openOnStartup"] != false)
            OpenWhenIdleAsync(DisposalToken).FileAndForget("ClaudeVsix/AutoOpen");
    }

    private async Task OpenWhenIdleAsync(CancellationToken cancellationToken)
    {
        await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        cancellationToken.ThrowIfCancellationRequested();
        await ShowWindowAsync();
    }

    internal async Task<ChatControl> ShowWindowAsync()
    {
        var window = await FindToolWindowAsync(typeof(ClaudeToolWindow), 0, true, DisposalToken);
        await JoinableTaskFactory.SwitchToMainThreadAsync(DisposalToken);
        if (window?.Frame is IVsWindowFrame frame)
        {
            ErrorHandler.ThrowOnFailure(frame.Show());
            return (ChatControl)window.Content;
        }
        throw new InvalidOperationException(ClaudeLanguage.T("openError"));
    }
}

[Guid("caedc6ee-d411-4b1b-afd9-500da3ec4651")]
public sealed class ClaudeToolWindow : ToolWindowPane
{
    public ClaudeToolWindow() : base(null)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        Caption = "Claude Workbench";
        Content = new ChatControl();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && Content is ChatControl chat)
        {
            chat.Dispose();
        }

        base.Dispose(disposing);
    }
}
