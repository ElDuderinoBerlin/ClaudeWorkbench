// Runs the built worker against a simulated CLI. Set WORKBENCH_WORKER to test another executable.
import assert from 'node:assert/strict';
import { execFileSync, spawn } from 'node:child_process';
import { randomUUID } from 'node:crypto';
import { copyFileSync, existsSync, mkdirSync, mkdtempSync, readdirSync, readFileSync, rmSync, statSync, writeFileSync } from 'node:fs';
import net from 'node:net';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { createInterface } from 'node:readline';
import { after, before, test } from 'node:test';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const windows = process.platform === 'win32';
const worker = process.env.WORKBENCH_WORKER ??
    resolve(here, '../../ClaudeVsix/bin/Release/net472/claude-worker/ClaudeWorker.exe');
const wait = milliseconds => new Promise(done => setTimeout(done, milliseconds));
let cli;

before(() => {
    cli = mkdtempSync(join(tmpdir(), 'claude-fixture-'));
    execFileSync('dotnet', ['build', join(here, 'fake-claude', 'claude.csproj'), '-c', 'Release', '-o', cli, '-v', 'quiet', '--nologo'], { stdio: 'inherit' });
    if (!windows) copyFileSync(join(cli, 'claude'), join(cli, 'claude.exe'));
});
after(() => rmSync(cli, { recursive: true, force: true, maxRetries: 5 }));

async function until(condition, message, timeout = 15000) {
    for (const end = Date.now() + timeout; Date.now() < end; await wait(20)) if (await condition()) return;
    assert.fail(message);
}

class Host {
    constructor(t) {
        this.root = mkdtempSync(join(tmpdir(), 'claude-worker-test-'));
        this.workspace = join(this.root, 'workspace');
        this.fixtures = join(this.root, 'fixture');
        this.data = join(this.root, 'data', 'ClaudeVsix');
        for (const folder of [this.workspace, this.fixtures, this.data]) mkdirSync(folder, { recursive: true });
        t.after(async () => {
            this.kill();
            await wait(300);
            rmSync(this.root, { recursive: true, force: true, maxRetries: 5 });
        });
        this.start();
    }

    // WORKBENCH_DATA keeps the tests away from the chats of the current user.
    start(shared = true) {
        this.name = 'ClaudeWorkbench-' + randomUUID();
        this.process = spawn(worker, shared ? ['shared', this.name] : ['app-server'], {
            stdio: shared ? 'ignore' : ['pipe', 'pipe', 'ignore'],
            env: { ...process.env, FIXTURE_DIR: this.fixtures, WORKBENCH_DATA: this.data }
        });
        this.shared = shared;
    }

    kill() { this.process.kill('SIGKILL'); }
    configure(values) { writeFileSync(join(this.fixtures, 'fixture.json'), JSON.stringify(values)); }
    launches(kind) { return readdirSync(this.fixtures).filter(name => name.startsWith(kind + '-')).length; }

    async connect() {
        let input = this.process.stdin;
        let output = this.process.stdout;
        if (this.shared) {
            const pipe = windows ? '\\\\.\\pipe\\' + this.name : join(tmpdir(), 'CoreFxPipe_' + this.name);
            await until(() => new Promise(done => {
                input = output = net.connect(pipe);
                input.once('connect', () => done(true));
                input.once('error', () => done(false));
            }), 'The worker did not open its pipe');
            input.on('error', () => { });
            input.write('app-server\n');
        }
        const pending = new Map();
        const notes = [];
        let id = 0;
        let closed = false;
        output.on('close', () => { closed = true; for (const done of pending.values()) done({ closed }); });
        createInterface({ input: output }).on('error', () => { }).on('line', line => {
            const message = JSON.parse(line.replace(/^\uFEFF/, ''));
            if (message.id === undefined) notes.push(message);
            else { pending.get(message.id)?.(message); pending.delete(message.id); }
        });
        const request = (method, params = {}, settings = {}) => new Promise(done => {
            if (closed) return done({ closed });
            pending.set(++id, done);
            input.write(JSON.stringify({
                id, method, params, cwd: this.workspace, workspace: this.workspace,
                settings: { 'claude-executable': join(cli, 'claude.exe'), 'claude-model': 'sonnet', language: 'en', ...settings }
            }) + '\n');
        });
        const client = {
            request, notes, close: () => input.destroy(),
            newChat: async () => (await request('thread/start')).result.thread.id,
            read: async threadId => (await request('thread/read', { threadId })).result.thread,
            send: async (threadId, text, input = [{ type: 'text', text }], extra = {}) => {
                const reply = await request('turn/start', { threadId, input, ...extra });
                assert.ok(reply.result, JSON.stringify(reply.error));
                let turn;
                await until(() => turn = notes.find(note => note.method === 'turn/completed' &&
                    note.params.turn.id === reply.result.turn.id)?.params.turn, 'The turn did not finish');
                return turn;
            }
        };
        return client;
    }
}

