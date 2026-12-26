using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ClaudeWorkbench;
using Newtonsoft.Json.Linq;

namespace ClaudeVsix.Services;

internal sealed class ClaudeModelSelection
{
    private readonly JObject _state;
    private readonly WebViewStateStore _store;
    private readonly Func<Task<JToken>> _listModels;
    private readonly SemaphoreSlim _changes = new(1, 1);

    internal ClaudeModelSelection(JObject state, WebViewStateStore store, Func<Task<JToken>> listModels)
    {
        _state = state;
        _store = store;
        _listModels = listModels;
    }

    internal async Task SaveAsync(string? model, string? effort)
    {
        await _changes.WaitAsync();
        try
        {
            var catalog = await _listModels();
            model ??= (string?)_state["claude-model"] ?? "sonnet";
            var selected = catalog["data"]?.FirstOrDefault(item => (string?)item["model"] == model);
            if (selected?["supportedReasoningEfforts"] is not JArray levels)
                throw new InvalidOperationException(ClaudeLanguage.T("invalidModel"));

            if (levels.Count == 0) effort = "";
            else
            {
                if (string.IsNullOrEmpty(effort)) effort = (string?)selected["defaultReasoningEffort"];
                if (!levels.Any(item => (string?)item["reasoningEffort"] == effort))
                    throw new InvalidOperationException(ClaudeLanguage.T("invalidModel"));
            }

            await _store.SetModelAsync(model, effort!);
            _state["claude-model"] = model;
            _state["claude-effort"] = effort;
        }
        finally { _changes.Release(); }
    }
}
