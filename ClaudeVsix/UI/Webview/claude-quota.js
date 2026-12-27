// Keep the account limits and their reset times outside the upstream bundle.
(function () {
    'use strict';
    const locale = document.documentElement.lang || 'en';
    const t = window.claudeText;
    const windows = [
        ['five_hour', t.fiveHour],
        ['seven_day', t.weekly]
    ];
    const title = t.usage;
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
        button.claude-quota { position:relative; display:grid; place-items:center; flex:0 0 32px;
            width:32px; height:32px; padding:0; }
        .claude-quota-gauge { width:26px; height:26px; fill:none; shape-rendering:geometricPrecision; }
        .claude-quota-track { stroke:var(--vscode-foreground); stroke-opacity:.25; }
        .claude-quota-ring { stroke:var(--fill); stroke-linecap:round; }
        .claude-quota .outer { --fill:#e68762; }
        .claude-quota .inner { --fill:#75baf4; }
        .claude-quota-tip { position:fixed; z-index:2147483647; box-sizing:border-box;
            width:min(320px,calc(100vw - 24px)); padding:10px 12px; border:1px solid var(--vscode-panel-border);
            border-radius:10px; background:var(--vscode-editorHoverWidget-background,var(--vscode-sideBar-background));
            box-shadow:0 6px 16px #0005; line-height:21px; text-align:left; pointer-events:none; }
        .claude-quota-tip::after { content:""; position:absolute; bottom:-5px; left:var(--arrow); width:9px; height:9px;
            transform:rotate(45deg); background:inherit; border-bottom:1px solid var(--vscode-panel-border);
            border-right:1px solid var(--vscode-panel-border); }

        .claude-quota-tip.below::after { top:-5px; bottom:auto; transform:rotate(225deg); }
        .claude-quota-tip .row { gap:8px; }
        .claude-quota-tip .row::before { content:""; flex:0 0 8px; height:8px; border-radius:50%; background:var(--fill); }
        .claude-quota-tip strong { margin-left:auto; font-variant-numeric:tabular-nums; white-space:nowrap; }
        .claude-quota-tip .reset { margin:0 0 0 16px; line-height:1.4; }
        .claude-quota-tip .reset:not([hidden]) + .row { margin-top:6px; }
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
    close.setAttribute('aria-label', t.close);
    header.append(element('h2', '', title), close);
    const details = element('div', '');
    const manage = button(t.manage,
        () => post('claude-quota-open'), 'manage');
    const account = element('div', 'muted');
    const auth = element('div', 'claude-quota claude-quota-warning');
    auth.hidden = true;
    auth.setAttribute('role', 'status');
    const authMessage = element('span', '');
    const login = button(t.login, () => post('claude-auth-login'));
    const refresh = button(t.check, () =>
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
        tip.hidden = true;
        if (!dialog.isConnected) document.body.append(dialog);
        render();
        if (!dialog.open) dialog.showModal();
    };
    const indicator = button('', open, 'claude-quota');
    const svgNamespace = 'http://www.w3.org/2000/svg';
    const gauge = document.createElementNS(svgNamespace, 'svg');
    gauge.setAttribute('class', 'claude-quota-gauge');
    // Keep the 24px dial clear of the SVG viewport at fractional DPI scales.
    gauge.setAttribute('viewBox', '-1 -1 26 26');
    gauge.setAttribute('aria-hidden', 'true');
    gauge.setAttribute('focusable', 'false');
    indicator.append(gauge);

    const tip = element('div', 'claude-quota claude-quota-tip');
    tip.hidden = true;
    tip.setAttribute('aria-hidden', 'true');
    const gauges = windows.map(([name, label]) => {
        const outer = name === 'five_hour';
        const position = outer ? 'outer' : 'inner';
        const track = document.createElementNS(svgNamespace, 'circle');
        track.setAttribute('cx', '12');
        track.setAttribute('cy', '12');
        track.setAttribute('r', outer ? '10.5' : '5.75');
        track.setAttribute('stroke-width', outer ? '3' : '2.5');
        track.setAttribute('class', 'claude-quota-track');
        const ring = track.cloneNode(false);
        ring.setAttribute('class', 'claude-quota-ring ' + position);
        ring.setAttribute('pathLength', '100');
        ring.setAttribute('transform', 'rotate(-90 12 12)');
        gauge.append(track, ring);
        const row = element('span', 'row ' + position);
        const value = element('strong', '');
        row.append(element('span', '', label), value);
        const reset = element('div', 'muted reset');
        tip.append(row, reset);
        return { ring, value, reset };
    });
    function showTip() {
        if (!tip.isConnected) document.body.append(tip);
        tip.hidden = false;
        render();
    }

    function positionTip() {
        const bounds = indicator.getBoundingClientRect();
        const center = bounds.left + bounds.width / 2;
        const left = Math.max(8, Math.min(center - tip.offsetWidth + 60, window.innerWidth - tip.offsetWidth - 8));
        tip.style.left = left + 'px';
        const above = bounds.top - tip.offsetHeight - 10;
        const below = bounds.bottom + 10;
        const placeBelow = above < 8 && below + tip.offsetHeight <= window.innerHeight - 8;
        tip.classList.toggle('below', placeBelow);
        tip.style.top = (placeBelow ? below : Math.max(8, above)) + 'px';
        tip.style.setProperty('--arrow', (center - left - 5) + 'px');
    }

    const hideTip = () => { tip.hidden = true; };
    indicator.addEventListener('mouseenter', showTip);
    indicator.addEventListener('mouseleave', hideTip);
    indicator.addEventListener('focus', showTip);
    indicator.addEventListener('blur', hideTip);
    indicator.addEventListener('keydown', event => { if (event.key === 'Escape') hideTip(); });
    window.addEventListener('resize', hideTip);
    window.addEventListener('scroll', hideTip, true);
    const warning = element('div', 'claude-quota claude-quota-warning');
    warning.setAttribute('role', 'status');
    const summary = element('span', '');
    const dismiss = button('×', () => {
        dismissed.add(warning.dataset.window);
        render();
    }, 'close');
    dismiss.setAttribute('aria-label', t.dismiss);
    const icon = element('span', 'claude-quota-icon', '⚠');
    icon.setAttribute('aria-hidden', 'true');
    warning.append(icon, summary, button(t.viewUsage, open), dismiss);
    warning.hidden = true;

    function resetText(name, data, now) {
        if (!data.resetsAt) return '';
        const reset = new Date(data.resetsAt * 1000);
        const minutes = Math.ceil((reset.getTime() - now) / 60000);
        const sameDay = reset.toDateString() === new Date(now).toDateString();
        const timeOnly = name === 'five_hour' && sameDay;
        const time = (timeOnly ? clock : dateTime).format(reset);
        const days = Math.floor(minutes / 1440);
        const hours = Math.floor(minutes / 60) % 24;
        const duration = days ? `${days} ${t.days} ${hours} h` : hours ? `${hours} h ${minutes % 60} min` : `${minutes} min`;
        const template = timeOnly ? t.resetTime : t.reset;
        return template.replace('{0}', time).replace('{1}', duration);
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
        const captions = active.map(({ label, data }, index) => {
            const { ring, value, reset } = gauges[index];
            reset.textContent = data ? resetText(active[index].name, data, now) : '';
            reset.hidden = !reset.textContent;
            const used = data?.percent;
            value.textContent = used == null ? '–' : t.used.replace('{0}', percent.format(used / 100));
            ring.style.visibility = used > 0 ? 'visible' : 'hidden';
            ring.setAttribute('stroke-dasharray', (used ?? 0) + ' 100');
            return [label + ' ' + value.textContent, reset.textContent].filter(Boolean).join(' · ');
        });
        indicator.setAttribute('aria-label', [title, ...captions].join(' · '));
        if (!tip.hidden) positionTip();

        const alert = ordered.find(item => item.urgent && !dismissed.has(item.name + ':' + item.data.resetsAt));
        warning.hidden = !alert;
        if (alert) {
            warning.dataset.window = alert.name + ':' + alert.data.resetsAt;
            const usage = alert.data.percent == null ? t.limitWarning : percent.format(alert.data.percent / 100);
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
            details.append(element('div', 'muted', t.usageMissing));
        } else {
            const latest = Math.max(...available.map(item => item.data.updatedAt));
            details.append(element('div', 'muted', t.updated.replace('{0}', dateTime.format(latest * 1000))));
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
        if (event.detail?.type === 'claude-usage-show') open();
        if (event.detail?.type === 'claude-auth-state') {
            const status = event.detail;
            auth.hidden = status.loggedIn === true;
            login.hidden = status.loggedIn !== false;
            authMessage.textContent = status.error || t.signIn;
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
