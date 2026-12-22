import { createServer } from 'node:http';
import { createHash, randomBytes, randomUUID, timingSafeEqual } from 'node:crypto';
import {
  createReadStream,
  createWriteStream,
  existsSync,
  mkdirSync,
  readFileSync,
  renameSync,
  rmSync,
  statSync,
  writeFileSync,
} from 'node:fs';
import { pipeline } from 'node:stream/promises';
import { dirname, join, resolve, basename } from 'node:path';
import { fileURLToPath } from 'node:url';
import { spawn, spawnSync } from 'node:child_process';
import { networkInterfaces, homedir } from 'node:os';
import { createSocket } from 'node:dgram';

export const consolePort = 8765;
export const discoveryPort = 8766;
export const discoveryQueryMagic = 'wheelchair-sonification/discover/1';
export const discoveryReplyMagic = 'wheelchair-sonification/console/1';
const here = dirname(fileURLToPath(import.meta.url));
const root = resolve(here, '..');
const publicDirectory = join(here, 'console');
const equal = (a: string, b: string) =>
  a.length === b.length && timingSafeEqual(Buffer.from(a), Buffer.from(b));
const hash = (text: string) => createHash('sha256').update(text).digest('hex');
const local = (address?: string) =>
  address === '127.0.0.1' || address === '::1' || address === '::ffff:127.0.0.1';
export function isPrivateV4(address: string) {
  const parts = address.split('.');
  if (parts.length !== 4 || parts.some((part) => !/^\d{1,3}$/.test(part))) return false;
  const [a, b] = parts.map(Number);
  if (parts.some((part) => Number(part) > 255)) return false;
  return a === 10 || (a === 172 && b >= 16 && b <= 31) || (a === 192 && b === 168);
}

type WifiEntry = {
  type: string;
  state: string;
  mode: string;
  addresses: { family: string; internal: boolean; address: string }[];
};

// Device traffic is accepted on Wi-Fi interfaces only: the lab access point
// (infrastructure mode) or the PC hotspot (ap mode). Private IPv4 only, so a
// public address is never exposed even if the interface has one.
export function wifiListenAddresses(entries: WifiEntry[]) {
  const addresses: string[] = [];
  for (const entry of entries) {
    if (entry.type !== 'wifi' || entry.state !== 'connected') continue;
    if (entry.mode !== 'ap' && entry.mode !== 'infrastructure') continue;
    for (const item of entry.addresses)
      if (item.family === 'IPv4' && !item.internal && isPrivateV4(item.address))
        addresses.push(item.address);
  }
  return [...new Set(addresses)];
}

export function wifiAddresses() {
  const query = spawnSync('nmcli', ['-t', '-f', 'DEVICE,TYPE,STATE', 'device', 'status'], {
    encoding: 'utf8',
    shell: false,
  });
  if (query.status !== 0) return [];
  const entries: WifiEntry[] = [];
  for (const line of query.stdout.split('\n')) {
    const [device, type, state] = line.split(':');
    if (type !== 'wifi' || state !== 'connected') continue;
    const connection = spawnSync('nmcli', ['-g', 'GENERAL.CONNECTION', 'device', 'show', device], {
      encoding: 'utf8',
      shell: false,
    });
    if (connection.status !== 0 || !connection.stdout.trim()) continue;
    const detail = spawnSync(
      'nmcli',
      ['-g', '802-11-wireless.mode', 'connection', 'show', connection.stdout.trim()],
      { encoding: 'utf8', shell: false },
    );
    if (detail.status !== 0) continue;
    entries.push({
      type,
      state,
      mode: detail.stdout.trim(),
      addresses: networkInterfaces()[device] || [],
    });
  }
  return wifiListenAddresses(entries);
}

