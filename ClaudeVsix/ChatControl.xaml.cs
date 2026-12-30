using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using ClaudeVsix.Services;
using ClaudeVsix.UI;
using ClaudeWorkbench;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Events;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ClaudeVsix;

public sealed partial class ChatControl : Grid, IDisposable
{
    private WebView2 _browser = new() { AllowExternalDrop = false };
    private readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _retry = new() { Margin = new Thickness(0, 12, 0, 0), Padding = new Thickness(12, 4, 12, 4),
        HorizontalAlignment = HorizontalAlignment.Left };
    private readonly StackPanel _failure = new() { Margin = new Thickness(12), Visibility = Visibility.Collapsed };
    private readonly WebViewStateStore _store = new();
    private string _id = Guid.NewGuid().ToString("N");
    private IntPtr _rootHandle;
    private IntPtr _nativeHandle;
    private int _attachment;
    private bool _initializing;
    private bool _failed;
    private JObject? _state;
    private CoreWebView2Environment? _environment;
    private WebViewBridge? _bridge;
    private bool _disposed;

    public ChatControl()
    {
        InitializeDropTargets();
        Children.Add(_browser);
        _error.SetResourceReference(TextBlock.ForegroundProperty, VsBrushes.ToolWindowTextKey);
        _retry.Click += (_, _) => ScheduleAttachment();
        _failure.Children.Add(_error);
        _failure.Children.Add(_retry);
        Children.Add(_failure);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        PresentationSource.AddSourceChangedHandler(this, OnSourceChanged);
    }

    private void OnLoaded(object sender, RoutedEventArgs e) => ScheduleAttachment();

    private void OnUnloaded(object sender, RoutedEventArgs e) => _attachment++;

    private void OnSourceChanged(object sender, SourceChangedEventArgs e) => ScheduleAttachment();

    private static string ShellDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClaudeVsix", "WebView2", "shell");

    private void ScheduleAttachment()
    {
        if (!_disposed) AttachAsync(++_attachment).FileAndForget("ClaudeVsix/WebView");
    }

    private async Task AttachAsync(int attachment)
    {
        // WPF can detach the pane briefly while moving it between Visual Studio windows.
        await Task.Yield();
        if (_disposed || !IsLoaded || attachment != _attachment) return;
        var root = (PresentationSource.FromVisual(this) as HwndSource)?.Handle ?? IntPtr.Zero;
        if (root == IntPtr.Zero) return;
        var native = _browser.Handle;
        var changed = _rootHandle != IntPtr.Zero && (_rootHandle != root ||
            (_nativeHandle != IntPtr.Zero && native != IntPtr.Zero && _nativeHandle != native));
        // A WebView whose initialization failed cannot be initialized again.
        if (changed || _failed)
        {
            _failed = false;
            DisposeDropTargets();
            var previous = _browser;
            _browser = new WebView2 { AllowExternalDrop = false };
            var oldId = _id;
            _id = Guid.NewGuid().ToString("N");
            _initializing = false;
            _nativeHandle = IntPtr.Zero;
            Children.Remove(previous);
            previous.Dispose();
            ShellFiles.Delete(ShellDirectory, oldId + ".html", TimeSpan.Zero);
            Children.Insert(0, _browser);
        }

        _rootHandle = root;
        if (_initializing || _browser.CoreWebView2 != null) return;
        _initializing = true;
        await InitializeAsync(_browser);
    }

