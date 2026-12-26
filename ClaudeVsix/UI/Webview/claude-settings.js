// Claude settings use the existing Visual Studio settings section and its row styles.
(function () {
    'use strict';
    const german = document.documentElement.lang.toLowerCase().startsWith('de');
    const label = (de, en) => german ? de : en;
    const post = message => window.acquireVsCodeApi().postMessage(message);
    const fields = [
        ['claude-model', label('Standardmodell', 'Default model'), 'sonnet', [
            ['sonnet', 'Claude Sonnet'], ['opus', 'Claude Opus'], ['haiku', 'Claude Haiku']
        ]],
        ['claude-effort', label('Denkaufwand', 'Effort'), 'medium', [
            ['low', label('Niedrig', 'Low')], ['medium', label('Mittel', 'Medium')], ['high', label('Hoch', 'High')]
        ]],
        ['claude-permission', label('Dateizugriff', 'File access'), 'read', [
            ['read', label('Nur lesen', 'Read only')], ['plan', label('Planen', 'Plan')],
            ['edit', label('Lesen und bearbeiten', 'Read and edit')]
        ]],
        ['claude-context', label('IDE-Kontext', 'IDE context'), 'true', [
            ['true', label('Ein', 'On')], ['false', label('Aus', 'Off')]
        ]],
        ['claude-max-turns', label('Maximale Schritte je Anfrage', 'Maximum turns per request'), '', [
            ['', label('CLI-Standard', 'CLI default')], ['5', '5'], ['10', '10'], ['25', '25'], ['50', '50']
        ]],
        ['language', label('Sprache nach Neustart', 'Language after restart'), '', [
            ['', label('Automatisch', 'Automatic')], ['de-DE', 'Deutsch'], ['en-US', 'English'],
            ['es-ES', 'Español'], ['fr-FR', 'Français'], ['pt-BR', 'Português']
        ]],
        ['claude-directory', label('Arbeitsordner', 'Working directory'), '', null, label('Aktuelle Lösung', 'Current solution')],
        ['claude-executable', label('Claude Code CLI', 'Claude Code CLI'), '', null, label('Automatisch', 'Automatic')]
    ];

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
                const value = key === 'claude-context' ? input.value === 'true' : input.value.trim();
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
                input.replaceChildren(...event.detail.models.map(model => new Option(model.displayName, model.model)));
                input.value = event.detail.models.find(model => model.isDefault)?.model ?? initial;
            } else {
                input.value = String(event.detail.settings[key] ?? initial);
            }
        }
    });
    window.claudeWorkbenchSettings = mount;
})();