const texts = chat => chat.turns.map(turn => turn.items[0].content[0].text);

test('Tool progress stays separate from the live answer and restored chat in both modes', async t => {
    const host = new Host(t);
    const events = [];
    const emit = (type, fields = {}, parent = null) =>
        events.push({ type: 'stream_event', parent_tool_use_id: parent, event: { type, ...fields } });
    const text = (value, parent) => emit('content_block_delta', { delta: { type: 'text_delta', text: value } }, parent);
    const updates = Array.from({ length: 32 }, (_, i) => 'Step ' + i + '.');
    for (const update of updates) {
        emit('message_start');
        emit('content_block_start', { content_block: { type: 'text' } });
        text(update.slice(0, 3));
        text(update.slice(3));
        emit('content_block_stop');
        emit('content_block_start', { content_block: { type: 'tool_use' } });
        emit('content_block_delta', { delta: { type: 'input_json_delta', partial_json: '{}' } });
        emit('content_block_stop');
        emit('message_stop');
    }
    emit('message_start');
    emit('content_block_delta', { delta: { type: 'thinking_delta', thinking: 'hidden' } });
    text('## Result');
    emit('content_block_stop');
    emit('content_block_start', { content_block: { type: 'text' } });
    const body = 'A long paragraph with **Markdown**.\n'.repeat(500);
    text(body.slice(0, 18));
    emit('message_start', {}, 'child');
    text('nested tool output', 'child');
    emit('message_stop', {}, 'child');
    text(body.slice(18));
    emit('message_stop');
    const result = '## Result\n\n' + body;
    host.configure({ events, result });

    for (const shared of [true, false]) {
        if (!shared) { host.kill(); host.start(false); }
        const client = await host.connect();
        const chat = await client.newChat();
        const turn = await client.send(chat, 'go');
        assert.equal(turn.status, 'completed', turn.error?.message);
        const live = new Map();
        const finished = [];
        for (const { method, params } of client.notes) {
            if (params.turnId !== turn.id) continue;
            if (method === 'item/started') {
                // An early final_answer hides the working indicator while tools still run.
                assert.equal(params.item.phase, 'commentary');
                assert.equal(finished.length, live.size);
                live.set(params.item.id, params.item.text);
            }
            if (method === 'item/agentMessage/delta') {
                assert.ok(live.has(params.itemId));
                live.set(params.itemId, live.get(params.itemId) + params.delta);
            }
            if (method === 'item/completed') finished.push(params.item);
        }
        assert.equal(live.size, updates.length + 1);
        assert.deepEqual([...live.values()], [...updates, result]);
        assert.deepEqual(finished.map(item => item.id), [...live.keys()]);
        assert.deepEqual(finished.slice(0, -1).map(item => item.text), updates);
        assert.ok(finished.slice(0, -1).every(item => item.phase === 'commentary'));
        assert.equal(finished.at(-1).phase, 'final_answer');
        for (const saved of [turn, (await client.read(chat)).turns[0]]) {
            assert.deepEqual(saved.items.filter(item => item.type === 'agentMessage').map(item => item.text), [result]);
        }
    }
});

test('Background results never finish a different prompt on parallel pipes or a reused CLI', async t => {
    const host = new Host(t);
    host.configure({ taskResults: true });
    const clients = await Promise.all([host.connect(), host.connect()]);
    await Promise.all(clients.map(async (client, i) => {
        const chat = await client.newChat();
        const expected = [];
        for (const prompt of ['first', 'second', 'third']) {
            const message = i + ' ' + prompt;
            const turn = await client.send(chat, message);
            assert.equal(turn.status, 'completed', turn.error?.message);
            expected.push('Reply to ' + message);
            assert.equal(turn.items.at(-1).text, expected.at(-1));
        }
        assert.deepEqual((await client.read(chat)).turns.map(turn => turn.items.at(-1).text), expected);
    }));
    assert.equal(host.launches('chat'), 2);
});

