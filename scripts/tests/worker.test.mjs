// Runs the built worker against a simulated CLI. Set WORKBENCH_WORKER to test another executable.
import assert from 'node:assert/strict';
import { execFileSync, spawn } from 'node:child_process';
import { randomUUID } from 'node:crypto';
import { copyFileSync, cpSync, existsSync, mkdirSync, mkdtempSync, readdirSync, rmSync, writeFileSync } from 'node:fs';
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
