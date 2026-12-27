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