// Connection log lines carry a local clock time so the operator can tell,
// in one look at the console output, whether the headset's packets arrive
// at all. Repeated events from the same source are throttled: hello comes
// every 0.5 seconds, so only the first line and one line per interval show.
export function createConnectionLogger(
  options: { now?: () => number; log?: (line: string) => void; intervalMs?: number } = {},
) {
  const now = options.now || Date.now;
  const log = options.log || ((line: string) => console.log(line));
  const intervalMs = options.intervalMs ?? 30000;
  const lastLogged = new Map<string, number>();
  const stamp = () => {
    const date = new Date(now());
    const pad = (value: number) => String(value).padStart(2, '0');
    return pad(date.getHours()) + ':' + pad(date.getMinutes()) + ':' + pad(date.getSeconds());
  };
  return {
    // Always shown: candidate registration, approval.
    event(message: string) {
      log('[' + stamp() + '] ' + message);
    },
    // Shown once per interval for each key: discovery queries, hello.
    throttled(key: string, message: string) {
      const previous = lastLogged.get(key);
      if (previous !== undefined && now() - previous < intervalMs) return;
      lastLogged.set(key, now());
      log('[' + stamp() + '] ' + message);
    },
  };
}
export type ConnectionLogger = ReturnType<typeof createConnectionLogger>;

// A host firewall with a default-deny incoming policy still answers ping,
// so a reachable PC can silently drop the headset's discovery queries and
// hello. The ufw configuration file is readable without root; the rule
// list is not, so the warning stays conditional and prints the exact
// commands for the subnet the console currently listens on.
export function ufwEnabled(configText: string | null | undefined) {
  if (!configText) return false;
  for (const line of configText.split('\n')) {
    const match = /^\s*ENABLED\s*=\s*"?([^"\s#]+)"?\s*(?:#.*)?$/.exec(line);
    if (match) return match[1].toLowerCase() === 'yes';
  }
  return false;
}

export function subnet24(address: string) {
  if (!isPrivateV4(address)) return null;
  const parts = address.split('.');
  return parts[0] + '.' + parts[1] + '.' + parts[2] + '.0/24';
}

export function ufwAllowCommands(addresses: string[]) {
  const subnets = [...new Set(addresses.map(subnet24).filter((subnet) => subnet !== null))];
  return subnets.flatMap((subnet) => [
    'sudo ufw allow from ' + subnet + ' to any port ' + consolePort + ' proto tcp',
    'sudo ufw allow from ' + subnet + ' to any port ' + discoveryPort + ' proto udp',
  ]);
}

// Warning lines for startup, or an empty list when ufw is disabled or its
// configuration cannot be read (including platforms without the file).
export function firewallWarningLines(addresses: string[], configText: string | null | undefined) {
  if (!ufwEnabled(configText)) return [];
  const commands = ufwAllowCommands(addresses);
  if (!commands.length)
    return [
      '注意: ufw（ファイアウォール）が有効です。Wi-Fiに接続してコンソールを起動し直すと、ゴーグルからの接続を許可するコマンドを表示します。',
    ];
  return [
    '注意: ufw（ファイアウォール）が有効です。ゴーグルからの接続が許可されていない場合は、次を実行してください（許可済みの場合は不要です）。',
    ...commands.map((command) => '  ' + command),
    '許可した後は、ゴーグルのアプリを開き直してください。現在の許可は sudo ufw status で確認できます。',
  ];
}

function readUfwConfig() {
  try {
    return readFileSync('/etc/ufw/ufw.conf', 'utf8');
  } catch {
    return null;
  }
}

const remoteName = (address?: string) =>
  (address || '').replace(/^::ffff:/, '') || '不明な送信元';

// Discovery only tells the headset where the console is. No command is ever
// accepted over UDP, and pairing approval still gates the HTTP channel.
export function discoveryReply(message: string, port = consolePort) {
  const match = new RegExp('^' + discoveryQueryMagic + ' ([a-f0-9]{16})$').exec(message.trim());
  if (!match) return null;
  return discoveryReplyMagic + ' ' + match[1] + ' ' + port;
}

export function createDiscoveryResponder(
  options: {
    port?: number;
    consolePort?: number;
    now?: () => number;
    logger?: ConnectionLogger;
  } = {},
) {
  const port = options.port ?? discoveryPort;
  const now = options.now || Date.now;
  const socket = createSocket('udp4');
  const lastReply = new Map<string, number>();
  socket.on('message', (data, remote) => {
    const reply = discoveryReply(data.toString('utf8'), options.consolePort ?? consolePort);
    if (!reply) return;
    options.logger?.throttled(
      'discovery:' + remote.address,
      '検出問い合わせを受信しました（送信元 ' + remoteName(remote.address) + '）。',
    );
    const previous = lastReply.get(remote.address) || 0;
    if (now() - previous < 250) return;
    lastReply.set(remote.address, now());
    socket.send(reply, remote.port, remote.address);
  });
  return {
    listen: async () => {
      await new Promise<void>((accept, reject) => {
        socket.once('error', reject);
        socket.bind(port, '0.0.0.0', accept);
      });
      return socket.address();
    },
    close: async () => {
      await new Promise<void>((accept) => socket.close(() => accept()));
    },
  };
}

