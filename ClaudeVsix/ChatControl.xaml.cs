using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using ClaudeVsix.Services;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ClaudeVsix;

public sealed class ChatControl : Grid, IDisposable
{
    private readonly WebView2 _browser = new();
    private readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12) };
    private readonly WebViewStateStore _store = new();
    private readonly string _id = Guid.NewGuid().ToString("N");
    private WebViewBridge? _bridge;
    private bool _disposed;

    public ChatControl()
    {
        Children.Add(_browser);
        Children.Add(_error);
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        InitializeAsync().FileAndForget("ClaudeVsix/WebView");
    }

    private async Task InitializeAsync()
    {
        try
        {
            var root = Path.Combine(Path.GetDirectoryName(typeof(ChatControl).Assembly.Location)!, "UI", "Webview");
            var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClaudeVsix", "WebView2");
            var shell = Path.Combine(data, "shell");
            Directory.CreateDirectory(shell);
            var state = await _store.GetSnapshotAsync();
            var theme = VisualStudioTheme.Capture();
            var html = WebViewShell.Build(root, _id, (string?)state["language"] is { Length: > 0 } language ? language : System.Globalization.CultureInfo.CurrentUICulture.Name,
                theme, diagnosticLoggingEnabled: (bool?)state["diagnostic-settings"] == true,
                tooltipsEnabled: (bool?)state["tooltip-settings"] != false,
                followUpSuggestionsEnabled: (bool?)state["follow-up-suggestions-settings"] != false,
                aiFollowUpSuggestionsEnabled: (bool?)state["ai-follow-up-suggestions-settings"] == true);
            var file = _id + ".html";
            File.WriteAllText(Path.Combine(shell, file), html);
            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: data);
            if (_disposed) return;
            await _browser.EnsureCoreWebView2Async(environment);
            if (_disposed) return;

            var core = _browser.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.SetVirtualHostNameToFolderMapping(WebViewShell.AssetHostName, root, CoreWebView2HostResourceAccessKind.Allow);
            core.SetVirtualHostNameToFolderMapping(WebViewShell.ShellHostName, shell, CoreWebView2HostResourceAccessKind.DenyCors);
            core.NavigationStarting += (_, args) => args.Cancel = !IsShell(args.Uri);
            core.NewWindowRequested += (_, args) => args.Handled = true;
            core.WebMessageReceived += OnMessage;
            _bridge = new WebViewBridge(Post, _store, state);
            _browser.ZoomFactor = (double?)state[WebViewStateStore.ChatZoomFactorKey] ?? 1;
            _browser.ZoomFactorChanged += (_, _) => _store.SetChatZoomFactorAsync(_browser.ZoomFactor).FileAndForget("ClaudeVsix/Zoom");
            VSColorTheme.ThemeChanged += OnThemeChanged;
            _browser.Source = new Uri($"https://{WebViewShell.ShellHostName}/{file}?webviewId={_id}");
        }
        catch (Exception ex)
        {
            RuntimeDiagnostics.Failed(ex);
            _error.Text = ex.Message;
        }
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
            _bridge?.HandleAsync(message).FileAndForget("ClaudeVsix/Message");
        }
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

    private void Post(JObject message)
    {
        if (!_disposed) _browser.CoreWebView2?.PostWebMessageAsJson(message.ToString(Formatting.None));
    }

    public void Dispose()
    {
        _disposed = true;
        VSColorTheme.ThemeChanged -= OnThemeChanged;
        _bridge?.Dispose();
        _browser.Dispose();
    }
}
