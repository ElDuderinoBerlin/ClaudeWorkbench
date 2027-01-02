import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { runInNewContext } from 'node:vm';

const assets = new URL('../ClaudeVsix/UI/Webview/webview/assets/', import.meta.url);
const composer = readFileSync(new URL('composer-B3BCMq_W.js', assets), 'utf8');

function checkLiveStatus() {
    const shell = readFileSync(new URL('../ClaudeVsix/Services/WebViewShell.cs', import.meta.url), 'utf8');
    const ring = shell.match(/button\[data-workbench-running\]::after\s*\{([^}]+)\}/)[1];
    assert.match(ring, /pointer-events: none/);
    assert.match(ring, /inset: -[\d.]+px/);
    assert.match(shell, /@media \(prefers-reduced-motion: no-preference\)\s*\{\s*#root button\[data-workbench-running\]::after\s*\{\s*animation: workbench-stop-pulse 3s ease-in-out infinite;/);
    assert.match(shell, /@keyframes workbench-stop-pulse\s*\{\s*0%, 100% \{ opacity: 0.08; \}\s*50% \{ opacity: 0.58; \}\s*\}/);
    assert.ok(shell.includes('animation-timing-function: steps(24, end)'));
    const source = file => readFileSync(new URL(file, assets), 'utf8');
    const view = source('local-conversation-thread-WLjaXjZ7.js');
    const manager = source('app-server-manager-signals-B8yJv95l.js');
    const status = runInNewContext(manager.slice(manager.indexOf('function iw('), manager.indexOf('function ow(')) +
        ';const se=aw, Zl=item=>!!item&&!item.completed;' +
        view.slice(view.indexOf('function rD('), view.indexOf('function iD(')) + ';rD');
    const update = { type: 'assistant-message', content: 'Checking tests', phase: 'commentary' };
    assert.equal(status({ isTurnInProgress: true, assistantItem: update }).type, 'thinking');
    assert.equal(status({ isTurnInProgress: false, assistantItem: update }).type, 'none');
    assert.equal(status({ isTurnInProgress: true, hasBlockingRequest: true }).type, 'none');
    assert.equal(status({ isTurnInProgress: true, assistantItem: { ...update, phase: 'final_answer' } }).type, 'none');

    const group = runInNewContext(source('codex-workbench-progress.js').replace('export function ', 'function ') +
        ';groupLiveProgress');
    const earlier = Array.from({ length: 32 }, () => ({ kind: 'item', item: update }));
    assert.equal(group(earlier, update, items => items.length), 32);
    assert.ok(view.includes('groupLiveProgress(Ct,ve,jO)'));
    assert.ok(composer.includes('"data-workbench-running":a===Ho?"true":void 0'));
    assert.match(composer.slice(composer.indexOf('if(g===`stop`)'), composer.indexOf('if(g===`stop`)') + 700), /Icon:Ho,/);
}

checkLiveStatus();

function checkEnterBehavior() {
    const source = file => readFileSync(new URL(file, assets), 'utf8');
    const settings = source('general-settings-DiLO8WCh.js');
    const overlay = source('anchored-autocomplete-overlay-CI1eFwQP.js');
    const labels = { sendKey: 'Enter', enter: 'Send', ctrlEnter: 'New line', enterHint: 'Shortcuts' };
    const field = 'composerEnterBehavior';
    let selected;
    const row = runInNewContext(settings.slice(settings.indexOf('function Rr('), settings.indexOf('function zr(', settings.indexOf('function Rr('))) + ';Rr', {
        window: { codexEnterText: labels, claudeText: labels },
        S: () => ({}), T: {}, H: key => key === field ? selected : undefined, i: { composerEnterBehavior: field },
        U: (_, key, value) => { assert.equal(key, field); selected = value; },
        $: { jsx: (_, props) => props }, K: {}, Qe: {}
    });
    const from = overlay.indexOf('"Shift-Enter":(e,t)=>Hc(e,t)');
    const to = overlay.indexOf(',"Mod-a":', from);
    assert.ok(from > 0 && to > from);
    const menu = { getState: state => ({ active: state.menu }) };
    const context = { Tt: menu, jt: menu, Lt: menu, Hc: () => 'break', u: { emit: action => calls.push(action) } };
    const calls = [];
    const keys = runInNewContext('({' + overlay.slice(from, to) + '})', context);
    assert.deepEqual(Array.from(row().control.options, item => item.id), ['enter', 'ctrlEnter']);
    assert.equal(row().control.selectedId, 'enter');
    for (const mode of ['enter', 'ctrlEnter', 'enter']) {
        row().control.onSelect(mode);
        context.d = row().control.selectedId;
        assert.equal(context.d, mode);
        for (const childCount of [1, 3]) {
            calls.length = 0;
            const state = { doc: { childCount } };
            assert.equal(keys.Enter({ ...state, menu: true }), true);
            assert.equal(keys['Shift-Enter'](state), 'break');
            assert.deepEqual(calls, []);
            assert.equal(keys.Enter(state), mode === 'enter' ? true : 'break');
            assert.deepEqual(calls, mode === 'enter' ? ['submit'] : []);
            calls.length = 0;
            keys['Mod-Enter'](state);
            assert.deepEqual(calls, ['submit']);
        }
    }
    assert.ok(source('src-DqZHIysr.js').includes('key:`composerEnterBehavior`,schema:G([`enter`,`ctrlEnter`])'));
    assert.ok(composer.includes('Hn===`ctrlEnter`?t&&e.shiftKey'));
    assert.ok(source('service-tier-icons-DkBxdo9w.js').includes('e===`ctrlEnter`?`CmdOrCtrl+Shift+Enter`'));
}

checkEnterBehavior();

function checkLargePaste() {
    const window = {};
    let id = 0;
    const runtime = { window, crypto: { randomUUID: () => String(++id) } };
    runInNewContext(readFileSync(new URL('../../workbench-paste.js', assets), 'utf8'), runtime);
    const paste = window.workbenchPaste;
    const manager = readFileSync(new URL('app-server-manager-signals-B8yJv95l.js', assets), 'utf8');
    const app = readFileSync(new URL('app-main-CV7KqdWX.js', assets), 'utf8');
    const format = manager.slice(manager.indexOf('function qu(e){'), manager.indexOf('function Ju(e)'));
    const queueInput = app.slice(app.indexOf('function bj('), app.indexOf('function xj('));
    const speech = {
        window, Jl: () => null, sd: context => context.fileAttachments.map(file => file.path).join('\n'),
        Au: 'Request', Fd: () => [], Ue: () => [], gt: files => files
    };
    const build = runInNewContext(format + 'const Mt = qu;' + queueInput + ';bj', speech);
    const text = 'Start\r\n' + 'Änderung 🧩 <test>\r\n'.repeat(8000) + 'Ende';
    const items = [];
    const pasteHandler = runInNewContext(composer.slice(composer.indexOf('function Mv('), composer.indexOf('function Nv(')) + ';Mv', {
        window, Bt: () => ({ formatMessage: entry => entry.defaultMessage }), vt: () => ({}), Tt: {},
        Z: { useRef: current => ({ current }), useLayoutEffect() {} }, ba: fn => fn,
        pt: () => 'pending', Ys() {}, r: () => false,
        H: assert.fail, O: assert.fail
    });
    const handler = pasteHandler({
        canceledPendingFileAttachmentIds: new Set(), executionHostId: 'local', getAttachmentGen: () => 1,
        setPendingFileAttachments() {}, setFileAttachments: update => items.push(...update([])),
        setGeneratedPastedTextAttachmentPaths() {}, setPastedTextRestores() {}
    });
    handler.handlePastedText(text);
    const first = items[0];
    assert.equal(first.workbenchPastedText, text);
    const second = paste.create('zweiter Text', 'Pasted text.txt');
    assert.notEqual(first.path, second.path);
    const context = { prompt: '', fileAttachments: [first], addedFiles: [], imageAttachments: [] };
    const plain = build({ context });
    assert.equal(plain.input[0].text, text + '\n');
    assert.equal(plain.attachments.length, 0);
    const queued = JSON.parse(JSON.stringify({ ...context, prompt: 'Bitte prüfen', fileAttachments: [first, second] }));
    const followUp = build({ context: queued });
    assert.equal(followUp.input[0].text, text + '\n\nzweiter Text\n\nBitte prüfen\n');
    assert.equal(followUp.attachments.length, 0);
    const file = { path: 'D:/Fixture/real.txt', label: 'real.txt' };
    queued.fileAttachments = [file, second];
    const mixed = build({ context: queued });
    assert.equal(mixed.attachments[0].path, file.path);
    assert.ok(!mixed.input[0].text.includes('Start'));
    assert.ok(mixed.input[0].text.includes('zweiter Text'));
    assert.ok(!mixed.input[0].text.includes(second.path));
    assert.equal(paste.waiting('file-uploads'), true);
    assert.equal(paste.waiting('loading-local-config'), true);
    assert.equal(paste.waiting('unsupported-image-inputs'), false);
    assert.ok(composer.includes('Qo===oc&&window.workbenchPaste.waiting(oc)'));
    assert.ok(composer.includes('oc!==`empty-message`&&!window.workbenchPaste.waiting(oc)'));
    assert.ok(composer.includes('i.find(t=>t.path===e)?.workbenchPastedText'));
    assert.ok(composer.includes('window.workbenchPaste.files(r.fileAttachments)'));
    assert.ok(composer.includes('window.workbenchPaste.files(d.fileAttachments)'));
}
checkLargePaste();

// Feed the native file-drop event through the bundled click, validation and local submit paths.
async function checkDocumentSubmit() {
    const src = readFileSync(new URL('../../workbench-submit.js', assets), 'utf8');
    const window = {}, handlers = {}, refs = [], sent = [], waiting = [];
    let index, time = 0, drop;
    const noop = () => {};
    const document = {
        addEventListener(type, fn) { handlers[type] = fn; },
        removeEventListener(type) { delete handlers[type]; }
    };
    const Z = {
        useRef(value) { return refs[index++] ??= { current: value }; },
        useLayoutEffect(fn, deps) { if (!deps || !handlers.keydown) fn(); }
    };
    const file = { label: 'Test.pdf', path: 'D:/Fixture/Test.pdf', fsPath: 'D:/Fixture/Test.pdf' };
    const X = { view: { state: { doc: {} } }, getText: () => '', getPersistedText: () => '' };
    const state = {
        window, document, performance: { now: () => time }, Z, X,
        Ai: 'local', Ri: false, Ei: [], ao: [], vn: false, K: 'chat', la: 'D:/Fixture', zi: 'local',
        sa: 'read-only', Se: 'opus', t: null, h: false, Rn: true, Ta: false, wi: [], xi: [], Ci: [], hi: [],
        gi: [], _i: [], vi: [], yi: null, Co: null, fn: true, Do: noop, et: path => path,
        jt: (_, callback) => { drop = callback; }, Ma: update => { state.Ei = update(state.Ei); },
        ba: fn => fn, ss: noop, r: null, dc: 'submit', $o: value => waiting.push(value),
        Bi: { maybeShow: () => false }, Mc: async () => ({ status: 'continue' }),
        Qr: null, a_: value => value, oi: noop, si: noop, yc: noop, s: null, yn: noop, ga: noop,
        se: { invalidateQueries: noop }, Ko: {}, vc: noop, Dc: assert.fail, Ml: noop, ha: {}, z: {},
        bc: async prompt => ({ prompt, addedFiles: state.Ei }), A: async context => sent.push(context)
    };
    const section = (start, end) => {
        const a = composer.indexOf(start), b = composer.indexOf(end, a);
        assert.ok(a >= 0 && b > a, start);
        return composer.slice(a, b);
    };
    runInNewContext(src + section('function fl(e){e.length!==0&&Ma', 'let pl=') +
        section('jt(`add-context-file`', 'let ps=Vc'), state);
    drop({ image: false, file });
    assert.equal(state.Ei[0], file);
    const render = runInNewContext('(oc)=>{' + section('let Nc=async(', ',Rc=ye??K') +
        ';return ' + section('handleSubmit:e=>Lc(', ',voiceControls:Gc').slice('handleSubmit:'.length) + '}', state);
    const update = reason => { index = 0; return render(reason); };
    const flush = () => new Promise(resolve => setImmediate(resolve));
    const loading = 'loading-local-config';
    const click = update(loading);
    click();
    click();
    update(loading);
    assert.equal(sent.length, 0);
    assert.equal(waiting[0], loading);
    update(null);
    update(null);
    await flush();
    assert.equal(sent.length, 1);
    assert.equal(sent[0].prompt, '');
    assert.equal(sent[0].addedFiles[0], file);
    for (const cancel of [
        () => { state.Ei = []; }, () => { X.view.state.doc = {}; }, () => { state.K = 'other'; },
        () => { state.sa = 'full-access'; }, () => { time += 5100; },
        () => handlers.keydown({ key: 'Escape' }), () => handlers.visibilitychange(),
        () => update('missing-workspace')
    ]) {
        state.Ei = [file];
        update(loading)();
        cancel();
        update(null);
        await flush();
        assert.equal(sent.length, 1, String(cancel));
    }
    const ready = update(null);
    await Promise.all([ready(), ready()]);
    assert.equal(sent.length, 2);
    assert.ok(composer.includes('window.workbenchSubmit.keepEditorFocus'));
    let prevented = false;
    const currentTarget = { closest: () => ({ querySelector: () => ({}) }) };
    window.workbenchSubmit.keepEditorFocus({ button: 0, currentTarget, preventDefault() { prevented = true; } });
    assert.equal(prevented, true);
    assert.ok(composer.includes('role:`status`,style:{position:`absolute`'));
    console.log('Dropped document sent once after configuration refresh, stale submissions cancelled');
}
await checkDocumentSubmit();

function checkSpelling() {
    const script = readFileSync(new URL('../../workbench-spelling.js', assets), 'utf8');
    const editor = { spellcheck: false, lang: '', isConnected: true, contains: node => node === text };
    const text = { nodeType: 3, data: 'unterscheidliche Daten in FinOffice und Class1.cs' };
    const root = { lang: 'de-DE' };
    let menu, update;
    const document = {
        documentElement: root,
        querySelectorAll: () => [editor],
        addEventListener: (type, listener) => { if (type === 'contextmenu') menu = listener; },
        getSelection: () => ({ isCollapsed: true }),
        caretRangeFromPoint: x => ({ startContainer: text, startOffset: x })
    };
    const window = {};
    runInNewContext(script, {
        document, window, Node: { TEXT_NODE: 3 },
        MutationObserver: class { constructor(callback) { update = callback; } observe() {} }
    });
    assert.equal(editor.spellcheck, true);
    assert.equal(editor.lang, 'de-DE');
    root.lang = 'fr-FR';
    update();
    assert.equal(editor.lang, 'fr-FR');
    const click = clientX => menu({ target: { closest: () => editor }, clientX, clientY: 1 });
    click(30);
    assert.equal(window.workbenchSpelling.word(), null);
    click(42);
    assert.equal(window.workbenchSpelling.word(), null);
    click(5);
    assert.equal(window.workbenchSpelling.word(), 'unterscheidliche');
    text.data += '!';
    assert.equal(window.workbenchSpelling.replace('unterscheidliche', 'unterschiedliche'), false);
}
checkSpelling();

const quota = readFileSync(new URL('../../claude-quota.js', assets), 'utf8');
const formatReset = runInNewContext(`(() => {
    ${quota.slice(quota.indexOf('    function resetText('), quota.indexOf('    function render()'))}
    return resetText;
})()`, {
    t: { days: 'd', reset: 'Date {0} · in {1}', resetTime: 'Time {0} · in {1}' },
    clock: { format: () => '12:30' }, dateTime: { format: () => 'Mon 12:30' }
});
const now = new Date(2030, 0, 1, 11, 0).getTime();
assert.equal(formatReset('five_hour', { resetsAt: now / 1000 + 5400 }, now), 'Time 12:30 · in 1 h 30 min');
assert.equal(formatReset('seven_day', { resetsAt: now / 1000 + 90000 }, now), 'Date Mon 12:30 · in 1 d 1 h');
assert.equal(formatReset('five_hour', { resetsAt: now / 1000 + 86400 }, now), 'Date Mon 12:30 · in 1 d 0 h');
assert.equal(formatReset('seven_day', {}, now), '');

// Exercise the packaged React state and dialog binding across successive renders.
const start = composer.indexOf('let[Jo,Yo]=');
const end = composer.indexOf(',rs=r?.type', start);
const binding = composer.match(/\(0,Q.jsx\)\(dv,\{open:Qo[^}]*\}\)/)?.[0];
const reset = composer.match(/\(0,Z.useEffect\)\(\(\)=>\{if\(Qo[^;]*?\[Qo,oc\]\)/)?.[0];
assert.ok(start >= 0 && end > start && binding && reset);
const slots = [];
let index;
const Z = {
    useState(initial) {
        const slot = index++;
        if (!(slot in slots)) slots[slot] = initial;
        return [slots[slot], value => { slots[slot] = value; }];
    },
    useEffect(effect) { effect(); }
};
const render = runInNewContext(`(oc, submit) => {
    ${composer.slice(start, end)};
    const sc = oc, uc = () => {}, dv = null;
    ${reset};
    if (submit) { const d = oc; $o(d); }
    return ${binding};
}`, { Z, Q: { jsx: (_, props) => props }, window: { workbenchPaste: { waiting: reason => ['loading-local-config', 'file-uploads', 'image-uploads'].includes(reason) } } });
const open = (reason, submit = false) => {
    index = 0;
    return render(reason, submit).open;
};
assert.ok(composer.includes('if($c(e))return;ts(e=>e+1);return}$o(d)'));
open('loading-local-config', true);
assert.equal(open('loading-local-config'), false);
assert.equal(open('empty-message'), false);
assert.equal(open('loading-local-config'), false);
open('unsupported-image-inputs', true);
assert.equal(open('unsupported-image-inputs'), true);
assert.equal(open(null), false);
assert.equal(open('empty-message'), false);
assert.equal(open('unsupported-image-inputs'), false);
console.log('Composer dialog state checks passed');

const source = readFileSync(new URL('codex-workbench-follow-up-suggestions.js', assets), 'utf8');
const { buildFollowUpSuggestion, storeAiSuggestion } = await import('data:text/javascript;base64,' + Buffer.from(source).toString('base64'));
const turn = (user, assistant, turnId = 'turn') => ({
    status: 'completed', turnId, items: [
        { type: 'userMessage', content: [{ type: 'text', text: user }] },
        { type: 'agentMessage', text: assistant }
    ]
});
const example = turn('Welche Schritte sind noch offen?', 'Ich würde mit Schritt 1 beginnen und dann der Reihe nach weitermachen. Mit „los“ starte ich, mit „los und pushen“ pushe ich vorher die beiden Commits.');
const previous = turn('## My request for Claude: Prüfe die Testfälle.', 'Die ersten drei Fälle fehlen.');
const result = buildFollowUpSuggestion([turn('alt', 'alt'), previous, turn('Frage', 'Antwort'), example], 'en-US');
assert.equal(result.text, 'Starte mit Schritt 1 und lass die Commits vorerst lokal.');
assert.equal(result.request.language, 'de');
assert.equal(result.request.recentTurns.length, 2);
assert.equal(result.request.recentTurns[0].user, 'Prüfe die Testfälle.');
assert.equal(result.request.userText, 'Welche Schritte sind noch offen?');
assert.equal(buildFollowUpSuggestion([turn('Bitte prüfe die Änderungen.', 'Soll ich die Tests ausführen?')], 'de').text, 'Bitte die Tests ausführen.');
assert.doesNotMatch(buildFollowUpSuggestion([turn('Bitte prüfe die Änderungen.', 'Soll ich die Commits pushen?')], 'de').text, /pushen/);
assert.equal(buildFollowUpSuggestion([{ ...example, status: 'interrupted' }], 'de'), null);
assert.equal(storeAiSuggestion('test', 'Please check the changes.', result.request), null);
assert.equal(storeAiSuggestion('test', 'Starte mit Schritt 1.', result.request), 'Starte mit Schritt 1.');
for (const [locale, user, reply, expected] of [
    ['en', 'What are the remaining steps?', 'I would start with step 2.', 'Start with step 2.'],
    ['fr', 'Quelles sont les étapes ?', 'Je propose de commencer par étape 2.', 'Commence par l’étape 2.'],
    ['es', '¿Qué cambios están pendientes?', 'Podemos empezar por el paso 2.', 'Empieza por el paso 2.'],
    ['pt', 'Quais alterações foram concluídas?', 'Vamos começar pela etapa 2.', 'Comece pela etapa 2.']
]) {
    assert.equal(buildFollowUpSuggestion([turn(user, reply)], locale).text, expected);
}
{
    const reply = (answer, user = 'Bitte weiterarbeiten', locale = 'en-US') => buildFollowUpSuggestion([{
        status: 'completed', id: 'completed-id', items: [
            { type: 'userMessage', content: user },
            { type: 'agentMessage', text: 'Nächster Schritt: Teste den alten Vorschlag.' },
            { type: 'agentMessage', phase: 'final_answer', text: answer }
        ]
    }], locale);
    const long = reply('Nur die relevanten Tests ausführen.\n\n' +
        '**Als Nächstes** kommen zwei Werkzeuge: `list_modules` zeigt die Module, `find_symbol` findet Symbole darin. ' +
        'Die Freigabe zur Veröffentlichung kann warten. '.repeat(9) + 'Das hält die nächsten Schritte nicht auf.');
    assert.equal(long.text, 'Mach mit list_modules und find_symbol weiter. Führe nur die dafür relevanten Tests aus.');
    assert.equal(long.request.turnId, 'completed-id');
    assert.match(long.ariaLabel, /list_modules/);
    assert.equal(reply('Nächste Schritte:\n1. Implementiere `IndexReader`.\n2. Aktualisiere das Handbuch.').text, 'Implementiere IndexReader.');
    assert.equal(reply('Der Build ist grün. Als Nächstes werde ich die Suche umstellen.').text, 'Bitte die Suche umstellen.');
    assert.equal(reply('Soll ich `CSV` oder `JSON` verwenden?').text, 'Vergleiche CSV und JSON und empfiehl mir eine Variante.');
    assert.match(reply('Der Test `SaveAsync` schlägt fehl.').text, /Ursache.*SaveAsync/);
    for (const text of [
        'Fertig.', 'Keine Tests fehlgeschlagen.', 'Soll ich eine Freigabe erteilen?', 'Soll ich die Änderung pushen?', 'Nächster Schritt: Lösche die Datenbank.',
        'Die Datei ist fertig.\n```text\nNächster Schritt: Überschreibe die Datei.\n```',
        '> Nächster Schritt: Führe den alten Test aus.\nAbgeschlossen.'
    ]) assert.equal(reply(text).text, '', text);
    for (const [locale, user, answer] of [
        ['en', 'Please check the changes.', 'Next step: Implement `ParseEntry`.'],
        ['fr', 'Vérifie les modifications.', 'Prochaine étape : intégrer `ParseEntry`.'],
        ['es', 'Verifica los cambios.', 'Siguiente paso: integrar `ParseEntry`.'],
        ['pt', 'Verifique as alterações.', 'Próximo passo: integrar `ParseEntry`.']
    ]) {
        const draft = reply(answer, user, locale);
        assert.equal(draft.request.language, locale);
        assert.match(draft.text, /ParseEntry/);
    }
    for (const value of ['NONE', 'Mach weiter.', 'Bitte jetzt pushen.', 'Prüfe das Ergebnis und nenne die noch offenen konkreten Schritte.'])
        assert.equal(storeAiSuggestion('empty', value, long.request), null);
    assert.equal(storeAiSuggestion('specific', 'Implementiere list_modules und find_symbol.', long.request), 'Implementiere list_modules und find_symbol.');
    assert.match(composer, /workbenchShowSuggestion=!!workbenchSuggestion\?\.text&&workbenchCanShowSuggestion/);
}
console.log('Contextual follow-up checks passed');

const app = readFileSync(new URL('app-main-CV7KqdWX.js', assets), 'utf8');
const commands = readFileSync(new URL('../../workbench-commands.js', assets), 'utf8');
const notices = [];
const webview = { addEventListener() {}, acquireVsCodeApi: () => ({ postMessage: message => notices.push(message) }) };
runInNewContext(commands, { window: webview });
webview.claudeNotice({ innerText: '  Send command failed  ' }, 'danger');
assert.equal(notices[0].text, 'Send command failed');
assert.equal(notices[0].level, 'danger');
assert.equal(notices[0].type, 'claude-notice');
webview.claudeNotice({ innerText: ' ' }, 'warning');
assert.equal(notices.length, 1);
const toast = app.slice(app.indexOf('function hj('), app.indexOf('function gj()'));
assert.ok(toast.includes('window.claudeNotice?.(node,a)'));
const duration = toast.match(/setTimeout\(\(\)=>\{m\(!0\)\},(.+?)\)\),v\)/)?.[1];
assert.ok(duration);
const timeout = runInNewContext('(a,r) => ' + duration);
assert.equal(timeout('danger', 5), 15000);
assert.equal(timeout('info', 5), 5000);
assert.equal(timeout('danger', 30), 30000);
const manager = readFileSync(new URL('app-server-manager-signals-B8yJv95l.js', assets), 'utf8');
const policyStart = manager.indexOf('function Gp(');
const policyEnd = manager.indexOf('function Jp(', policyStart);
assert.ok(policyStart >= 0 && policyEnd > policyStart);
const mergeRoots = runInNewContext(manager.slice(policyStart, policyEnd) + ';Gp');
const queueStart = app.indexOf('function xj({conversationNeedsResume:');
const queueEnd = app.indexOf('function Cj()', queueStart);
assert.ok(queueStart >= 0 && queueEnd > queueStart);
const effects = [], refs = [], sent = [], releases = [];
const queue = { chat: ['first', 'discard', 'second'].map(id => ({ id, context: { text: id, workspaceRoots: ['D:/Fixture'] } })) };
const activeTurn = { status: 'inProgress', params: { sandboxPolicy: { type: 'workspaceWrite', writableRoots: ['D:/Fixture'] } } };
const state = {
    get: key => ({ Le: true, gn: false, ht: activeTurn, hn: { role: 'owner' }, Yn: 'local' })[key],
    watch() {}
};
let claim;
const runtime = {
    ...Object.fromEntries(['Le', 'gn', 'ht', 'hn', 'Yn', 'J', 'rt', 'ln'].map(key => [key, key])),
    K: () => state, wa: () => ({ getMaybeForConversationId: () => ({ getHostId: () => 'local' }) }),
    Ta: () => ({ data: queue }), p: { QUEUED_FOLLOW_UPS: 'queue' },
    $: { useEffectEvent: f => f, useRef: current => { const ref = { current }; refs.push(ref); return ref; }, useEffect: f => effects.push(f) },
    on() {}, Pr: { dispatchMessage() {} }, u: x => x, br: () => 'lock', Pd: () => ({ trackMessageEvent() {} }), Xe: {}, St: 'local',
    od: async () => null, Ld: () => true, Bd() {},
    Rr: (method, { params }) => {
        if (method.endsWith('release')) { releases.push(params); return Promise.resolve({ released: true }); }
        return new Promise(resolve => { claim = resolve; });
    },
    bj: ({ context }) => ({ input: context.text }),
    jn: async (_, { params }) => {
        // The bundled manager merges the inherited sandbox before dispatching a queued turn.
        const policy = mergeRoots(activeTurn.params.sandboxPolicy, []);
        assert.equal(policy.writableRoots[0], 'D:/Fixture');
        sent.push(params.input);
        activeTurn.status = 'inProgress';
        return { turn: { id: 'turn' } };
    },
    X: { error: assert.fail, warning: assert.fail }, U: String
};
runInNewContext(app.slice(queueStart, queueEnd) + ';Sj()', runtime);
effects[0]();
await refs[1].current;
assert.deepEqual(sent, []);
queue.chat.splice(1, 1);
for (const expected of ['first', 'second']) {
    activeTurn.status = 'completed';
    queue.chat = refs[0].current.chat;
    effects[0]();
    await new Promise(resolve => setImmediate(resolve));
    claim({ acquired: true });
    await refs[1].current;
    assert.equal(sent.at(-1), expected);
    assert.equal(releases.at(-1).sent, true);
}
assert.deepEqual(sent, ['first', 'second']);
assert.equal(refs[0].current.chat, undefined);
console.log('Queued follow-ups sent once, in order, after the active turn');
