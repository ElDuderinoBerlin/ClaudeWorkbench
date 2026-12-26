using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using ClaudeVsix.Services;
using Microsoft.VisualStudio.ComponentModelHost;
using Microsoft.VisualStudio.Editor;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Newtonsoft.Json.Linq;

namespace ClaudeVsix;

internal sealed class InlineEdit
{
    private static Popup? _activePopup;
    private readonly IWpfTextView _view;
    private readonly SnapshotSpan _span;
    private readonly string _root;
    private readonly Popup _popup = new() { StaysOpen = false, Placement = PlacementMode.Bottom };
    private readonly TextBox _instruction = new() { MinHeight = 32, TextWrapping = TextWrapping.Wrap, MaxHeight = 100 };
    private readonly TextBox _preview = new() { IsReadOnly = true, AcceptsReturn = true, MaxHeight = 320,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 6) };
    private readonly Button _submit = new() { Content = "Vorschlag erstellen", Padding = new Thickness(10, 4, 10, 4) };
    private readonly Button _apply = new() { Content = "Übernehmen", Padding = new Thickness(10, 4, 10, 4), IsEnabled = false };
    private readonly CancellationTokenSource _lifetime = new();

    internal static void Open(string root)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var components = Package.GetGlobalService(typeof(SComponentModel)) as IComponentModel;
        if (!SolutionContextService.TryGetActiveTextView(out var native) ||
            components?.GetService<IVsEditorAdaptersFactoryService>().GetWpfTextView(native!) is not { } view)
            throw new InvalidOperationException("Öffne eine Textdatei im Editor.");

        if (view.Selection.Mode != TextSelectionMode.Stream || view.Selection.SelectedSpans.Count > 1)
            throw new InvalidOperationException("Wähle einen zusammenhängenden Textbereich aus.");
        var span = view.Selection.IsEmpty
            ? view.Caret.Position.BufferPosition.GetContainingLine().Extent
            : view.Selection.StreamSelectionSpan.SnapshotSpan;
        if (span.Length > 64000) throw new InvalidOperationException("Wähle höchstens 64.000 Zeichen aus.");
        if (view.TextBuffer.IsReadOnly(span.Span)) throw new InvalidOperationException("Der Textbereich ist schreibgeschützt.");
        new InlineEdit(view, span, root).Show();
    }

    private InlineEdit(IWpfTextView view, SnapshotSpan span, string root)
    {
        _view = view;
        _span = span;
        _root = root;
    }

    private void Show()
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = "Was soll Claude ändern?", Margin = new Thickness(0, 0, 0, 6) });
        panel.Children.Add(_instruction);
        panel.Children.Add(_status);
        _preview.Visibility = Visibility.Collapsed;
        panel.Children.Add(_preview);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(_submit);
        _apply.Margin = new Thickness(6, 0, 6, 0);
        buttons.Children.Add(_apply);
        var cancel = new Button { Content = "Abbrechen", Padding = new Thickness(10, 4, 10, 4) };
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);

        var border = new Border { Child = panel, Padding = new Thickness(12), BorderThickness = new Thickness(1),
            Width = Math.Min(600, Math.Max(340, _view.ViewportWidth - 24)) };
        border.SetResourceReference(Border.BackgroundProperty, VsBrushes.ToolWindowBackgroundKey);
        border.SetResourceReference(Border.BorderBrushProperty, VsBrushes.ToolWindowBorderKey);
        panel.SetResourceReference(TextBlock.ForegroundProperty, VsBrushes.ToolWindowTextKey);
        _popup.Child = border;
        _popup.PlacementTarget = _view.VisualElement;
        _popup.PlacementRectangle = new Rect(Math.Max(0, _view.Caret.Left - _view.ViewportLeft),
            Math.Max(0, _view.Caret.Top - _view.ViewportTop), 1, _view.Caret.Height);
        if (_activePopup != null) _activePopup.IsOpen = false;
        _activePopup = _popup;
        _view.Closed += OnClosed;
        _popup.Closed += (_, _) =>
        {
            if (_activePopup == _popup) _activePopup = null;
            _view.Closed -= OnClosed;
            _lifetime.Cancel();
            _lifetime.Dispose();
            if (!_view.IsClosed) _view.VisualElement.Focus();
        };
        _submit.Click += (_, _) => GenerateAsync().FileAndForget("ClaudeVsix/InlineEdit");
        _apply.Click += (_, _) => Apply();
        cancel.Click += (_, _) => _popup.IsOpen = false;
        border.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) _popup.IsOpen = false;
            else if (e.Key == Key.Enter && _instruction.IsKeyboardFocused && _submit.IsEnabled)
                GenerateAsync().FileAndForget("ClaudeVsix/InlineEdit");
            else return;
            e.Handled = true;
        };
        _instruction.TextChanged += (_, _) => _apply.IsEnabled = false;
        _popup.IsOpen = true;
        _instruction.Focus();
    }

    private void OnClosed(object sender, EventArgs e) => _popup.IsOpen = false;

    private async Task GenerateAsync()
    {
        var instruction = _instruction.Text.Trim();
        if (instruction.Length == 0 || !_submit.IsEnabled) return;
        _submit.IsEnabled = _instruction.IsEnabled = _apply.IsEnabled = false;
        _preview.Visibility = Visibility.Collapsed;
        _status.Text = "Claude erstellt einen Vorschlag …";
        var token = _lifetime.Token;
        try
        {
            var settings = await new WebViewStateStore().GetSnapshotAsync();
            token.ThrowIfCancellationRequested();
            var context = new JObject { ["instruction"] = instruction, ["selection"] = _span.GetText(),
                ["language"] = _view.TextBuffer.ContentType.TypeName };
            var result = await SuggestionClient.RunAsync(_root, ClaudeWorkerProcess.InlineEditMode, context, settings, token);
            token.ThrowIfCancellationRequested();
            if (result == null) throw new InvalidOperationException("Claude konnte keinen Änderungsvorschlag erstellen.");
            var lineBreak = _span.Start.GetContainingLine().GetLineBreakText();
            _preview.Text = lineBreak.Length == 0 ? result : result.Replace("\r\n", "\n").Replace("\n", lineBreak);
            _preview.Visibility = Visibility.Visible;
            _status.Text = "Vorschau der Ersetzung";
            _apply.IsEnabled = true;
        }
        catch (Exception) when (token.IsCancellationRequested) { }
        catch (Exception ex) { _status.Text = ex.Message; }
        finally
        {
            if (!token.IsCancellationRequested) _submit.IsEnabled = _instruction.IsEnabled = true;
        }
    }

    private void Apply()
    {
        if (_view.IsClosed || _view.TextBuffer.CurrentSnapshot != _span.Snapshot || _view.TextBuffer.IsReadOnly(_span.Span))
        {
            _status.Text = "Der Text hat sich geändert. Starte die Bearbeitung erneut.";
            _apply.IsEnabled = false;
            return;
        }
        try
        {
            var snapshot = _view.TextBuffer.Replace(_span.Span, _preview.Text);
            _view.Selection.Select(new SnapshotSpan(snapshot, _span.Start.Position, _preview.Text.Length), false);
            _popup.IsOpen = false;
        }
        catch (InvalidOperationException ex)
        {
            _status.Text = ex.Message;
            _apply.IsEnabled = false;
        }
    }
}