type Candidate = {
  deviceId: string;
  codeHash: string;
  name: string;
  seen: number;
  token?: string;
  address?: string;
};
type Command = {
  id: string;
  visitId: string;
  revision: number;
  action: string;
  value: string;
  number: number;
  flag: boolean;
  created: number;
};
export function createConsoleServer(
  options: {
    dataDirectory?: string;
    now?: () => number;
    port?: number;
    logger?: ConnectionLogger;
  } = {},
) {
  const now = options.now || Date.now;
  const logger = options.logger;
  const port = options.port ?? consolePort;
  const directory = options.dataDirectory || join(homedir(), 'Documents', 'wheelchair-sonification-data');
  const candidates = new Map<string, Candidate>();
  const csrf = randomBytes(32).toString('hex');
  const browserToken = randomBytes(32).toString('hex');
  let approved: Candidate | undefined,
    browserSeen = 0,
    stateSeen = 0,
    latestState: any = null;
  let pending: Command[] = [],
    result: any = null;
  const archives: { id: string; name: string; sha256: string; size: number }[] = [];
  const archiveIndex = join(directory, 'archives.json');
  if (existsSync(archiveIndex)) {
    try {
      const saved = JSON.parse(readFileSync(archiveIndex, 'utf8'));
      if (Array.isArray(saved))
        for (const item of saved) {
          if (
            item &&
            typeof item === 'object' &&
            /^[a-f0-9-]{36}$/.test(item.id || '') &&
            /^[a-f0-9-]{36}-Wheelchair[A-Za-z0-9_-]+\.zip$/.test(item.name || '') &&
            /^[a-f0-9]{64}$/.test(item.sha256 || '') &&
            existsSync(join(directory, item.name)) &&
            statSync(join(directory, item.name)).size === item.size
          )
            archives.push(item);
        }
    } catch {
      console.warn('既存の回収一覧を読めません。元のZIPは保持しています。');
    }
  }
  const listeners = new Map<string, ReturnType<typeof createServer>>();
  const managedAddresses = new Set<string>();
  let boundPort = port;
  const send = (response: any, status: number, body: any) => {
    response.writeHead(status, {
      'Content-Type': 'application/json; charset=utf-8',
      'Cache-Control': 'no-store',
      'X-Content-Type-Options': 'nosniff',
    });
    response.end(JSON.stringify(body));
  };
  async function json(request: any) {
    let size = 0;
    const chunks = [];
    for await (const chunk of request) {
      size += chunk.length;
      if (size > 128 * 1024) throw new Error('要求が大きすぎます。');
      chunks.push(chunk);
    }
    return JSON.parse(Buffer.concat(chunks).toString('utf8') || '{}');
  }
  function deviceAuthorized(request: any) {
    return (
      !!approved && equal(request.headers['x-device-token'] || '', approved.token || 'unpaired')
    );
  }
  const activeOperator = () => now() - browserSeen < 3000 && browserSeen !== 0;
  function clearExpired() {
    if (!activeOperator()) pending = [];
    pending = pending.filter((c) => now() - c.created < 3000);
  }
  function persistOperator(visitId: string, entry: any) {
    if (
      !/^[A-Za-z0-9_-]{1,64}$/.test(visitId) ||
      !/^[A-Za-z0-9_-]{1,80}$/.test(entry?.id || '') ||
      JSON.stringify(entry).length > 100000
    )
      throw new Error('記録形式が不正です。');
    const folder = join(directory, visitId);
    mkdirSync(folder, { recursive: true, mode: 0o700 });
    const file = join(folder, 'operator.json');
    const saved = existsSync(file)
      ? JSON.parse(readFileSync(file, 'utf8'))
      : { format: 2, visitId, entries: [] };
    if (saved.format !== 2) throw new Error('旧形式の記録を上書きしません。');
    if (!saved.entries.some((item: any) => item.id === entry.id))
      saved.entries.push({ ...entry, pcSavedUtc: new Date(now()).toISOString() });
    writeFileSync(file + '.partial', JSON.stringify(saved, null, 2) + '\n', { mode: 0o600 });
    renameSync(file + '.partial', file);
    return { saved: true, file };
  }
  const handler = async (request: any, response: any) => {
    try {
      const url = new URL(request.url, 'http://127.0.0.1:' + port);
      const isLocal = local(request.socket.remoteAddress);
      if (url.pathname.startsWith('/device/')) {
        if (url.pathname === '/device/hello' && request.method === 'POST') {
          const data = await json(request);
          const sender = remoteName(request.socket.remoteAddress);
          if (data.schema !== 3) {
            logger?.throttled(
              'hello:' + sender,
              'helloを受信しましたが通信形式が異なります（送信元 ' + sender + '）。',
            );
            return send(response, 409, {
              error:
                '通信形式が異なります。同じ配布物のAPKとコンソールを組み合わせてください。',
            });
          }
          if (!/^[a-f0-9]{32}$/.test(data.deviceId) || !/^[a-f0-9]{64}$/.test(data.codeHash)) {
            logger?.throttled(
              'hello:' + sender,
              'helloを受信しましたが接続識別が不正です（送信元 ' + sender + '）。',
            );
            return send(response, 400, { error: '接続識別が不正です。' });
          }
          logger?.throttled('hello:' + sender, 'helloを受信しました（送信元 ' + sender + '）。');
          let candidate = candidates.get(data.deviceId);
          if (!candidate || candidate.codeHash !== data.codeHash) {
            candidate = {
              deviceId: data.deviceId,
              codeHash: data.codeHash,
              name: 'Focus Vision',
              seen: now(),
              address: sender,
            };
            candidates.set(data.deviceId, candidate);
            logger?.event(
              '接続候補を登録しました（送信元 ' +
                sender +
                '）。PC画面で6桁番号を確認して承認してください。',
            );
          }
          candidate.seen = now();
          candidate.address = sender;
          return send(response, 200, {
            schema: 3,
            pairToken: approved === candidate ? candidate.token : '',
            operatorConnected: activeOperator(),
            operatorLeaseSeconds: Math.max(0, (3000 - (now() - browserSeen)) / 1000),
          });
        }
        if (!deviceAuthorized(request))
          return send(response, 401, { error: '装着前にPCで接続承認してください。' });
        if (url.pathname === '/device/exchange' && request.method === 'POST') {
          const body = await json(request);
          if (body.state?.schema !== 3)
            return send(response, 409, { error: '旧アプリの通信形式を拒否しました。' });
          latestState = body.state;
          stateSeen = now();
          if (body.result?.id) {
            const command = pending.find((c) => c.id === body.result.id);
            // Preparation actions are logged by the HMD's DeviceChecks, never in a research visit.
            // Free running has no log at either end of this channel.
            if (
              command &&
              body.state?.visitId &&
              !command.action.startsWith('prep.') &&
              !(body.state.preparation?.mode === 'free' && command.action === 'abort')
            )
              persistOperator(body.state.visitId, {
                id: command.id,
                type: 'operator_command',
                trialId: body.state.trialId || '',
                checkId: body.state.preparation?.checkId || '',
                action: command.action,
                value: command.value,
                number: command.number,
                requestedPcUtc: new Date(command.created).toISOString(),
                result: body.result,
              });
            result = body.result;
            pending = pending.filter((c) => c.id !== body.result.id);
          }
          clearExpired();
          return send(response, 200, {
            schema: 3,
            operatorConnected: activeOperator(),
            operatorLeaseSeconds: Math.max(0, (3000 - (now() - browserSeen)) / 1000),
            command: pending[0] || null,
          });
        }
        if (url.pathname === '/device/export' && request.method === 'PUT') {
          if (!activeOperator() || latestState?.running)
            return send(response, 409, { error: '停止中に取り出してください。' });
          const expected = request.headers['x-content-sha256'];
          const name = String(request.headers['x-export-name'] || '');
          if (
            !/^[a-f0-9]{64}$/.test(expected || '') ||
            !/^Wheelchair[A-Za-z0-9_-]+\.zip$/.test(name)
          )
            return send(response, 400, { error: '取り出し情報が不正です。' });
          mkdirSync(directory, { recursive: true, mode: 0o700 });
          const id = randomUUID();
          const file = join(directory, id + '-' + name),
            temporary = file + '.partial';
          const digest = createHash('sha256');
          let size = 0;
          request.on('data', (chunk: Buffer) => {
            size += chunk.length;
            digest.update(chunk);
          });
          try {
            await pipeline(request, createWriteStream(temporary, { flags: 'wx', mode: 0o600 }));
            const actual = digest.digest('hex');
            if (actual !== expected || size === 0) throw new Error('チェックサムが一致しません。');
            renameSync(temporary, file);
            archives.push({ id, name: basename(file), sha256: actual, size });
            writeFileSync(file + '.sha256', actual + '  ' + basename(file) + '\n', { mode: 0o600 });
            const indexPartial = archiveIndex + '.' + id + '.partial';
            writeFileSync(indexPartial, JSON.stringify(archives, null, 2) + '\n', {
              mode: 0o600,
            });
            renameSync(indexPartial, archiveIndex);
            return send(response, 200, { saved: true, sha256: actual, size });
          } catch (error) {
            rmSync(temporary, { force: true });
            throw error;
          }
        }
        return send(response, 404, { error: '未対応の機器要求です。' });
      }
      if (!isLocal) return send(response, 403, { error: '操作画面はこのPCのブラウザー専用です。' });
      if (
        request.method !== 'GET' &&
        request.headers.origin &&
        request.headers.origin !== 'http://127.0.0.1:' + port
      )
        return send(response, 403, { error: '異なるサイトからの操作を拒否しました。' });
      if (url.pathname === '/' && request.method === 'GET') {
        const page = readFileSync(join(publicDirectory, 'index.html'), 'utf8').replace(
          '__CSRF__',
          csrf,
        );
        response.writeHead(200, {
          'Content-Type': 'text/html; charset=utf-8',
          'Cache-Control': 'no-store',
          'Set-Cookie': 'operator=' + browserToken + '; HttpOnly; SameSite=Strict; Path=/',
          'Content-Security-Policy':
            "default-src 'self'; script-src 'self'; style-src 'self'; connect-src 'self'; img-src 'self' data:; frame-ancestors 'none'; base-uri 'none'",
        });
        response.end(page);
        return;
      }
      if (['/console.js', '/console.css', '/timing.mjs'].includes(url.pathname)) {
        response.writeHead(200, {
          'Content-Type': !url.pathname.endsWith('.css')
            ? 'text/javascript; charset=utf-8'
            : 'text/css; charset=utf-8',
        });
        response.end(readFileSync(join(publicDirectory, url.pathname.slice(1))));
        return;
      }
      if (
        !String(request.headers.cookie || '')
          .split(';')
          .some((s: string) => s.trim() === 'operator=' + browserToken)
      )
        return send(response, 401, { error: '操作ページを開き直してください。' });
      if (request.method === 'POST' && !equal(request.headers['x-csrf-token'] || '', csrf))
        return send(response, 403, { error: '操作認証に失敗しました。' });
      if (url.pathname === '/api/heartbeat' && request.method === 'POST') {
        browserSeen = now();
        return send(response, 200, { ok: true });
      }
      if (url.pathname === '/api/state' && request.method === 'GET') {
        clearExpired();
        return send(response, 200, {
          connected: !!approved && now() - stateSeen < 3000,
          staleMs: stateSeen ? now() - stateSeen : null,
          operatorConnected: activeOperator(),
          state: latestState,
          result,
          candidates: [...candidates.values()]
            .filter((c) => now() - c.seen < 10000)
            .map((c) => ({ deviceId: c.deviceId, name: c.name })),
          paired: !!approved,
          pending: pending.length,
          archives,
          dataDirectory: directory,
        });
      }
      if (url.pathname === '/api/pair' && request.method === 'POST') {
        const data = await json(request),
          candidate = candidates.get(data.deviceId);
        if (approved && approved.deviceId !== data.deviceId)
          return send(response, 409, {
            error: '別の機器が承認済みです。変更はコンソールを再起動してください。',
          });
        if (
          !candidate ||
          now() - candidate.seen > 10000 ||
          !/^\d{6}$/.test(data.code || '') ||
          !equal(hash(data.deviceId + ':' + data.code), candidate.codeHash)
        )
          return send(response, 400, {
            error: 'ゴーグルに表示された6桁の番号を確認してください。',
          });
        approved = candidate;
        approved.token ||= randomBytes(32).toString('hex');
        logger?.event(
          '接続を承認しました（送信元 ' + remoteName(candidate.address) + '）。',
        );
        return send(response, 200, { approved: true });
      }
      if (url.pathname === '/api/record' && request.method === 'POST') {
        const body = await json(request);
        return send(response, 200, persistOperator(body.visitId, body.entry));
      }
      if (url.pathname === '/api/command' && request.method === 'POST') {
        if (!approved || !activeOperator() || now() - stateSeen >= 3000)
          return send(response, 409, { error: '最新の接続状態を確認できません。' });
        const body = await json(request);
        const allowed = [
          'createVisit',
          'setInput',
          'setGroup',
          'setSelection',
          'start',
          'finishTrial',
          'trainingEnd',
          'trainingResume',
          'abort',
          'assignRole',
          'calibrate',
          'resetCalibration',
          'setVolume',
          'alignDisplay',
          'eyeCalibration',
          'export',
          'exportUsb',
          'quick',
          'prep.start',
          'prep.register',
          'prep.motion',
          'prep.feedback',
          'prep.free',
          'prep.freeVisual',
          'prep.freeAuditory',
          'prep.check.motion',
          'prep.check.still',
          'prep.check.forward',
          'prep.check.backward',
          'prep.check.left',
          'prep.check.right',
          'prep.check.visual',
          'prep.check.audio',
          'prep.next',
          'prep.manual',
          'prep.select',
          'prep.course',
          'prep.courseLine',
          'prep.yes',
          'prep.no',
          'prep.retry',
          'prep.cancel',
          'prep.confirmStopped',
          'prep.wait',
          'prep.home',
          'prep.recheck',
          'prep.settings',
        ];
        if (
          !allowed.includes(body.action) ||
          typeof body.visitId !== 'string' ||
          !Number.isInteger(body.revision)
        )
          return send(response, 400, { error: '操作形式が不正です。' });
        const command: Command = {
          id: randomUUID(),
          visitId: body.visitId,
          revision: body.revision,
          action: body.action,
          value: String(body.value || '').slice(0, 4000),
          number: Number.isFinite(body.number) ? body.number : 0,
          flag: body.flag === true,
          created: now(),
        };
        if (command.action === 'abort' || command.action === 'prep.cancel') pending = [command];
        else if (pending.length)
          return send(response, 409, { error: '前の操作の応答を待っています。' });
        else pending.push(command);
        return send(response, 202, { id: command.id });
      }
      if (url.pathname.startsWith('/api/archive/') && request.method === 'GET') {
        const archive = archives.find((a) => a.id === url.pathname.slice('/api/archive/'.length));
        if (!archive) return send(response, 404, { error: '回収した記録がありません。' });
        const file = join(directory, archive.name);
        response.writeHead(200, {
          'Content-Type': 'application/zip',
          'Content-Length': statSync(file).size,
          'Content-Disposition': 'attachment; filename="' + archive.name + '"',
          'Cache-Control': 'no-store',
        });
        const stream = createReadStream(file);
        stream.on('error', () => response.destroy());
        stream.pipe(response);
        return;
      }
      return send(response, 404, { error: 'ページがありません。' });
    } catch (error) {
      if (!response.headersSent)
        send(response, 400, {
          error: error instanceof Error ? error.message : '処理に失敗しました。',
        });
      else response.destroy();
    }
  };
  const listenOn = async (address = '127.0.0.1') => {
    const existing = listeners.get(address);
    if (existing) return existing.address();
    const server = createServer(handler);
    server.requestTimeout = 120000;
    server.headersTimeout = 15000;
    await new Promise<void>((accept, reject) => {
      server.once('error', reject);
      server.listen(boundPort, address, accept);
    });
    const bound: any = server.address();
    if (bound?.port) boundPort = bound.port;
    listeners.set(address, server);
    return bound;
  };
  const stopListening = async (address: string) => {
    const server = listeners.get(address);
    if (!server) return;
    listeners.delete(address);
    await new Promise<void>((accept) => {
      server.closeAllConnections();
      server.close(() => accept());
    });
  };
  return {
    listen: listenOn,
    // Reconcile the Wi-Fi listeners with the addresses that exist now, so
    // joining Wi-Fi or enabling the hotspot after startup needs no restart
    // and no particular order. Only private IPv4 (plus loopback, which
    // never leaves this PC) is ever bound: device traffic stays off public
    // and tunnel interfaces, and an address that disappears is unbound so
    // it cannot keep accepting traffic if it later moves elsewhere.
    syncAddresses: async (addresses: string[]) => {
      const desired = new Set(
        addresses.filter((address) => isPrivateV4(address) || address.startsWith('127.')),
      );
      const added: string[] = [];
      const removed: string[] = [];
      for (const address of desired) {
        if (managedAddresses.has(address) || listeners.has(address)) continue;
        await listenOn(address);
        managedAddresses.add(address);
        added.push(address);
      }
      for (const address of [...managedAddresses]) {
        if (desired.has(address)) continue;
        managedAddresses.delete(address);
        await stopListening(address);
        removed.push(address);
      }
      return { added, removed };
    },
    listeningAddresses: () => [...listeners.keys()],
    close: async () => {
      await Promise.all([...listeners.keys()].map((address) => stopListening(address)));
      managedAddresses.clear();
    },
    directory,
  };
}

