import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtempSync, readdirSync, readFileSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { createHash } from 'node:crypto';
import {
  createConnectionLogger,
  createConsoleServer,
  createDiscoveryResponder,
  createWifiWatcher,
  discoveryReply,
  firewallWarningLines,
  subnet24,
  ufwAllowCommands,
  ufwEnabled,
  wifiListenAddresses,
} from './experiment-console.mts';
import { createSocket } from 'node:dgram';

async function fixture(t: any, logger?: any) {
  const directory = mkdtempSync(join(tmpdir(), 'wheelchair-console-'));
  let now = 100000;
  const app = createConsoleServer({
    dataDirectory: directory,
    port: 0,
    now: () => now,
    logger,
  });
  const address: any = await app.listen();
  const url = 'http://127.0.0.1:' + address.port;
  const page = await fetch(url);
  const html = await page.text();
  const cookie = page.headers.get('set-cookie')!.split(';')[0];
  const csrf = /name="csrf" content="([a-f0-9]+)"/.exec(html)![1];
  const api = async (path: string, body?: any, extra: any = {}) =>
    fetch(url + path, {
      method: body === undefined ? 'GET' : 'POST',
      headers: { cookie, 'X-CSRF-Token': csrf, 'Content-Type': 'application/json', ...extra },
      body: body === undefined ? undefined : JSON.stringify(body),
    });
  const id = '0123456789abcdef0123456789abcdef',
    code = '765432';
  const hello = () =>
    fetch(url + '/device/hello', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        schema: 3,
        deviceId: id,
        codeHash: createHash('sha256')
          .update(id + ':' + code)
          .digest('hex'),
      }),
    });
  t.after(async () => {
    await app.close();
    rmSync(directory, { recursive: true, force: true });
  });
  return {
    app,
    directory,
    url,
    api,
    hello,
    id,
    code,
    advance: (ms: number) => {
      now += ms;
    },
    pair: async () => {
      await hello();
      assert.equal((await api('/api/pair', { deviceId: id, code })).status, 200);
      return (await (await hello()).json()).pairToken as string;
    },
    html,
  };
}
test('local console pairs only the matching headset and serves offline assets', async (t) => {
  const f = await fixture(t);
  assert.match(f.html, /ゴーグルと接続する/);
  assert.equal((await f.api('/api/pair', { deviceId: f.id, code: f.code })).status, 400);
  await f.hello();
  assert.equal((await f.api('/api/pair', { deviceId: f.id, code: '000000' })).status, 400);
  assert.ok(await f.pair());
  assert.equal((await fetch(f.url + '/console.js')).status, 200);
  assert.equal((await fetch(f.url + '/console.css')).status, 200);
  assert.equal((await fetch(f.url + '/api/state')).status, 401);
  assert.equal((await f.api('/api/heartbeat', {}, { 'X-CSRF-Token': 'wrong' })).status, 403);
  assert.equal((await f.api('/api/heartbeat', {}, { origin: 'https://example.com' })).status, 403);
});
test('expired browser leases and old queued commands cannot drive the headset', async (t) => {
  const f = await fixture(t);
  const token = await f.pair();
  const exchange = async (result?: any) =>
    (
      await fetch(f.url + '/device/exchange', {
        method: 'POST',
        headers: { 'X-Device-Token': token, 'Content-Type': 'application/json' },
        body: JSON.stringify({
          state: { schema: 3, visitId: 'v', revision: 1, running: false },
          result,
        }),
      })
    ).json();
  await f.api('/api/heartbeat', {});
  await exchange();
  const command = await f.api('/api/command', { action: 'start', visitId: 'v', revision: 1 });
  assert.equal(command.status, 202);
  const id = (await command.json()).id;
  assert.equal(
    (await f.api('/api/command', { action: 'start', visitId: 'v', revision: 1 })).status,
    409,
  );
  assert.equal((await exchange()).command.id, id);
  assert.equal((await exchange({ id, ok: true })).command, null);
  await f.api('/api/command', { action: 'start', visitId: 'v', revision: 1 });
  f.advance(3001);
  const stale = await exchange();
  assert.equal(stale.operatorConnected, false);
  assert.equal(stale.command, null);
  assert.equal(
    (await f.api('/api/command', { action: 'start', visitId: 'v', revision: 1 })).status,
    409,
  );
  assert.equal(
    (
      await fetch(f.url + '/device/exchange', {
        method: 'POST',
        headers: { 'X-Device-Token': 'bad' },
        body: '{}',
      })
    ).status,
    401,
  );
});
test('independent preparation and free-run commands do not persist operator data', async (t) => {
  const f = await fixture(t);
  const token = await f.pair();
  await f.api('/api/heartbeat', {});
  await f.api('/api/record', {
    visitId: 'existing',
    entry: { id: 'before', type: 'understanding', notes: 'keep' },
  });
  const before = readFileSync(join(f.directory, 'existing/operator.json'), 'utf8');
  const exchange = async (result?: any) =>
    (
      await fetch(f.url + '/device/exchange', {
        method: 'POST',
        headers: { 'X-Device-Token': token, 'Content-Type': 'application/json' },
        body: JSON.stringify({
          state: {
            schema: 3,
            visitId: 'existing',
            revision: 1,
            running: false,
            preparation: { mode: 'free' },
          },
          result,
        }),
      })
    ).json();
  await exchange();
  for (const action of [
    'prep.register',
    'prep.motion',
    'prep.feedback',
    'prep.free',
    'prep.check.motion',
    'prep.check.still',
    'prep.check.forward',
    'prep.check.backward',
    'prep.check.left',
    'prep.check.right',
    'prep.check.visual',
    'prep.check.audio',
    'prep.freeVisual',
    'prep.freeAuditory',
    'prep.cancel',
    'prep.confirmStopped',
    'abort',
  ]) {
    const reply = await f.api('/api/command', { action, visitId: 'existing', revision: 1 });
    assert.equal(reply.status, 202, action);
    const id = (await reply.json()).id;
    assert.equal((await exchange()).command.action, action);
    await exchange({ id, ok: true });
  }
  assert.equal(readFileSync(join(f.directory, 'existing/operator.json'), 'utf8'), before);
  assert.deepEqual(readdirSync(f.directory), ['existing']);
});
test('record transfer verifies checksums, keeps originals and removes incomplete copies', async (t) => {
  const f = await fixture(t);
  const token = await f.pair();
  await f.api('/api/heartbeat', {});
  const data = Buffer.from('PK\x03\x04test-archive');
  const digest = createHash('sha256').update(data).digest('hex');
  const upload = (sha: string) =>
    fetch(f.url + '/device/export', {
      method: 'PUT',
      headers: {
        'X-Device-Token': token,
        'X-Content-SHA256': sha,
        'X-Export-Name': 'WheelchairResearch-test.zip',
      },
      body: data,
    });
  assert.equal((await upload('a'.repeat(64))).status, 400);
  assert.deepEqual(readdirSync(f.directory), []);
  assert.equal((await upload(digest)).status, 200);
  const state = await (await f.api('/api/state')).json();
  assert.equal(state.archives[0].sha256, digest);
  const archive = await f.api('/api/archive/' + state.archives[0].id);
  assert.deepEqual(Buffer.from(await archive.arrayBuffer()), data);
  assert.deepEqual(data, Buffer.from('PK\x03\x04test-archive'));
  assert.equal(readdirSync(f.directory).filter((p) => p.endsWith('.partial')).length, 0);
});