    private async Task InitializeAsync(WebView2 browser)
    {
        try
        {
            var root = Path.Combine(Path.GetDirectoryName(typeof(ChatControl).Assembly.Location)!, "UI", "Webview");
            var shell = ShellDirectory;
            var data = Path.GetDirectoryName(shell)!;
            Directory.CreateDirectory(shell);
            var state = _state ?? await _store.GetSnapshotAsync();
            if (_disposed || browser != _browser) return;
            _state = state;
            _failure.Visibility = Visibility.Collapsed;
            if (_bridge == null)
            {
                _bridge = new WebViewBridge(Post, _store, state);
                VSColorTheme.ThemeChanged += OnThemeChanged;
                SolutionEvents.OnAfterOpenSolution += OnWorkspaceChanged;
                SolutionEvents.OnAfterCloseSolution += OnWorkspaceChanged;
                SolutionEvents.OnAfterOpenFolder += OnWorkspaceChanged;
                SolutionEvents.OnAfterCloseFolder += OnWorkspaceChanged;
                try { await _bridge.RestoreLastChatAsync(); }
                catch (Exception ex)
                {
                    // Open an empty chat instead. The settings needed for a repair are part of this view.
                    RuntimeDiagnostics.Failed(ex);
                    _bridge.ShowNotice(ex.Message);
                }
                if (_disposed || browser != _browser) return;
            }
            var html = CreateShell(root, state);
            var file = _id + ".html";
            File.WriteAllText(Path.Combine(shell, file), html);
            Task.Run(() => ShellFiles.Delete(shell, "*.html", ShellFiles.Abandoned)).FileAndForget("ClaudeVsix/ShellCleanup");
            var environment = _environment ?? await CoreWebView2Environment.CreateAsync(userDataFolder: data);
            if (_disposed || browser != _browser) return;
            _environment = environment;
            await browser.EnsureCoreWebView2Async(environment);
            if (_disposed || browser != _browser) return;
            _nativeHandle = browser.Handle;
            _dropTargets = new ClaudeBrowserDropTargets(_nativeHandle, CanAcceptNativeDrop, HandleNativeDrop, SetDropHint);

            var core = browser.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = true;
            core.ContextMenuRequested += (_, args) =>
            {
                if (!args.ContextMenuTarget.IsEditable)
                {
                    args.Handled = true;
                    return;
                }
                var locale = ClaudeLanguage.Resolve(ClaudeLanguage.Preference(state));
                ChatSpelling.AddSuggestionsAsync(core, args, locale).FileAndForget("ClaudeVsix/Spelling");
            };
            core.Settings.IsStatusBarEnabled = false;
            core.SetVirtualHostNameToFolderMapping(WebViewShell.AssetHostName, root, CoreWebView2HostResourceAccessKind.Allow);
            core.SetVirtualHostNameToFolderMapping(WebViewShell.ShellHostName, shell, CoreWebView2HostResourceAccessKind.DenyCors);
            core.NavigationStarting += (_, args) => args.Cancel = !IsShell(args.Uri);
            core.NavigationCompleted += (_, _) => _dropTargets?.Refresh();
            core.NewWindowRequested += (_, args) => args.Handled = true;
            core.WebMessageReceived += OnMessage;
            browser.ZoomFactor = (double?)state[WebViewStateStore.ChatZoomFactorKey] ?? 1;
            browser.ZoomFactorChanged += (_, _) =>
            {
                if (_disposed || browser != _browser) return;
                state[WebViewStateStore.ChatZoomFactorKey] = browser.ZoomFactor;
                _store.SetChatZoomFactorAsync(browser.ZoomFactor).FileAndForget("ClaudeVsix/Zoom");
            };
            browser.Source = new Uri($"https://{WebViewShell.ShellHostName}/{file}?webviewId={_id}");
        }
        catch (Exception ex)
        {
            if (_disposed || browser != _browser) return;
            RuntimeDiagnostics.Failed(ex);
            _failed = true;
            _initializing = false;
            _environment = null;
            _error.Text = ex.Message;
            _retry.Content = ClaudeLanguage.T("retry");
            // The native browser window would cover the message.
            browser.Visibility = Visibility.Collapsed;
            _failure.Visibility = Visibility.Visible;
        }
    }