test('An empty final result fails visibly without replay and discards the pooled CLI', async t => {
    const host = new Host(t);
    for (const shared of [true, false]) {
        if (!shared) { host.kill(); host.start(false); }
        host.configure({ onlyEmpty: true });
        const client = await host.connect();
        const chat = await client.newChat();
        const count = host.launches('chat');
        const turn = await client.send(chat, 'no reply');
        assert.equal(turn.status, 'failed');
        assert.ok(turn.error.message.trim());
        assert.equal(host.launches('chat'), count + 1);
        host.configure({});
        assert.equal((await client.send(chat, 'next')).items.at(-1).text, 'Reply to next');
        assert.equal(host.launches('chat'), count + 2);
    }
});

test('A failing CLI reports its own message in both modes', async t => {
    const host = new Host(t);
    host.configure({ error: 'Error: OAuth token revoked. Run claude auth login' });
    for (const shared of [true, false]) {
        if (!shared) { host.kill(); host.start(false); }
        const client = await host.connect();
        const turn = await client.send(await client.newChat(), 'hello');
        assert.equal(turn.status, 'failed');
        assert.match(turn.error.message, /OAuth token revoked/);
    }
});

test('Stop is answered while the account and models are being read', async t => {
    const host = new Host(t);
    const client = await host.connect();
    const chat = await client.newChat();
    host.configure({ authDelay: 3000, modelDelay: 3000, turnDelay: 30000 });
    const turn = (await client.request('turn/start', { threadId: chat, input: [{ type: 'text', text: 'long' }] })).result.turn;
    await until(() => host.launches('chat') === 1, 'The turn did not start');
    const lookups = [client.request('account/read', { refresh: true }), client.request('model/list'),
        client.request('config/read', {}, { 'claude-model': 'fable' })];
    await wait(200);
    const begin = Date.now();
    assert.equal((await client.request('turn/interrupt', { threadId: chat, turnId: turn.id })).result.accepted, true);
    assert.ok(Date.now() - begin < 500, `Stop took ${Date.now() - begin} ms`);
    for (const reply of await Promise.all(lookups)) assert.ok(reply.result, JSON.stringify(reply.error));
});

test('Concurrent lookups share one CLI process and requests keep their order', async t => {
    const host = new Host(t);
    host.configure({ authDelay: 500, modelDelay: 500 });
    const client = await host.connect();
    await Promise.all([1, 2, 3].flatMap(() => [client.request('account/read'), client.request('model/list')]));
    assert.equal(host.launches('auth'), 1);
    assert.equal(host.launches('isolated'), 1);
    const chat = await client.newChat();
    host.configure({ modelDelay: 500, authDelay: 0 });
    await client.request('account/read', { refresh: true });
    const order = [];
    await Promise.all([
        client.request('thread/read', { threadId: chat }, { 'claude-model': 'fable' }).then(() => order.push('first')),
        client.request('thread/name/set', { threadId: chat, name: 'Name' }).then(() => order.push('second'))]);
    assert.deepEqual(order, ['first', 'second']);
});

test('Two windows add turns to the same chat without losing any', async t => {
    const host = new Host(t);
    const first = await host.connect();
    const chat = await first.newChat();
    await first.send(chat, 'one');
    const second = await host.connect();
    assert.deepEqual(texts(await second.read(chat)), ['one']);
    await first.send(chat, 'two');
    await second.send(chat, 'three');
    await Promise.all([first.send(chat, 'four'), second.send(chat, 'five')]);
    await second.request('thread/name/set', { threadId: chat, name: 'Renamed' });
    await first.send(chat, 'six');
    for (const client of [first, second, await host.connect()]) {
        const saved = await client.read(chat);
        assert.deepEqual(texts(saved).slice(0, 3), ['one', 'two', 'three']);
        assert.deepEqual(texts(saved).slice(3, 5).sort(), ['five', 'four']);
        assert.equal(texts(saved)[5], 'six');
        assert.equal(saved.name, 'Renamed');
    }
    const other = await first.newChat();
    await first.send(other, 'new');
    assert.ok((await second.request('history/list')).result.some(item => item.id === other));
});

test('Chats of an earlier version are imported once and kept as a backup', async t => {
    const host = new Host(t);
    const id = randomUUID();
    writeFileSync(join(host.data, 'threads.json'), JSON.stringify({ [id]: {
        id, preview: 'old', cwd: host.workspace, workspace: host.workspace, updatedAt: 5,
        turns: [{ id: 'a', status: 'completed', items: [{ type: 'userMessage', content: [{ type: 'text', text: '2026-01-02T03:04:05Z' }] }] }] } }));
    const client = await host.connect();
    assert.deepEqual(texts(await client.read(id)), ['2026-01-02T03:04:05Z']);
    await client.send(id, 'next');
    assert.deepEqual(texts(await (await host.connect()).read(id)), ['2026-01-02T03:04:05Z', 'next']);
    assert.ok(existsSync(join(host.data, 'threads.json.migrated')) && !existsSync(join(host.data, 'threads.json')));
});

