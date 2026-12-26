// Claude Code reports account limits in the chat stream. Keep this UI outside the upstream bundle.
(function () {
    'use strict';
    const locale = document.documentElement.lang || 'en';
    const de = locale.toLowerCase().startsWith('de');
    const text = (german, english) => de ? german : english;
    const windows = [
        ['five_hour', text('5-Stunden-Limit', '5-hour limit')],
        ['seven_day', text('Wochenlimit', 'Weekly limit')]
    ];
    const title = text('Claude-Kontingent', 'Claude usage');
    const percent = new Intl.NumberFormat(locale, { style: 'percent', maximumFractionDigits: 1 });
    const clock = new Intl.DateTimeFormat(locale, { hour: '2-digit', minute: '2-digit' });
    const dateTime = new Intl.DateTimeFormat(locale, { weekday: 'short', day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' });
    const post = type => window.acquireVsCodeApi().postMessage({ type });
    const dismissed = new Set();
    let limits = {};
    let timer;
    let scheduled = false;

    const style = document.createElement('style');
    style.textContent = `
        .claude-quota { color:var(--vscode-foreground); font:inherit; font-size:var(--text-sm,13px); }
        .claude-quota button, button.claude-quota { display:inline-flex; align-items:center; justify-content:center;
            border:0; border-radius:6px; padding:4px 7px; background:transparent; color:inherit; cursor:pointer; font:inherit; }
        .claude-quota button:hover, button.claude-quota:hover { background:var(--vscode-list-hoverBackground); }
        .claude-quota button:focus-visible, button.claude-quota:focus-visible { outline:2px solid var(--vscode-focusBorder); }
        button.claude-quota { flex-shrink:0; padding:5px; gap:5px; color:var(--vscode-descriptionForeground); }
        .claude-quota-ring { height:16px; width:16px; border-radius:50%;
            background:conic-gradient(var(--fill) var(--used),var(--vscode-panel-border) 0);
            mask:radial-gradient(circle,transparent 5px,black 6px); }
        .claude-quota-warning { display:flex; gap:8px; align-items:center; padding:7px 10px; margin-bottom:5px;
            border:1px solid color-mix(in srgb,#d97757 35%,transparent); border-radius:12px;
            background:color-mix(in srgb,#d97757 12%,var(--vscode-sideBar-background)); }
        .claude-quota-warning .claude-quota-icon { color:#d97757; font-size:1.2em; }
        .claude-quota-warning span:not(.claude-quota-icon) { flex:1; min-width:0; overflow-wrap:anywhere; }
        .claude-quota-warning button:first-of-type { background:var(--vscode-button-secondaryBackground);
            color:var(--vscode-button-secondaryForeground); white-space:nowrap; }
        .claude-quota .close { font-size:20px; line-height:1; }
        .claude-quota[hidden], .claude-quota button[hidden] { display:none !important; }
        dialog.claude-quota { padding:18px; border:1px solid var(--vscode-panel-border); border-radius:14px;
            width:min(390px,calc(100vw - 24px)); max-height:calc(100vh - 24px); margin:auto; overflow:auto;
            background:var(--vscode-sideBar-background); box-shadow:0 12px 36px #0005; }
        dialog.claude-quota::backdrop { background:#0005; }
        .claude-quota .row { display:flex; align-items:center; justify-content:space-between; gap:12px; }
        .claude-quota h2 { font-size:1.15em; font-weight:600; margin:0; }
        .claude-quota .limit { margin:18px 0; }
        .claude-quota .muted { color:var(--vscode-descriptionForeground); font-size:.94em; margin:4px 0 0; }
        .claude-quota .bar { height:7px; border-radius:6px; margin-top:8px; background:var(--vscode-panel-border); overflow:hidden; }
        .claude-quota .bar div { height:100%; border-radius:inherit; background:var(--fill); }
        .claude-quota button.manage { color:var(--vscode-textLink-foreground); padding:4px 0; margin-top:8px; }
        .claude-quota-editor { position:relative; padding-right:40px !important; }
        .claude-quota-editor button.claude-quota { position:absolute; right:8px; top:0; }
        .claude-quota-editor .claude-quota-value { display:none; }
        @media (max-width:380px) { .claude-quota-warning { gap:3px; padding:6px; } }
    `;
    document.head.append(style);

    function element(tag, className, value) {
        const node = document.createElement(tag);
        node.className = className;
        if (value) node.textContent = value;
        return node;
    }

    function button(label, handler, className = '') {
        const node = element('button', className, label);
        node.type = 'button';
        node.addEventListener('click', handler);
        return node;
    }

    const dialog = element('dialog', 'claude-quota');
    dialog.setAttribute('aria-label', title);
    const header = element('div', 'row');
    const close = button('×', () => dialog.close(), 'close');
    close.setAttribute('aria-label', text('Schließen', 'Close'));
    header.append(element('h2', '', title), close);
    const details = element('div', '');
    const manage = button(text('Nutzung auf claude.ai verwalten', 'Manage usage on claude.ai'),
        () => post('claude-quota-open'), 'manage');
    const account = element('div', 'muted');
    const auth = element('div', 'claude-quota claude-quota-warning');
    auth.hidden = true;
    auth.setAttribute('role', 'status');
    const authMessage = element('span', '');
    const login = button(text('Anmelden', 'Sign in'), () => post('claude-auth-login'));
    const refresh = button(text('Prüfen', 'Check'), () =>
        window.acquireVsCodeApi().postMessage({ type: 'claude-auth-request', refresh: true }));
    auth.append(authMessage, login, refresh);
    dialog.append(header, account, details, manage);
    dialog.addEventListener('click', event => {
        if (event.target !== dialog) return;
        const bounds = dialog.getBoundingClientRect();
        if (event.clientX < bounds.left || event.clientX > bounds.right || event.clientY < bounds.top || event.clientY > bounds.bottom)
            dialog.close();
    });

    const open = () => {
        if (!dialog.isConnected) document.body.append(dialog);
        render();
        if (!dialog.open) dialog.showModal();
    };
    const indicator = button('', open, 'claude-quota');
    const ring = element('span', 'claude-quota-ring');
    const value = element('span', 'claude-quota-value');
    indicator.append(ring, value);
    const warning = element('div', 'claude-quota claude-quota-warning');
    warning.setAttribute('role', 'status');
    const summary = element('span', '');
    const dismiss = button('×', () => {
        dismissed.add(warning.dataset.window);
        render();
    }, 'close');
    dismiss.setAttribute('aria-label', text('Hinweis ausblenden', 'Dismiss warning'));
    const icon = element('span', 'claude-quota-icon', '⚠');
    icon.setAttribute('aria-hidden', 'true');
    warning.append(icon, summary, button(text('Anzeigen', 'View usage'), open), dismiss);
    warning.hidden = true;

    function resetText(name, data, now) {
        if (!data.resetsAt) return '';
        const reset = new Date(data.resetsAt * 1000);
        const minutes = Math.ceil((reset.getTime() - now) / 60000);
        const time = (name === 'five_hour' ? clock : dateTime).format(reset);
        const days = Math.floor(minutes / 1440);
        const hours = Math.floor(minutes / 60) % 24;
        const duration = days ? `${days} ${text('T', 'd')} ${hours} h` : hours ? `${hours} h ${minutes % 60} min` : `${minutes} min`;
        const prefix = name === 'five_hour' ? text('Rücksetzung um ', 'Resets at ') : text('Rücksetzung ', 'Resets ');
        return prefix + time + ' · in ' + duration;
    }

    function render() {
        clearTimeout(timer);
        const now = Date.now();
        const active = windows.map(([name, label]) => {
            const data = limits[name];
            if (!data || !Number.isFinite(data.updatedAt)) return { name, label };
            const expiresAt = data.resetsAt ?? data.updatedAt + (name === 'five_hour' ? 18000 : 604800);
            if (expiresAt * 1000 <= now) return { name, label };
            return { name, label, data, expiresAt, urgent: data.warning || data.percent >= 90 };
        });
        const available = active.filter(item => item.data);
        const ordered = available.slice().sort((a, b) =>
            Number(!!b.urgent) - Number(!!a.urgent) || (b.data.percent ?? -1) - (a.data.percent ?? -1));
        const first = ordered[0];
        const shown = first?.data.percent;
        const caption = shown == null ? '' : percent.format(shown / 100);
        indicator.title = first ? [title, first.label, caption].filter(Boolean).join(' · ') : title;
        indicator.setAttribute('aria-label', indicator.title);
        value.textContent = caption;
        ring.style.setProperty('--used', (shown ?? 0) + '%');
        ring.style.setProperty('--fill', first?.urgent ? '#d97757' : 'var(--vscode-textLink-foreground)');

        const alert = ordered.find(item => item.urgent && !dismissed.has(item.name + ':' + item.data.resetsAt));
        warning.hidden = !alert;
        if (alert) {
            warning.dataset.window = alert.name + ':' + alert.data.resetsAt;
            const usage = alert.data.percent == null ? text('Limitwarnung', 'Limit warning') : percent.format(alert.data.percent / 100);
            summary.textContent = [alert.label + ' ' + usage, resetText(alert.name, alert.data, now)].filter(Boolean).join(' · ');
        }
        details.replaceChildren();
        for (const { name, label, data, urgent } of active) {
            const section = element('div', 'limit');
            const row = element('div', 'row');
            const hasValue = data?.percent != null;
            row.append(element('span', '', label), element('strong', '', hasValue ? percent.format(data.percent / 100) : '–'));
            section.append(row);
            if (data?.resetsAt) section.append(element('div', 'muted', resetText(name, data, now)));
            if (hasValue) {
                const bar = element('div', 'bar');
                bar.setAttribute('role', 'progressbar');
                bar.setAttribute('aria-label', label);
                bar.setAttribute('aria-valuenow', String(data.percent));
                const fill = element('div', '');
                fill.style.width = data.percent + '%';
                fill.style.setProperty('--fill', urgent ? '#d97757' : 'var(--vscode-textLink-foreground)');
                bar.append(fill);
                section.append(bar);
            }
            details.append(section);
        }
        if (!available.length) {
            details.append(element('div', 'muted', text('Claude Code meldet Kontingentdaten mit einer Chatantwort.', 'Claude Code reports usage with a chat response.')));
        } else {
            const latest = Math.max(...available.map(item => item.data.updatedAt));
            details.append(element('div', 'muted', text('Stand ', 'Updated ') + dateTime.format(latest * 1000)));
            const next = Math.min(...available.map(item => item.expiresAt * 1000 - now));
            timer = setTimeout(render, Math.min(60000, next));
        }
    }

    const narrow = window.matchMedia('(max-width: 700px)');
    narrow.addEventListener('change', mount);

    function mount() {
        scheduled = false;
        const editor = document.querySelector('[contenteditable="true"]');
        const composer = editor?.closest('.rounded-3xl');
        const send = composer?.querySelector('button.size-token-button-composer');
        if (!send) return;
        const input = editor.closest('.flex-grow');
        if (narrow.matches && input) {
            input.classList.add('claude-quota-editor');
            if (indicator.parentElement !== input) input.append(indicator);
        } else {
            input?.classList.remove('claude-quota-editor');
            if (indicator.parentElement !== send.parentElement) send.before(indicator);
        }
        if (warning.parentElement !== composer.parentElement) composer.before(warning);
        if (auth.parentElement !== composer.parentElement) composer.before(auth);
    }

    new MutationObserver(() => {
        if (scheduled || (indicator.isConnected && warning.isConnected && auth.isConnected)) return;
        scheduled = true;
        requestAnimationFrame(mount);
    }).observe(document.documentElement, { subtree: true, childList: true });
    window.addEventListener('codex-host-message', event => {
        if (event.detail?.type === 'claude-auth-state') {
            const status = event.detail;
            auth.hidden = status.loggedIn === true;
            login.hidden = status.loggedIn !== false;
            authMessage.textContent = status.error || text('Bei Claude Code anmelden', 'Sign in to Claude Code');
            const plan = status.account?.subscriptionType;
            account.textContent = status.loggedIn
                ? (plan ? 'Claude ' + plan[0].toUpperCase() + plan.slice(1) : status.account.authMethod)
                : authMessage.textContent;
            if (!status.loggedIn) {
                limits = {};
                render();
            }
            return;
        }
        if (event.detail?.type !== 'claude-quota-state') return;
        limits = event.detail.limits || {};
        render();
    });
    render();
    post('claude-quota-request');
    post('claude-auth-request');
    window.addEventListener('focus', () => post('claude-auth-request'));
})();
