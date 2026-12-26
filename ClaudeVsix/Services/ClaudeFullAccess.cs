using System;
using System.Collections.Generic;
using ClaudeWorkbench;
using Newtonsoft.Json.Linq;

namespace ClaudeVsix.Services;

// The host owns these grants. Only the confirmation preference is saved.
internal sealed class ClaudeFullAccess
{
    internal const string Setting = "claude-full-access-scope";
    private readonly HashSet<string> _chats = new(StringComparer.Ordinal);
    private readonly HashSet<string> _selected = new(StringComparer.Ordinal);
    private bool _session;

    internal void Revoke(string? threadId = null)
    {
        _session = false;
        if (string.IsNullOrEmpty(threadId))
        {
            _chats.Clear();
            _selected.Clear();
        }
        else
        {
            _chats.Remove(threadId!);
            _selected.Remove(threadId!);
        }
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

    internal void Authorize(JObject args, JObject settings, Func<string, bool> confirm)
    {
        args.Remove("fullAccessConfirmed");
        var threadId = (string?)args["threadId"];
        // Follow-ups can omit the policy. Only inherit a selection made in this chat.
        if (args["sandboxPolicy"] is null or { Type: JTokenType.Null } && _selected.Contains(threadId!))
            args["sandboxPolicy"] = new JObject { ["type"] = "dangerFullAccess" };
        if (!ClaudeTurnAccess.RequestsFullAccess(args, settings))
        {
            Revoke(threadId);
            return;
        }

        var scope = (string?)settings[Setting] ?? "chat";
        if (scope == "chat" && string.IsNullOrEmpty(threadId)) scope = "request";
        if (scope != "chat" && scope != "session") scope = "request";

        var approved = scope == "session" && _session || scope == "chat" && _chats.Contains(threadId!);
        if (!approved)
        {
            if (!confirm(scope)) throw new OperationCanceledException(ClaudeLanguage.T("fullAccessCancelled"));
            if (scope == "chat") _chats.Add(threadId!);
            if (scope == "session") _session = true;
        }

        if (!string.IsNullOrEmpty(threadId)) _selected.Add(threadId!);
        args["fullAccessConfirmed"] = true;
    }
}