test('protocol mismatch is rejected and operator records are idempotent', async (t) => {
  const f = await fixture(t);
  const bad = await fetch(f.url + '/device/hello', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ schema: 1 }),
  });
  assert.equal(bad.status, 409);
  const entry = { id: 'entry-1', type: 'timing', trialId: 't1', seconds: 12.34 };
  assert.equal((await f.api('/api/record', { visitId: 'visit-1', entry })).status, 200);
  assert.equal((await f.api('/api/record', { visitId: 'visit-1', entry })).status, 200);
  const file = JSON.parse(readFileSync(join(f.directory, 'visit-1/operator.json'), 'utf8'));
  assert.equal(file.entries.length, 1);
  assert.equal(file.entries[0].seconds, 12.34);
  assert.equal((await f.api('/api/record', { visitId: '../outside', entry })).status, 400);
});

test('preparation commands share the authenticated channel and cancellation takes priority', async (t) => {
  const f = await fixture(t);
  const old = await fetch(f.url + '/device/hello', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ schema: 2, deviceId: f.id, codeHash: 'a'.repeat(64) }),
  });
  assert.equal(old.status, 409);
  const token = await f.pair();
  await f.api('/api/heartbeat', {});
  const exchange = async () => {
    const r = await fetch(f.url + '/device/exchange', {
      method: 'POST',
      headers: { 'X-Device-Token': token, 'Content-Type': 'application/json' },
      body: JSON.stringify({
        state: {
          schema: 3,
          visitId: '',
          revision: 4,
          running: false,
          preparation: { stage: 'Manual', active: true },
        },
      }),
    });
    return r.json();
  };
  await exchange();
  assert.equal(
    (
      await f.api('/api/command', {
        action: 'prep.select',
        visitId: '',
        revision: 4,
        value: 'tracker-key',
        number: 2,
      })
    ).status,
    202,
  );
  assert.equal(
    (await f.api('/api/command', { action: 'prep.cancel', visitId: '', revision: 4 })).status,
    202,
  );
  const reply = await exchange();
  assert.equal(reply.command.action, 'prep.cancel');
  assert.equal(reply.schema, 3);
});