test('A chat that cannot be saved reports a notice and is stored with the next turn', async t => {
    const host = new Host(t);
    const client = await host.connect();
    const chat = await client.newChat();
    await client.send(chat, 'one');
    const file = join(host.data, 'threads', chat + '.json');
    await until(() => existsSync(file), 'The first turn was not stored');
    const saved = readFileSync(file);
    rmSync(file);
    mkdirSync(file);
    await client.send(chat, 'two');
    await until(() => client.notes.some(note => note.method === 'runtime/notice'), 'The failed save was not reported');
    rmSync(file, { recursive: true });
    writeFileSync(file, saved);
    await client.send(chat, 'three');
    assert.deepEqual(texts(await (await host.connect()).read(chat)), ['one', 'two', 'three']);
});

test('A damaged history file costs one chat and never the extension', async t => {
    const host = new Host(t);
    writeFileSync(join(host.data, 'threads.json'), '{"abc": {"id": ');
    let client = await host.connect();
    assert.deepEqual((await client.request('history/list')).result, []);
    assert.ok(client.notes.some(note => note.method === 'runtime/notice' && note.params.text.includes('threads.json.damaged-')));
    const good = await client.newChat();
    await client.send(good, 'good');
    const folder = join(host.data, 'threads');
    writeFileSync(join(folder, randomUUID() + '.json'), '');
    writeFileSync(join(folder, randomUUID() + '.json'), Buffer.alloc(64));
    client = await host.connect();
    assert.deepEqual((await client.request('history/list')).result.map(item => item.id), [good]);
    assert.equal(readdirSync(folder).filter(name => name.includes('.damaged-')).length, 2);
    // The window that still has the chat in memory restores it.
    await client.read(good);
    const listed = await host.connect();
    assert.equal((await listed.request('history/list')).result.length, 1);
    writeFileSync(join(folder, good + '.json'), '{');
    await client.send(good, 'again');
    assert.deepEqual(texts(await (await host.connect()).read(good)), ['good', 'again']);
    // A window that has only listed the chat reads the restored file.
    assert.deepEqual(texts(await listed.read(good)), ['good', 'again']);
    // Without a copy in memory, the chat leaves the list and the file is set aside.
    const late = await host.connect();
    assert.equal((await late.request('history/list')).result.length, 1);
    writeFileSync(join(folder, good + '.json'), '{');
    assert.ok((await late.request('thread/read', { threadId: good })).error);
    assert.deepEqual((await late.request('history/list')).result, []);
    assert.equal(readdirSync(folder).filter(name => name.includes('.damaged-')).length, 4);
});

test('A listed chat shows changes of another window before and after it is opened', async t => {
    const host = new Host(t);
    const first = await host.connect();
    const chat = await first.newChat();
    await first.send(chat, 'one');
    const second = await host.connect();
    const title = async () => (await second.request('history/list')).result.map(item => item.title);
    assert.deepEqual(await title(), ['one']);
    await first.request('thread/name/set', { threadId: chat, name: 'Named "later" 2024-01-01T00:00:00Z' });
    assert.deepEqual(await title(), ['Named "later" 2024-01-01T00:00:00Z']);
    await second.request('thread/name/set', { threadId: chat, name: 'By the second window' });
    assert.deepEqual(texts(await first.read(chat)), ['one']);
    await second.send(chat, 'two');
    await first.send(chat, 'three');
    assert.deepEqual(texts(await second.read(chat)), ['one', 'two', 'three']);
    // An empty chat stays hidden, and an unusual but valid file is still listed.
    const folder = join(host.data, 'threads');
    const id = randomUUID();
    writeFileSync(join(folder, id + '.json'), JSON.stringify({ id, cwd: host.workspace, workspace: host.workspace, preview: '', turns: [] }));
    assert.equal((await second.request('history/list')).result.length, 1);
    const stored = JSON.parse(readFileSync(join(folder, chat + '.json'), 'utf8'));
    writeFileSync(join(folder, id + '.json'), '\ufeff' + JSON.stringify({ ...stored, id, name: 'Copy' }, null, 2));
    const third = await host.connect();
    assert.equal((await third.request('history/list')).result.length, 2);
    assert.deepEqual(texts(await third.read(id)), ['one', 'two', 'three']);
});

