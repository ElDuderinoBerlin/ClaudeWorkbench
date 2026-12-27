using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using ClaudeWorkbench;
using Newtonsoft.Json.Linq;

namespace ClaudeVsix.Services;

internal sealed class ClaudeFullAccess
{
    internal const string Setting = "claude-full-access-scope";
    private readonly WebViewStateStore _grants;
    private readonly HashSet<string> _selected = new(StringComparer.Ordinal);
    private bool _session;

    internal ClaudeFullAccess(WebViewStateStore grants) => _grants = grants;

    // Other Visual Studio processes can change the preference after this window has opened.
    internal async Task RefreshSettingsAsync(WebViewStateStore store, JObject settings)
    {
        var current = await store.GetSnapshotAsync();
        if (!JToken.DeepEquals(settings[Setting], current[Setting])) _session = false;
        foreach (var key in new[] { Setting, "claude-permission" })
        {
            if (current[key] is { } value) settings[key] = value.DeepClone();
            else settings.Remove(key);
        }
    }

    internal void ForgetChat(string? threadId)
    {
        if (string.IsNullOrEmpty(threadId)) return;
        _selected.Remove(threadId!);
        _grants.RevokeFullAccess(threadId, chatOnly: true);
    }

    internal void Revoke(string? threadId = null)
    {
        _session = false;
        if (string.IsNullOrEmpty(threadId)) _selected.Clear();
        else _selected.Remove(threadId!);
        _grants.RevokeFullAccess(threadId);
    }

    internal void UpdateMode(JObject args, JObject settings)
    {
        var threadId = (string?)args["threadId"];
        if (string.IsNullOrEmpty(threadId)) return;
        if (ClaudeTurnAccess.RequestsFullAccess(args, settings))
            _selected.Add(threadId!);
        else if (args["sandboxPolicy"] is JObject || ClaudeTurnAccess.IsPlan(args, settings))
            Revoke(threadId);
    }

    private static string Scope(JObject settings, string? threadId)
    {
        var scope = (string?)settings[Setting] ?? "chat";
        if (scope == "chat" && !string.IsNullOrEmpty(threadId)) return scope;
        return scope is "session" or "persistent" ? scope : "request";
    }

    private bool Approved(string scope, string? threadId) => scope switch
    {
        "session" => _session,
        "chat" => _grants.HasFullAccessApproval("chat:" + threadId),
        "persistent" => _grants.HasFullAccessApproval("all"),
        _ => false
    };

    internal bool RestoreMode(JObject args, JObject settings)
    {
        if (ClaudeTurnAccess.IsPlan(args, settings)) return false;
        if (args["sandboxPolicy"] is JObject) return ClaudeTurnAccess.RequestsFullAccess(args, settings);
        var threadId = (string?)args["threadId"];
        if (_selected.Contains(threadId!)) return true;
        return (string?)settings["agent-mode-by-host-id"]?["local"] == "full-access"
            && Approved(Scope(settings, threadId), threadId);
    }

    internal void Authorize(JObject args, JObject settings, Func<string, bool> confirm)
    {
        args.Remove("fullAccessConfirmed");
        var threadId = (string?)args["threadId"];
        if (!RestoreMode(args, settings))
        {
            if (args["sandboxPolicy"] is JObject || ClaudeTurnAccess.IsPlan(args, settings)) Revoke(threadId);
            return;
        }

        var scope = Scope(settings, threadId);
        if (!Approved(scope, threadId))
        {
            if (!confirm(scope)) throw new OperationCanceledException(ClaudeLanguage.T("fullAccessCancelled"));
            if (scope == "chat") _grants.SaveFullAccessApproval("chat:" + threadId);
            if (scope == "persistent") _grants.SaveFullAccessApproval("all");
            if (scope == "session") _session = true;
        }

        if (!string.IsNullOrEmpty(threadId)) _selected.Add(threadId!);
        args["sandboxPolicy"] = new JObject { ["type"] = "dangerFullAccess" };
        args["fullAccessConfirmed"] = true;
    }
}