test('wifi listen addresses cover lab wifi and hotspot but stay private', () => {
  const entry = (mode: string, addresses: string[], type = 'wifi', state = 'connected') => ({
    type,
    state,
    mode,
    addresses: addresses.map((address) => ({ family: 'IPv4', internal: false, address })),
  });
  assert.deepEqual(
    wifiListenAddresses([
      entry('infrastructure', ['192.168.11.5']),
      entry('ap', ['10.42.0.1']),
      entry('infrastructure', ['203.0.113.9']),
      entry('infrastructure', ['172.20.1.2'], 'ethernet'),
      entry('infrastructure', ['192.168.11.6'], 'wifi', 'disconnected'),
      entry('adhoc', ['192.168.11.7']),
    ]),
    ['192.168.11.5', '10.42.0.1'],
  );
});

test('discovery replies only to well-formed queries and echoes the nonce', () => {
  assert.equal(
    discoveryReply('wheelchair-sonification/discover/1 0123456789abcdef'),
    'wheelchair-sonification/console/1 0123456789abcdef 8765',
  );
  assert.equal(discoveryReply('wheelchair-sonification/discover/1 xyz'), null);
  assert.equal(discoveryReply('wheelchair-sonification/discover/2 0123456789abcdef'), null);
  assert.equal(discoveryReply('start'), null);
});

test('discovery responder answers a broadcast-style query by unicast', async (t) => {
  const responder = createDiscoveryResponder({ port: 0 });
  const address: any = await responder.listen();
  t.after(() => responder.close());
  const client = createSocket('udp4');
  t.after(() => client.close());
  const reply = new Promise<string>((accept, reject) => {
    client.once('message', (data) => accept(data.toString('utf8')));
    client.once('error', reject);
    setTimeout(() => reject(new Error('discovery timeout')), 3000);
  });
  client.send(
    'wheelchair-sonification/discover/1 0123456789abcdef',
    address.port,
    '127.0.0.1',
  );
  assert.equal(await reply, 'wheelchair-sonification/console/1 0123456789abcdef 8765');
});

test('ufw configuration parsing only reports an explicit enabled state', () => {
  assert.equal(ufwEnabled('ENABLED=yes\n'), true);
  assert.equal(ufwEnabled('# comment\nENABLED = yes\n'), true);
  assert.equal(ufwEnabled('ENABLED=no\n'), false);
  assert.equal(ufwEnabled('#ENABLED=yes\n'), false);
  assert.equal(ufwEnabled(''), false);
  assert.equal(ufwEnabled(null), false);
  assert.equal(ufwEnabled(undefined), false);
});

test('firewall warning names the exact allow commands for the listen subnet', () => {
  assert.equal(subnet24('192.168.11.53'), '192.168.11.0/24');
  assert.equal(subnet24('10.42.0.1'), '10.42.0.0/24');
  assert.equal(subnet24('203.0.113.9'), null);
  assert.deepEqual(ufwAllowCommands(['192.168.11.53', '192.168.11.60']), [
    'sudo ufw allow from 192.168.11.0/24 to any port 8765 proto tcp',
    'sudo ufw allow from 192.168.11.0/24 to any port 8766 proto udp',
  ]);
  const lines = firewallWarningLines(['10.42.0.1'], 'ENABLED=yes\n');
  assert.match(lines[0], /許可されていない場合は/);
  assert.ok(lines.some((line) => line.includes('10.42.0.0/24 to any port 8765 proto tcp')));
  assert.ok(lines.some((line) => line.includes('10.42.0.0/24 to any port 8766 proto udp')));
  assert.ok(lines.some((line) => line.includes('アプリを開き直してください')));
  assert.deepEqual(firewallWarningLines(['10.42.0.1'], 'ENABLED=no\n'), []);
  assert.deepEqual(firewallWarningLines(['10.42.0.1'], null), []);
  assert.equal(firewallWarningLines([], 'ENABLED=yes\n').length, 1);
});