// Polls the Wi-Fi addresses and reports each change once. The address
// source is injectable so tests can simulate Wi-Fi appearing after startup.
export function createWifiWatcher(
  options: {
    getAddresses?: () => string[];
    onChange: (addresses: string[]) => Promise<void> | void;
    intervalMs?: number;
  },
) {
  const getAddresses = options.getAddresses || wifiAddresses;
  let lastKey: string | null = null;
  let timer: ReturnType<typeof setInterval> | undefined;
  const tick = async () => {
    const addresses = getAddresses();
    const key = [...addresses].sort().join(',');
    if (key === lastKey) return false;
    lastKey = key;
    await options.onChange(addresses);
    return true;
  };
  return {
    tick,
    start: () => {
      timer = setInterval(() => {
        tick().catch((error) => console.error(error.message));
      }, options.intervalMs ?? 3000);
      timer.unref?.();
    },
    stop: () => {
      if (timer) clearInterval(timer);
      timer = undefined;
    },
  };
}

export async function startConsole() {
  const logger = createConnectionLogger();
  const app = createConsoleServer({ logger });
  await app.listen();
  const discovery = createDiscoveryResponder({ logger });
  await discovery.listen();
  console.log('実施者用画面: http://127.0.0.1:' + consolePort + '/');
  // Wi-Fi may join or the hotspot may start after the console: keep
  // watching and bind each new address as it appears, so the order of
  // Wi-Fi, console and headset app does not matter.
  let announced = false;
  const watcher = createWifiWatcher({
    onChange: async (addresses) => {
      const { added, removed } = await app.syncAddresses(addresses);
      if (!announced) {
        announced = true;
        console.log(
          addresses.length
            ? '同じWi-Fi内の機器通信を受け付けます（' + addresses.join(', ') + '）。'
            : 'Wi-Fiに接続されていません。研究室Wi-Fi（またはホットスポット）に接続すると、自動で機器通信を受け付けます。設定は変更していません。',
        );
      } else {
        for (const address of added)
          logger.event('Wi-Fiアドレス ' + address + ' で機器通信の待ち受けを開始しました。');
        for (const address of removed)
          logger.event('Wi-Fiアドレス ' + address + ' の待ち受けを終了しました。');
        if (!addresses.length)
          logger.event('Wi-Fiアドレスがありません。接続すると自動で待ち受けを開始します。');
      }
      for (const line of firewallWarningLines(added, readUfwConfig())) console.log(line);
    },
  });
  await watcher.tick();
  watcher.start();
  if (process.env.WHEELCHAIR_NO_BROWSER !== '1')
    spawn(
      process.platform === 'win32' ? 'cmd.exe' : 'xdg-open',
      process.platform === 'win32'
        ? ['/c', 'start', '', 'http://127.0.0.1:' + consolePort]
        : ['http://127.0.0.1:' + consolePort],
      { stdio: 'ignore', detached: true },
    ).unref();
  const stop = async () => {
    watcher.stop();
    await discovery.close();
    await app.close();
    process.exitCode = 0;
  };
  process.once('SIGINT', stop);
  process.once('SIGTERM', stop);
  return app;
}
if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  Promise.resolve()
    .then(() => {
      if (process.argv.length !== 2) throw new Error('Usage: just start');
      return startConsole();
    })
    .catch((error) => {
      console.error(error.message);
      process.exitCode = 1;
    });
}
