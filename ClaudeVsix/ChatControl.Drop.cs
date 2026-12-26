using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using ClaudeVsix.Services;
using ClaudeVsix.UI;
using ClaudeWorkbench;
using Microsoft.VisualStudio.Shell;
using Newtonsoft.Json.Linq;

namespace ClaudeVsix;

public sealed partial class ChatControl
{
    private ClaudeBrowserDropTargets? _dropTargets;
    private bool _showingDropHint;

    private void InitializeDropTargets()
    {
        AllowDrop = true;
        PreviewDragEnter += OnFileDragOver;
        PreviewDragOver += OnFileDragOver;
        PreviewDragLeave += OnFileDragLeave;
        PreviewDrop += OnFileDrop;
    }

    private void DisposeDropTargets()
    {
        _dropTargets?.Dispose();
        _dropTargets = null;
        _showingDropHint = false;
    }

    private void OnFileDragOver(object sender, DragEventArgs e)
    {
        if (!CanAcceptNativeDrop(e.Data)) return;

        e.Effects = ClaudeFileDrop.GetPreviewEffect(e.AllowedEffects, ClaudeFileDrop.IsReferenceDrop(e.Data));
        e.Handled = true;
        SetDropHint(e.Effects != DragDropEffects.None);
    }

    private void SetDropHint(bool visible)
    {
        if (_showingDropHint == visible || _browser.CoreWebView2 == null || _disposed) return;
        _showingDropHint = visible;
        // WPF adorners would be behind a windowed WebView.
        var text = ClaudeLanguage.T("dropHere");
        Post(new JObject
        {
            ["type"] = "vs-file-drop-hint",
            ["text"] = visible ? text : string.Empty
        });
    }

    private void OnFileDragLeave(object sender, DragEventArgs e)
    {
        SetDropHint(false);
    }

    private void OnFileDrop(object sender, DragEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        SetDropHint(false);
        if (!CanAcceptNativeDrop(e.Data)) return;

        e.Handled = true;
        e.Effects = DragDropEffects.None;
        var preview = ClaudeFileDrop.GetPreviewEffect(e.AllowedEffects, ClaudeFileDrop.IsReferenceDrop(e.Data));
        if (preview == DragDropEffects.None) return;
        if (HandleNativeDrop(e.Data) && preview == DragDropEffects.Copy)
            e.Effects = DragDropEffects.Copy;
    }

    private bool CanAcceptNativeDrop(IDataObject data)
    {
        try { return _browser.CoreWebView2 != null && !_disposed && ClaudeFileDrop.CanHandleNativeDrop(data); }
        catch (Exception ex)
        {
            RuntimeDiagnostics.Failed(ex);
            return false;
        }
    }

    private bool HandleNativeDrop(IDataObject data)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (!CanAcceptNativeDrop(data)) return false;
        try
        {
            var content = ClaudeFileDrop.GetNativeContent(data);
            var attached = AttachDroppedPaths(content.Files);
            if (content.Names.Count == 0) return attached;
            Post(new JObject
            {
                ["type"] = "add-context-names",
                ["names"] = new JArray(content.Names)
            });
            return true;
        }
        catch (Exception ex)
        {
            RuntimeDiagnostics.Failed(ex);
            return false;
        }
    }

    private bool AttachDroppedPaths(IEnumerable<string> paths)
    {
        if (_bridge == null) return false;
        var files = ClaudeFileDrop.ExistingFiles(paths).Select(_bridge.Files.Attach).ToArray();
        if (files.Length == 0) return false;
        foreach (var file in files)
        {
            Post(new JObject
            {
                ["type"] = "add-context-file",
                ["image"] = ClaudeFileDrop.IsSupportedImage(file["fsPath"]!.Value<string>()!),
                ["file"] = file
            });
        }
        return true;
    }
}