test('Images are stored once outside the chat and return unchanged', async t => {
    const host = new Host(t);
    const url = 'data:image/png;base64,' + Buffer.alloc(1_000_000, 7).toString('base64');
    const id = randomUUID();
    const content = [{ type: 'text', text: 'image' }, { type: 'image', url }];
    writeFileSync(join(host.data, 'threads.json'), JSON.stringify({ [id]: { id, cwd: host.workspace, workspace: host.workspace,
        turns: [{ id: 'a', status: 'completed', items: [{ type: 'userMessage', content }] }] } }));
    const client = await host.connect();
    const turn = await client.send(id, '', content, { attachmentData: [{ type: 'image', url }] });
    assert.deepEqual(turn.items[0].content, content);
    const file = join(host.data, 'threads', id + '.json');
    await until(async () => (await (await host.connect()).read(id)).turns.length === 2, 'The turn was not stored');
    assert.ok(statSync(file).size < 5000);
    const images = join(host.data, 'images');
    assert.equal(readdirSync(images).length, 1);
    for (const saved of (await (await host.connect()).read(id)).turns) assert.deepEqual(saved.items[0].content, content);
    rmSync(images, { recursive: true });
    assert.match((await client.read(id)).turns[0].items[0].content[1].text, /no longer available/);
});

test('Archived chats stay archived and unknown methods fail visibly', async t => {
    const host = new Host(t);
    const client = await host.connect();
    const chat = await client.newChat();
    await client.send(chat, 'one');
    assert.deepEqual((await client.request('thread/archive', { threadId: chat })).result, {});
    const later = await host.connect();
    const list = async archived => (await later.request('thread/list', { archived })).result.data.map(item => item.id);
    assert.deepEqual((await later.request('history/list')).result, []);
    assert.deepEqual([await list(false), await list(true)], [[], [chat]]);
    assert.equal((await later.request('thread/unarchive', { threadId: chat })).result.thread.id, chat);
    assert.deepEqual([await list(false), await list(true)], [[chat], []]);
    await client.request('thread/archive', { threadId: chat });
    await later.send(chat, 'two');
    assert.deepEqual(await list(false), [chat]);
    assert.match((await client.request('thread/fork', { threadId: chat })).error.message, /thread\/fork/);
    assert.deepEqual((await client.request('thread/unsubscribe', { threadId: chat })).result, {});
});

test('Archiving a chat ends its running turn', async t => {
    const host = new Host(t);
    const client = await host.connect();
    const chat = await client.newChat();
    host.configure({ turnDelay: 30000 });
    await client.request('turn/start', { threadId: chat, input: [{ type: 'text', text: 'long' }] });
    await client.request('thread/archive', { threadId: chat });
    await until(() => client.notes.some(note => note.method === 'turn/completed'), 'The archived chat kept running');
    assert.deepEqual((await (await host.connect()).request('history/list')).result, []);
});

test('A chat survives the end of the worker during its first turn', async t => {
    const host = new Host(t);
    host.configure({ turnDelay: 30000 });
    let client = await host.connect();
    const chat = await client.newChat();
    await client.request('turn/start', { threadId: chat, input: [{ type: 'text', text: 'one' }] });
    const file = join(host.data, 'threads', chat + '.json');
    await until(() => existsSync(file) && JSON.parse(readFileSync(file, 'utf8')).sessionId, 'The running turn was not stored');
    const session = JSON.parse(readFileSync(file, 'utf8')).sessionId;

    // Another window does not show a turn whose end it would never hear about.
    const second = await host.connect();
    assert.deepEqual((await second.read(chat)).turns, []);

    host.kill();
    await wait(300);
    host.configure({});
    host.start();
    client = await host.connect();
    const saved = await client.read(chat);
    assert.deepEqual([saved.turns[0].status, texts(saved)[0], saved.turns[0].owner], ['interrupted', 'one', undefined]);
    assert.equal((await client.send(chat, 'two')).status, 'completed');
    assert.deepEqual(texts(await client.read(chat)), ['one', 'two']);
    assert.equal(JSON.parse(readFileSync(file, 'utf8')).sessionId, session);
});

test('A turn of another window appears after it has finished', async t => {
    const host = new Host(t);
    host.configure({ turnDelay: 1000 });
    const first = await host.connect();
    const second = await host.connect();
    const chat = await first.newChat();
    const running = first.send(chat, 'one');
    await until(async () => (await second.request('history/list')).result.length === 1, 'The chat did not appear');
    assert.deepEqual((await second.read(chat)).turns, []);
    await running;
    await until(async () => (await second.read(chat)).turns.length === 1, 'The finished turn did not appear');
    assert.equal((await second.read(chat)).turns[0].status, 'completed');
});
