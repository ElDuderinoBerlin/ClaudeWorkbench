import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { runInNewContext } from 'node:vm';

const assets = new URL('../ClaudeVsix/UI/Webview/webview/assets/', import.meta.url);
const composer = readFileSync(new URL('composer-B3BCMq_W.js', assets), 'utf8');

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
}`, { Z, Q: { jsx: (_, props) => props } });
const open = (reason, submit = false) => {
    index = 0;
    return render(reason, submit).open;
};
assert.ok(composer.includes('if($c(e))return;ts(e=>e+1);return}$o(d)'));
open('loading-local-config', true);
assert.equal(open('loading-local-config'), true);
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
console.log('Contextual follow-up checks passed');