test('connection log throttles repeats per source and keeps the clock time', () => {
  const lines: string[] = [];
  let now = new Date(2026, 11, 21, 13, 30, 5).getTime();
  const logger = createConnectionLogger({ now: () => now, log: (line) => lines.push(line) });
  logger.throttled('hello:192.168.11.6', 'helloを受信しました（送信元 192.168.11.6）。');
  now += 500;
  logger.throttled('hello:192.168.11.6', 'helloを受信しました（送信元 192.168.11.6）。');
  logger.throttled('hello:192.168.11.7', 'helloを受信しました（送信元 192.168.11.7）。');
  now += 30000;
  logger.throttled('hello:192.168.11.6', 'helloを受信しました（送信元 192.168.11.6）。');
  logger.event('接続を承認しました（送信元 192.168.11.6）。');
  logger.event('接続を承認しました（送信元 192.168.11.6）。');
  assert.equal(lines.length, 5);
  assert.equal(lines[0], '[13:30:05] helloを受信しました（送信元 192.168.11.6）。');
  assert.match(lines[2], /^\[13:30:35\] hello/);
});

test('hello, candidate registration and approval reach the connection log', async (t) => {
  const lines: string[] = [];
  let now = 100000;
  const logger = createConnectionLogger({ now: () => now, log: (line) => lines.push(line) });
  const f = await fixture(t, logger);
  await f.hello();
  await f.hello();
  assert.equal(lines.filter((line) => line.includes('helloを受信しました')).length, 1);
  assert.equal(lines.filter((line) => line.includes('接続候補を登録しました')).length, 1);
  assert.ok(lines.every((line) => !line.includes(f.code) && !line.includes(f.id)));
  assert.equal((await f.api('/api/pair', { deviceId: f.id, code: f.code })).status, 200);
  assert.equal(lines.filter((line) => line.includes('接続を承認しました')).length, 1);
  now += 30001;
  await f.hello();
  assert.equal(lines.filter((line) => line.includes('helloを受信しました')).length, 2);
});

test('a Wi-Fi address appearing after startup starts listening without a restart', async (t) => {
  const f = await fixture(t);
  const port = new URL(f.url).port;
  // 127.0.0.2 stands in for a Wi-Fi address that only appears later; the
  // watcher source is swapped so the test controls when it shows up.
  let addresses: string[] = [];
  const changes: { added: string[]; removed: string[] }[] = [];
  const app = f.app;
  const watcher = createWifiWatcher({
    getAddresses: () => addresses,
    onChange: async (current) => {
      changes.push(await app.syncAddresses(current));
    },
  });
  assert.equal(await watcher.tick(), true);
  assert.equal(await watcher.tick(), false);
  await assert.rejects(fetch('http://127.0.0.2:' + port + '/device/hello', {
      method: 'POST',
      signal: AbortSignal.timeout(3000),
    }));
  addresses = ['127.0.0.2', '203.0.113.9'];
  assert.equal(await watcher.tick(), true);
  assert.deepEqual(changes.at(-1), { added: ['127.0.0.2'], removed: [] });
  assert.ok(app.listeningAddresses().includes('127.0.0.2'));
  assert.ok(!app.listeningAddresses().includes('203.0.113.9'));
  const hello = await fetch('http://127.0.0.2:' + port + '/device/hello', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({
      schema: 3,
      deviceId: f.id,
      codeHash: createHash('sha256')
        .update(f.id + ':' + f.code)
        .digest('hex'),
    }),
  });
  assert.equal(hello.status, 200);
  addresses = [];
  assert.equal(await watcher.tick(), true);
  assert.deepEqual(changes.at(-1), { added: [], removed: ['127.0.0.2'] });
  await assert.rejects(fetch('http://127.0.0.2:' + port + '/device/hello', {
      method: 'POST',
      signal: AbortSignal.timeout(3000),
    }));
  // The operator page on 127.0.0.1 is never removed by Wi-Fi changes.
  assert.equal((await fetch(f.url)).status, 200);
});
