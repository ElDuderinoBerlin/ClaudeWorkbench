// Claude settings use the existing Visual Studio settings section and its row styles.
(function () {
    'use strict';
    const t = window.claudeText;
    const post = message => window.acquireVsCodeApi().postMessage(message);
    window.claudeBackToChat = () => post({ type: 'claude-back-to-chat' });
    const fields = [
        ['openOnStartup', t.startup, 'true', [['true', t.on], ['false', t.off]]],
        ['claude-model', t.defaultModel, 'sonnet', [
            ['sonnet', 'Claude Sonnet'], ['opus', 'Claude Opus'], ['haiku', 'Claude Haiku']
        ]],
        ['claude-effort', t.effort, 'medium', [
            ['low', t.low], ['medium', t.medium], ['high', t.high]
        ]],
        ['claude-permission', t.access, 'read', [
            ['read', t.read], ['plan', t.plan],
            ['edit', t.edit]
        ]],
        ['claude-full-access-scope', t.fullAccessScope, 'chat', [
            ['request', t.scopeRequest], ['chat', t.scopeChat], ['session', t.scopeSession], ['persistent', t.scopePersistent]
        ]],
        ['claude-context', t.context, 'true', [
            ['true', t.on], ['false', t.off]
        ]],
        ['claude-max-turns', t.turns, '', [
            ['', t.cliDefault], ['5', '5'], ['10', '10'], ['25', '25'], ['50', '50']
        ]],
        ['claude-directory', t.folder, '', null, t.solution],
        ['claude-executable', 'Claude Code CLI', '', null, t.auto]
    ];

    let models = [];

    function updateEffort(modelId, selected) {
        const input = document.getElementById('claude-effort');
        const model = models.find(item => item.model === modelId);
        if (!input || !model) return;
        const levels = model.supportedReasoningEfforts;
        input.replaceChildren(...levels.map(item => new Option(t[item.reasoningEffort], item.reasoningEffort)));
        input.disabled = levels.length === 0;
        input.value = levels.some(item => item.reasoningEffort === selected) ? selected : model.defaultReasoningEffort;
    }

    function mount(group) {
        const heading = document.createElement('div');
        heading.className = 'codex-vs-diagnostics-heading';
        heading.textContent = 'Claude Code';
        const options = document.createElement('div');
        options.className = 'codex-vs-diagnostics-group';
        for (const [key, title, initial, choices, placeholder] of fields) {
            const row = document.createElement('label');
            row.className = 'codex-vs-diagnostics-row';
            const name = document.createElement('span');
            name.className = 'codex-vs-diagnostics-label';
            name.textContent = title;
            const input = document.createElement(choices ? 'select' : 'input');
            input.id = key;
            input.style.cssText = 'max-width:55%;min-width:0;padding:5px 8px;border-radius:6px;border:1px solid var(--vscode-input-border);color:var(--vscode-input-foreground);background:var(--vscode-input-background)';
            if (choices) {
                for (const [value, text] of choices) input.add(new Option(text, value));
            } else {
                input.placeholder = placeholder;
                input.type = 'text';
            }
            input.value = initial;
            input.addEventListener('change', () => {
                const value = key === 'claude-context' || key === 'openOnStartup' ? input.value === 'true' : input.value.trim();
                if (key === 'claude-model') {
                    const effort = document.getElementById('claude-effort');
                    updateEffort(value, effort.value);
                    post({ type: 'claude-settings-set', key, value, effort: effort.value });
                    return;
                }
                post({ type: 'claude-settings-set', key, value });
            });
            row.append(name, input);
            options.append(row);
        }
        group.after(heading, options);
        post({ type: 'claude-settings-request' });
    }

    window.addEventListener('codex-host-message', event => {
        if (event.detail?.type === 'claude-models-changed' && document.getElementById('claude-model')) {
            post({ type: 'claude-settings-request' });
            return;
        }
        if (event.detail?.type !== 'claude-settings-state') return;
        for (const [key, , initial] of fields) {
            const input = document.getElementById(key);
            if (!input) continue;
            if (key === 'claude-model' && Array.isArray(event.detail.models)) {
                models = event.detail.models;
                input.replaceChildren(...event.detail.models.map(model => new Option(model.displayName, model.model)));
                input.value = event.detail.models.find(model => model.isDefault)?.model ?? initial;
            } else if (key === 'claude-effort') {
                updateEffort(document.getElementById('claude-model').value, event.detail.settings[key] ?? initial);
            } else {
                input.value = String(event.detail.settings[key] ?? initial);
            }
        }
    });
    window.claudeWorkbenchSettings = mount;
})();