    internal async Task AttachDocumentAsync(string path, CancellationToken cancellation)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellation);
        await ExecuteWhenComposerReadyAsync("""
            [...document.querySelectorAll('[data-codex-composer="true"][contenteditable="true"]')]
                .some(editor => editor.getClientRects().length > 0)
            """, cancellation);
        if (!AttachDroppedPaths(new[] { path }))
            throw new InvalidOperationException(ClaudeLanguage.T("chooseFile"));
    }

    internal async Task AppendPromptAsync(string text, bool submit, CancellationToken cancellation)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellation);
        var script = """
            ((text, submit) => {
                const editor = document.querySelector('[contenteditable="true"].ProseMirror');
                if (!editor || !editor.getClientRects().length) return false;
                const hasDraft = !!editor.textContent.trim();
                const send = editor.closest('.rounded-3xl')?.querySelector('button.size-token-button-composer');
                const canSubmit = submit && !hasDraft && send && !send.querySelector('rect');
                editor.focus();
                const selection = document.getSelection();
                const range = document.createRange();
                range.selectNodeContents(editor);
                range.collapse(false);
                selection.removeAllRanges();
                selection.addRange(range);
                if (!document.execCommand('insertText', false, (hasDraft ? '\n\n' : '') + text)) return false;
                if (canSubmit) {
                    const expected = editor.textContent;
                    requestAnimationFrame(() => {
                        if (send.isConnected && !send.disabled && editor.textContent === expected) send.click();
                    });
                }
                return true;
            })
            """ + "(" + JsonConvert.SerializeObject(text) + "," + (submit ? "true" : "false") + ")";
        await ExecuteWhenComposerReadyAsync(script, cancellation);
    }

    private async Task ExecuteWhenComposerReadyAsync(string script, CancellationToken cancellation)
    {
        for (var attempt = 0; attempt < 150 && !_disposed; attempt++)
        {
            cancellation.ThrowIfCancellationRequested();
            if (_browser.CoreWebView2 is { } core && IsShell(core.Source) &&
                await core.ExecuteScriptAsync(script) == "true" && core == _browser.CoreWebView2) return;
            await Task.Delay(100, cancellation);
        }
        throw new InvalidOperationException(ClaudeLanguage.T("input"));
    }

    private bool IsShell(string uri) => Uri.TryCreate(uri, UriKind.Absolute, out var address)
        && address.Scheme == "https" && address.Host == WebViewShell.ShellHostName && address.AbsolutePath == "/" + _id + ".html";

    private void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (_disposed || !IsShell(e.Source)) return;
        var envelope = JObject.Parse(e.WebMessageAsJson);
        if ((string?)envelope["channel"] != "codex-webview-ipc" || (string?)envelope["webviewId"] != _id) return;
        if (envelope["message"] is JObject message)
        {
            if ((string?)message["type"] == "attach-dropped-files")
            {
                AttachDroppedPaths(e.AdditionalObjects.OfType<CoreWebView2File>().Select(file => file.Path));
                return;
            }
            _bridge?.HandleAsync(message).FileAndForget("ClaudeVsix/Message");
        }
    }

    private void OnWorkspaceChanged(object? sender, EventArgs args)
        => RefreshWorkspaceAsync().FileAndForget("ClaudeVsix/Workspace");

    private async Task RefreshWorkspaceAsync()
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        if (_disposed || _bridge == null || !await _bridge.RestoreLastChatAsync()) return;
        if (!_disposed && _browser.CoreWebView2 is { } core) ReloadShell(core);
    }

    private void OnThemeChanged(ThemeChangedEventArgs args)
    {
        PostThemeAsync().FileAndForget("ClaudeVsix/Theme");
    }

    private async Task PostThemeAsync()
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        Post(VisualStudioTheme.Capture().ToMessage());
    }

    private string CreateShell(string root, JObject state)
        => WebViewShell.Build(root, _id, ClaudeLanguage.Resolve(ClaudeLanguage.Preference(state)),
            VisualStudioTheme.Capture(), initialRoute: _bridge?.CurrentRoute,
            diagnosticLoggingEnabled: WebViewStateStore.IsEnabled(state, "diagnostic-settings"),
            tooltipsEnabled: WebViewStateStore.IsEnabled(state, "tooltip-settings"),
            followUpSuggestionsEnabled: WebViewStateStore.IsEnabled(state, "follow-up-suggestions-settings"),
            aiFollowUpSuggestionsEnabled: WebViewStateStore.IsEnabled(state, "ai-follow-up-suggestions-settings"));

    private void Post(JObject message)
    {
        if (_disposed || _browser.CoreWebView2 is not { } core) return;
        if ((string?)message["type"] is "claude-language-changed" or "claude-reload-composer")
        {
            ReloadShell(core);
            return;
        }
        core.PostWebMessageAsJson(message.ToString(Formatting.None));
    }

    private void ReloadShell(CoreWebView2 core)
    {
        var path = Path.Combine(ShellDirectory, _id + ".html");
        var root = Path.Combine(Path.GetDirectoryName(typeof(ChatControl).Assembly.Location)!, "UI", "Webview");
        File.WriteAllText(path, CreateShell(root, _state!));
        // A reload can reuse the previous HTML, including its initial route.
        core.Navigate($"https://{WebViewShell.ShellHostName}/{_id}.html?webviewId={_id}&revision={Guid.NewGuid():N}");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Loaded -= OnLoaded;
        Unloaded -= OnUnloaded;
        PresentationSource.RemoveSourceChangedHandler(this, OnSourceChanged);
        VSColorTheme.ThemeChanged -= OnThemeChanged;
        SolutionEvents.OnAfterOpenSolution -= OnWorkspaceChanged;
        SolutionEvents.OnAfterCloseSolution -= OnWorkspaceChanged;
        SolutionEvents.OnAfterOpenFolder -= OnWorkspaceChanged;
        SolutionEvents.OnAfterCloseFolder -= OnWorkspaceChanged;
        DisposeDropTargets();
        _bridge?.Dispose();
        _browser.Dispose();
        ShellFiles.Delete(ShellDirectory, _id + ".html", TimeSpan.Zero);
    }
}
