import { spawn, spawnSync } from 'node:child_process';
import {
  chmodSync,
  existsSync,
  mkdirSync,
  mkdtempSync,
  readFileSync,
  readdirSync,
  writeFileSync,
  rmSync,
  renameSync,
} from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { createConsoleServer } from './experiment-console.mts';
import {
  previewSnapshot,
  startPreviewDevice,
  previewCode,
  preparationFixture,
} from './console-preview-fixture.mts';

const root = resolve(dirname(fileURLToPath(import.meta.url)), '..');

// mkdtempの一時フォルダは所有者だけが読める権限になるため、
// 成果物を共同作業で開ける権限へそろえる。
function makeShareable(directory: string) {
  chmodSync(directory, 0o775);
  for (const entry of readdirSync(directory, { withFileTypes: true })) {
    const path = join(directory, entry.name);
    if (entry.isDirectory()) makeShareable(path);
    else if (entry.isFile()) chmodSync(path, 0o664);
  }
}
export async function captureConsole(output = join(root, '.local/console-preview')) {
  const finalOutput = output;
  mkdirSync(dirname(finalOutput), { recursive: true });
  output = mkdtempSync(join(dirname(finalOutput), '.console-preview-'));
  const fixtureRecords = join(output, 'fixture-recovered-records');
  rmSync(fixtureRecords, { recursive: true, force: true }); // Do not let records from a previous capture satisfy today's checks.
  const app = createConsoleServer({ port: 18765, dataDirectory: fixtureRecords });
  await app.listen();
  const endpoint = 'http://127.0.0.1:18765';
  const device = await startPreviewDevice(endpoint);
  const profile = mkdtempSync(join(tmpdir(), 'wheelchair-browser-'));
  const chrome = spawn(
    process.env.CHROME_BIN || 'google-chrome',
    [
      '--headless=new',
      '--no-first-run',
      '--disable-dev-shm-usage',
      '--remote-debugging-port=0',
      '--user-data-dir=' + profile,
      'about:blank',
    ],
    { stdio: 'ignore', shell: false },
  );
  let ws: WebSocket | undefined;
  const pending = new Map<number, { accept: (v: any) => void; reject: (e: any) => void }>();
  let nextId = 0;
  const sleep = (ms: number) => new Promise((accept) => setTimeout(accept, ms));
  const call = (method: string, params: any = {}) =>
    new Promise<any>((accept, reject) => {
      const id = ++nextId;
      pending.set(id, { accept, reject });
      ws!.send(JSON.stringify({ id, method, params }));
    });
  const evaluate = async (expression: string) => {
    const r = await call('Runtime.evaluate', {
      expression,
      awaitPromise: true,
      returnByValue: true,
      userGesture: true,
    });
    if (r.exceptionDetails) throw new Error(JSON.stringify(r.exceptionDetails));
    return r.result?.value;
  };
  const shots: any[] = [];
  try {
    const portFile = join(profile, 'DevToolsActivePort');
    for (let i = 0; i < 100 && !existsSync(portFile); i++) await sleep(100);
    if (!existsSync(portFile)) throw new Error('Chromeの撮影用接続を開始できません。');
    const port = readFileSync(portFile, 'utf8').split('\n')[0];
    const pages = await (await fetch('http://127.0.0.1:' + port + '/json/list')).json();
    ws = new WebSocket(pages.find((p: any) => p.type === 'page').webSocketDebuggerUrl);
    await new Promise<void>((accept, reject) => {
      ws!.onopen = () => accept();
      ws!.onerror = reject;
    });
    ws.onmessage = (event) => {
      const body = JSON.parse(String(event.data));
      if (body.id && pending.has(body.id)) {
        const p = pending.get(body.id)!;
        pending.delete(body.id);
        if (body.error) p.reject(new Error(JSON.stringify(body.error)));
        else p.accept(body.result);
      }
    };
    await call('Page.enable');
    await call('Runtime.enable');
    await call('Emulation.setDeviceMetricsOverride', {
      width: 1440,
      height: 1100,
      deviceScaleFactor: 1,
      mobile: false,
    });
    // Keep a handle to the real Web Audio context only in this test browser, so interruption reaches the shipped listener.
    await call('Page.addScriptToEvaluateOnNewDocument', {
      source: `const PreviewAudioContext=window.AudioContext;window.AudioContext=class extends PreviewAudioContext{constructor(...args){super(...args);window.previewAudioContext=this;}};`,
    });
    await call('Page.navigate', { url: endpoint });
    await sleep(1500);
    await evaluate(
      `document.getElementById('pair-code').value='${previewCode}';document.getElementById('pair').click()`,
    );
    await sleep(1500);
    const capture = async (
      name: string,
      title: string,
      page = 'baseline-fe-1',
      snapshot: any = previewSnapshot(),
      width = 1440,
      height = 1100,
      focus = '',
    ) => {
      device.setSnapshot(snapshot);
      await sleep(1100);
      await call('Emulation.setDeviceMetricsOverride', {
        width,
        height,
        deviceScaleFactor: 1,
        mobile: false,
      });
      if (page)
        await evaluate(
          `document.querySelector('[data-step-key="${page}"] .step-head').click()`,
        );
      await sleep(150);
      await evaluate(
        `document.querySelector('.step.current').scrollIntoView({block:'start'})`,
      );
      await sleep(100);
      if (focus) {
        await evaluate(
          `document.querySelector(${JSON.stringify(focus)}).scrollIntoView({block:'center'})`,
        );
        await sleep(100);
      }
      const issues = await evaluate(
        `Array.from(document.querySelectorAll('button,h1,.instruction,#scales label')).filter(e=>e.getClientRects().length&&e.scrollWidth>e.clientWidth+2).map(e=>e.textContent)`,
      );
      if (issues.length)
        throw new Error(name + ': 文字が領域から溢れています: ' + issues.join(','));
      const image = await call('Page.captureScreenshot', {
        format: 'png',
        captureBeyondViewport: false,
      });
      writeFileSync(join(output, name + '.png'), Buffer.from(image.data, 'base64'));
      const crops: any = {};
      for (const [kind, selector] of [
        ['title', 'h1'],
        [
          'button',
          page === 'setup'
            ? '#guide-actions button'
            : page === 'records'
              ? '#export'
              : page === 'questionnaire'
                ? '#save-questionnaire'
                : '#record-start',
        ],
      ] as const) {
        const rect = await evaluate(
          `(()=>{const e=document.querySelector('${selector}');if(!e||!e.getClientRects().length)return null;const r=e.getBoundingClientRect();return {x:r.x,y:r.y,width:r.width,height:r.height,scale:1};})()`,
        );
        if (rect && rect.width > 0 && rect.y >= 0 && rect.y + rect.height <= height) {
          const crop = await call('Page.captureScreenshot', {
            format: 'png',
            clip: rect,
            captureBeyondViewport: false,
          });
          crops[kind] = name + '-' + kind + '.png';
          writeFileSync(join(output, crops[kind]), Buffer.from(crop.data, 'base64'));
        }
      }
      shots.push({ name, file: name + '.png', title, width, height, crops });
    };
    const ready = previewSnapshot({
      visitId: 'fixture-visit',
      participantId: 'P001',
      status: '停止中',
    });
    // Request trials through the shipped UI, so screenshots exercise the real clock ownership rules.
    const startTrial = async (snapshot: any) => {
      device.setSnapshot({ ...snapshot, running: false, trialId: '' });
      await sleep(1100);
      const stepKey =
        snapshot.phase === 'Training' ? 'training-fe-1' : 'baseline-fe-1';
      await evaluate(
        `document.querySelector('[data-step-key="${stepKey}"] .step-head').click()`,
      );
      // 手順に合わせた課題の自動登録と反映を待つ
      for (
        let i = 0;
        i < 20 && (await evaluate(`document.getElementById('record-start').disabled`));
        i++
      )
        await sleep(300);
      if (await evaluate(`document.getElementById('record-start').disabled`))
        throw new Error(
          '画像検証用の記録を開始できません: ' +
            (await evaluate(
              `JSON.stringify({reason:document.getElementById('start-disabled').textContent,selected:document.getElementById('selected').textContent,phase:document.getElementById('phase').value,task:document.getElementById('task').value,repetition:document.getElementById('repetition').value,group:document.getElementById('group').value,participant:document.getElementById('participant').value,message:document.getElementById('message').textContent,step:document.querySelector('.step.current')?.dataset.stepKey,identity:document.getElementById('identity').textContent,health:document.getElementById('health').textContent})`,
            )),
        );
      await evaluate(`document.getElementById('record-start').click()`);
      await sleep(1100);
      if (
        snapshot.phase !== 'Training' &&
        (await evaluate(`document.getElementById('cue').disabled`))
      )
        throw new Error('記録を開始したブラウザーが計時できません。');
      return device.getSnapshot();
    };
    await capture('01-initial', '接続後・新しい来訪', 'setup', previewSnapshot());
    await capture('02-ready', '手順リストと課題の自動登録', 'baseline-fe-1', ready);
    if (
      !(await evaluate(`
        document.querySelectorAll('.step').length === 23 &&
        document.querySelector('.step.current').dataset.stepKey === 'baseline-fe-1' &&
        document.querySelector('[data-step-key="setup"] .step-title').textContent === '準備・チェック' &&
        document.querySelector('[data-step-key="records"] .step-title').textContent === '保存・回収確認' &&
        document.getElementById('phase').value === 'Baseline' &&
        document.getElementById('task').value === 'FigureEight' &&
        document.getElementById('repetition').value === '1'
      `))
    )
      throw new Error('手順リスト全体と現在の手順、自動登録が表示されません。');
    await evaluate(`document.querySelector('.step.current .step-next').click()`);
    await sleep(1600);
    if (
      !(await evaluate(
        `document.querySelector('.step.current').dataset.stepKey==='baseline-fe-2' && document.getElementById('repetition').value==='2'`,
      ))
    )
      throw new Error('次へで次の手順と課題へ進めません。');
    await evaluate(`document.querySelector('.step.current .step-back').click()`);
    await sleep(1600);
    if (
      !(await evaluate(
        `document.querySelector('.step.current').dataset.stepKey==='baseline-fe-1' && document.getElementById('repetition').value==='1'`,
      ))
    )
      throw new Error('戻るで前の手順と課題へ戻れません。');
    // 手順を飛ばして直接移動し、完了済みの手順へも戻れること。
    await evaluate(
      `document.querySelector('[data-step-key="questionnaire"] .step-head').click()`,
    );
    await sleep(300);
    if (
      !(await evaluate(
        `document.querySelector('.step.current').dataset.stepKey==='questionnaire'`,
      ))
    )
      throw new Error('手順を飛ばして直接移動できません。');
    await evaluate(
      `document.querySelector('[data-step-key="baseline-fe-1"] .step-head').click()`,
    );
    await sleep(1600);
    if (
      !(await evaluate(
        `document.querySelector('.step.current').dataset.stepKey==='baseline-fe-1' && !document.getElementById('record-start').disabled`,
      ))
    )
      throw new Error('完了済みの手順へ戻って再実行できません。');
    const recording = await startTrial({ ...ready, status: '記録中' });
    await capture('03-recording', '記録と計時の区別', '', recording);
    await evaluate(`document.getElementById('cue').click()`);
    await sleep(150);
    await evaluate(`window.previewAudioContext.suspend()`);
    await sleep(250);
    const operatorFile = join(output, 'fixture-recovered-records/fixture-visit/operator.json');
    if (
      !existsSync(operatorFile) ||
      !JSON.parse(readFileSync(operatorFile, 'utf8')).entries.some(
        (e: any) =>
          e.type === 'timing' &&
          e.state === 'cancelled' &&
          e.reason === 'pc_audio_suspended' &&
          e.seconds === null,
      )
    )
      throw new Error('開始音の中断が未完了として保存されていません。');
    if (!(await evaluate(`document.getElementById('stopwatch').textContent==='計時取消'`)))
      throw new Error('取り消した時計が進行中のように表示されています。');
    for (let i = 0; i < 40 && (await evaluate(`document.getElementById('cue').disabled`)); i++)
      await sleep(50);
    if (await evaluate(`document.getElementById('cue').disabled`))
      throw new Error('取り消した開始合図を再予約できません。');
    await evaluate(`document.getElementById('cue').click()`);
    await capture('16-preparing', 'PC開始合図・準備中', '', {
      ...recording,
      status: '記録中',
    });
    await sleep(2300);
    await capture('17-timing-running', 'PCの正式時計・手動停止前', '', {
      ...recording,
      status: '記録中',
    });
    if (!(await evaluate(`parseFloat(document.getElementById('stopwatch').textContent)>0`)))
      throw new Error('開始合図後にPC時計が開始していません。');
    if (await evaluate(`document.getElementById('message').textContent.includes('取り消し')`))
      throw new Error('再予約後も取消メッセージが残っています。');
    await evaluate(`document.getElementById('time-stop').focus()`);
    await call('Input.dispatchKeyEvent', {
      type: 'keyDown',
      key: ' ',
      code: 'Space',
      windowsVirtualKeyCode: 32,
    });
    await call('Input.dispatchKeyEvent', {
      type: 'keyUp',
      key: ' ',
      code: 'Space',
      windowsVirtualKeyCode: 32,
    });
    await sleep(250);
    if (
      !existsSync(operatorFile) ||
      !JSON.parse(readFileSync(operatorFile, 'utf8')).entries.some(
        (e: any) => e.type === 'timing' && e.seconds > 0 && e.physicalAudioOnsetMeasured === false,
      )
    )
      throw new Error('PCの正式計時が保存されていません。');
    if (!(await evaluate(`document.getElementById('cue').disabled`)))
      throw new Error('計時済み試行の開始合図が再び有効になっています。');
    const training = await startTrial({ ...ready, phase: 'Training', status: '練習記録中' });
    await capture('04-training', '練習終了と記録終了', '', training);
    if (
      !(await evaluate(`
        !document.querySelector('#phase option[value="RetentionAssessment"]') &&
        document.getElementById('rest1-timer').textContent === '短い休憩1分' &&
        document.getElementById('rest3-timer').textContent === '長い休憩3分' &&
        document.getElementById('next-action').textContent.includes('セットを数え') &&
        document.getElementById('phase').value === 'Training' &&
        document.getElementById('stopwatch').textContent === '0.0 s' &&
        document.querySelector('.step.current .lap-remaining').textContent === 'あと 6 セット' &&
        document.querySelector('.step.current .lap-detail').textContent.includes('0 / 6 セット')
      `))
    )
      throw new Error('実験手順と時点・目安タイマーが一致しません。');
    for (const [id, seconds] of [['rest1-timer', 60], ['rest3-timer', 180]]) {
      const beforeReminder = JSON.stringify(device.getSnapshot());
      await evaluate(`
        window.previewNow = performance.now.bind(performance);
        window.previewClockOffset = 0;
        Object.defineProperty(performance, 'now', { configurable:true,
          value:()=>window.previewNow()+window.previewClockOffset });
        document.getElementById('${id}').click();
      `);
      await sleep(100);
      if (!(await evaluate(`new RegExp(' ${seconds} s$').test(document.getElementById('reminder').textContent)`)))
        throw new Error('目安タイマーが設定した分数から始まりません。');
      await evaluate(`window.previewClockOffset = ${seconds * 1000 + 1000}`);
      await sleep(100);
      if (
        !(await evaluate(
          `document.getElementById('reminder').textContent.includes('終了は手動')`,
        )) ||
        JSON.stringify(device.getSnapshot()) !== beforeReminder
      )
        throw new Error('目安タイマーが実験状態を変更しました。');
      await evaluate(`
        document.getElementById('timer-cancel').click();
        delete performance.now; delete window.previewNow; delete window.previewClockOffset;
      `);
    }
    await evaluate(`
      document.querySelector('.step.current .lap-plus').click();
      document.querySelector('.step.current .lap-plus').click();
    `);
    if (
      !(await evaluate(
        `document.querySelector('.step.current .lap-remaining').textContent==='あと 4 セット'`,
      ))
    )
      throw new Error('セット数を数えて残りを表示できません。');
    await sleep(900); // 目安タイマーの固定時計を戻した後の再描画を待つ
    if (
      !(await evaluate(
        `document.getElementById('training-end').disabled && document.getElementById('training-end').textContent.includes('あと')`,
      ))
    )
      throw new Error('記録開始から30秒のFB停止ガードが働いていません。');
    device.setSnapshot({ ...device.getSnapshot(), trainingEnded: true });
    await sleep(1100);
    await capture(
      '05-training-end',
      'FB終了後も安全停止まで記録',
      '',
      device.getSnapshot(),
    );
    if (await evaluate(`document.getElementById('training-resume').hidden`))
      throw new Error('FB停止後に再開ボタンが表示されません。');
    await evaluate(`document.getElementById('record-end').click()`);
    await sleep(1100);
    await evaluate(`document.querySelector('.step.current .step-next').click()`);
    await sleep(1100);
    const lapRecord = JSON.parse(readFileSync(operatorFile, 'utf8')).entries.findLast(
      (e: any) => e.type === 'practice_laps',
    );
    if (lapRecord?.completed !== 2 || lapRecord?.target !== 6 || lapRecord?.task !== 'FigureEight')
      throw new Error('数えたセット数が保存されていません。');
    if (
      !(await evaluate(
        `document.querySelector('.step.current').dataset.stepKey==='rest-1'`,
      ))
    )
      throw new Error('練習の次が1分休憩になっていません。');
    await capture('06-small-pc', '小さいPC画面', 'baseline-fe-1', ready, 1000, 900);
    await capture('07-settings', '入力・5台・左右軸校正', 'setup', ready);
    await capture('08-understanding', '左右の見本と口頭回答', 'understanding', ready);
    await evaluate(`document.querySelector('#examples button[data-modality="Auditory"]').click()`);
    await sleep(1100);
    const exampleRecord = JSON.parse(readFileSync(operatorFile, 'utf8')).entries.findLast(
      (e: any) => e.type === 'example',
    );
    if (
      exampleRecord?.leftRps !== 0.375 ||
      exampleRecord?.rightRps !== 0 ||
      exampleRecord?.rangeRps !== 0.75 ||
      exampleRecord?.physicalOutputConfirmed !== false
    )
      throw new Error('理解確認の見本がHMDの提示範囲に従っていません。');
    await capture(
      '09-questionnaire',
      '6領域と未回答の区別',
      'questionnaire',
      ready,
      1440,
      1100,
      '#scales',
    );
    await capture('10-records', '保存先と回収', 'records', ready);
    await capture('11-missing', '手首欠測だけでは提示を止めない', 'baseline-fe-1', {
      ...ready,
      devices: ready.devices.map((d: any, i: number) => ({ ...d, valid: i >= 2 })),
    });
    await capture('12-interrupted', '通信・中断後の手動判断', 'baseline-fe-1', {
      ...ready,
      status: '未完了',
      error: 'operator_connection_lost',
    });
    await capture('13-export-failure', '回収失敗・元データを保持', 'records', {
      ...ready,
      exportStatus: '転送失敗。元データは保持。再回収できます。',
    });
    await capture('14-export-success', '試行別コピー・照合済み', 'records', {
      ...ready,
      exportStatus: 'PCへコピー・SHA-256照合済み。元記録を保持。',
    });
    const laptop = await startTrial({ ...ready, status: '記録中' });
    await capture('18-laptop', 'ノートPC・主操作が画面内', '', laptop, 1366, 768);
    shots.pop(); // The final image below is the evidence for this viewport, after the cue starts.
    await evaluate(`document.getElementById('cue').click()`);
    await sleep(3300);
    await capture('18-laptop', 'ノートPC・計時中の主操作が画面内', '', laptop, 1366, 768);
    const offscreen = await evaluate(
      `['cue','time-stop','record-end','abort'].filter(id=>{const e=document.getElementById(id);if(!e.getClientRects().length)return false;const r=e.getBoundingClientRect();return r.bottom>innerHeight||r.left<0||r.right>innerWidth;})`,
    );
    if (offscreen.length) throw new Error('ノートPCで主操作が見切れます: ' + offscreen.join(','));
    await evaluate(`document.getElementById('time-stop').click()`);
    for (const [index, stage] of [
      'Home',
      'Forward',
      'Candidate',
      'Manual',
      'Paused',
      'Result',
    ].entries())
      await capture(
        19 + index + '-preparation-' + stage.toLowerCase(),
        '準備・' + stage,
        'setup',
        { ...ready, preparation: preparationFixture(stage) },
        1366,
        900,
      );
    await evaluate(`document.querySelector('details.technical').open=true`);
    await capture(
      '26-eye-display',
      '表示位置と視線の状態・合成例',
      'setup',
      {
        ...ready,
        eyeStatus: '一部欠測',
        eyeReason: 'synthetic_fixture_one_eye_missing',
        eyeQuality: {
          source: 'synthetic_fixture',
          frames: 100,
          leftValidRatio: 1,
          rightValidRatio: 0.7,
        },
      },
      1366,
      1000,
      '#eye-state',
    );
    await capture(
      '27-eye-unavailable',
      '視線取得不可でも実験を継続できる',
      'setup',
      {
        ...ready,
        displayAligned: false,
        eyeStatus: '取得不可',
        eyeReason: 'eye_extension_unavailable',
      },
      1366,
      1000,
      '#eye-state',
    );
    await evaluate(`document.querySelector('details.technical').open=false`);
    await capture(
      '28-five-entries',
      '独立した5つの準備機能',
      'setup',
      { ...ready, preparation: preparationFixture('Home') },
      1366,
      768,
    );
    if (!(await evaluate(`document.querySelectorAll('#preparation-entries button').length===5`)))
      throw new Error('準備機能の5つの入口がありません。');
    if (
      !(await evaluate(
        `(()=>{const e=document.getElementById('align-display'),r=e.getBoundingClientRect();return !e.disabled&&r.top>=0&&r.bottom<=innerHeight;})()`,
      ))
    )
      throw new Error('表示位置の合わせ直しを詳細欄なしで操作できません。');
    const entryRects = await evaluate(
      `Array.from(document.querySelectorAll('#preparation-entries button')).map(e=>{const r=e.getBoundingClientRect();return {top:r.top,right:r.right,bottom:r.bottom};})`,
    );
    if (
      entryRects.some((r: any) => r.top !== entryRects[0].top || r.right > 1366 || r.bottom > 768)
    )
      throw new Error('準備機能の入口が横並びで画面内に収まりません。');
    const beforeFree = readFileSync(operatorFile, 'utf8');
    await evaluate(`document.querySelector('#preparation-entries>div:nth-child(4) button').click()`);
    await sleep(1100);
    await capture(
      '29-free-menu',
      '自由走行・停止中のモダリティ選択',
      'setup',
      device.getSnapshot(),
      1366,
      768,
    );
    await evaluate(`document.querySelectorAll('#guide-actions button')[1].click()`);
    await sleep(1100);
    if (device.getSnapshot().preparation.stage !== 'Free')
      throw new Error('視覚の自由走行を開始できません。');
    if (
      !(await evaluate(
        `document.getElementById('guide-instruction').textContent.includes('自由に走れます')`,
      ))
    )
      throw new Error('自由走行中に接続待ちの説明が表示されています。');
    await capture(
      '30-free-visual',
      '実測速度の確認・自由走行は保存しない',
      'setup',
      device.getSnapshot(),
      1366,
      768,
    );
    if (
      !(await evaluate(
        `document.getElementById('record-start').disabled&&document.getElementById('free-state').textContent.includes('保存なし')`,
      ))
    )
      throw new Error('自由走行と研究記録を区別できません。');
    await evaluate(`document.getElementById('prep-cancel').click()`);
    await sleep(1100);
    await capture('31-free-result', '自由走行の手動終了', 'setup', device.getSnapshot(), 1366, 768);
    await evaluate(`document.querySelector('#preparation-entries>div:nth-child(4) button').click()`);
    await sleep(1100);
    await evaluate(`document.querySelectorAll('#guide-actions button')[2].click()`);
    await sleep(1100);
    await capture('32-free-auditory', '聴覚の自由走行', 'setup', device.getSnapshot(), 1366, 768);
    const lost = structuredClone(device.getSnapshot());
    lost.preparation.speedValid = false;
    lost.devices[2].valid = false;
    await capture('33-free-missing', '自由走行中の欠測・両FBを停止', 'setup', lost, 1366, 768);
    if (!(await evaluate(`document.getElementById('free-state').textContent.includes('FB停止中')`)))
      throw new Error('自由走行の欠測理由が表示されません。');
    await evaluate(`document.getElementById('prep-cancel').click()`);
    await sleep(1100);
    const stoppedWithMissing = {
      ...ready,
      calibrationReady: false,
      canAlignDisplay: false,
      displayAlignmentReason: '走行用3台の登録・追跡と校正を確認してください。',
      preparation: {
        ...preparationFixture('FreeStopping'),
        safeToShowPanel: false,
        canConfirmStopped: true,
      },
      devices: ready.devices.map((d: any, i: number) => ({ ...d, valid: i !== 2 })),
    };
    await capture(
      '38-free-stop-confirmation',
      '欠測時・実施者による停止確認',
      'setup',
      stoppedWithMissing,
      1366,
      768,
    );
    await evaluate(`document.getElementById('confirm-stopped').click()`);
    await sleep(1100);
    if (device.getSnapshot().preparation?.stopConfirmedManually !== true)
      throw new Error('欠測中の停止確認から準備へ戻れません。');
    await capture(
      '39-free-stop-result',
      '停止確認後・再開には追跡が必要',
      'setup',
      device.getSnapshot(),
      1366,
      768,
    );
    if (readFileSync(operatorFile, 'utf8') !== beforeFree)
      throw new Error('自由走行で既存の研究記録が変更されました。');
    for (const stage of ['MotionMenu', 'FeedbackMenu'])
      await capture(
        '34-' + stage.toLowerCase(),
        '独立した検査：' + stage,
        'setup',
        { ...ready, preparation: preparationFixture(stage) },
        1366,
        768,
      );
    const trackingWait = {
      ...ready,
      calibrationReady: false,
      preparation: preparationFixture('TrackingWait'),
      devices: ready.devices.slice(2).map((d: any, i: number) => ({ ...d, valid: i !== 0 })),
    };
    await capture(
      '35-tracking-wait',
      '開始不可の理由・追跡中2／5台',
      'setup',
      trackingWait,
      1366,
      768,
    );
    if (
      !(await evaluate(
        `document.querySelector('#preparation-entries button').disabled&&document.getElementById('preparation-entries').textContent.includes('2／5')`,
      ))
    )
      throw new Error('追跡待ちの理由がありません。');
    await capture(
      '36-tracking-restored',
      '追跡復帰後・再読込なしで開始可能',
      'setup',
      { ...ready, preparation: preparationFixture('Home') },
      1366,
      768,
    );
    if (await evaluate(`document.querySelector('#preparation-entries button').disabled`))
      throw new Error('追跡復帰後も登録ボタンが無効です。');
    const orphan = { ...ready, running: true, trialId: 'reloaded-unowned-trial' };
    device.setSnapshot(orphan);
    await evaluate(`
      const flow = JSON.parse(localStorage.getItem('wheelchair-flow') || '{}');
      flow.stepIndex = 3;
      localStorage.setItem('wheelchair-flow', JSON.stringify(flow));
    `);
    await call('Page.reload');
    await sleep(1400);
    await capture('25-reloaded', '再読込後の時計を誤って再開しない', '', orphan, 1366, 768);
    if (
      !(await evaluate(
        `document.getElementById('cue').disabled&&document.getElementById('record-end').disabled&&document.getElementById('next-action').textContent.includes('引き継げません')`,
      ))
    )
      throw new Error('再読込後の時計が継続できるように見えます。');
    await evaluate(
      `document.getElementById('scale-0').value='95';document.getElementById('question-notes').value='previous participant fixture'`,
    );
    device.setSnapshot({ ...ready, visitId: 'second-fixture-visit', participantId: 'P002' });
    await sleep(1100);
    if (
      !(await evaluate(
        `document.getElementById('scale-0').value===''&&document.getElementById('question-notes').value===''`,
      ))
    )
      throw new Error('次の参加者へ回答が残っています。');
    device();
    await sleep(3600);
    await call('Emulation.setDeviceMetricsOverride', {
      width: 1440,
      height: 1100,
      deviceScaleFactor: 1,
      mobile: false,
    });
    await evaluate(`document.querySelector('[data-step-key="baseline-fe-1"] .step-head').click();window.scrollTo(0,0)`);
    await sleep(100);
    const stale = await call('Page.captureScreenshot', { format: 'png' });
    writeFileSync(join(output, '15-disconnected.png'), Buffer.from(stale.data, 'base64'));
    shots.push({
      name: '15-disconnected',
      file: '15-disconnected.png',
      title: '通信の鮮度・切断',
      width: 1440,
      height: 1100,
      crops: {},
    });
    const commit = spawnSync('git', ['rev-parse', 'HEAD'], {
      cwd: root,
      encoding: 'utf8',
    }).stdout.trim();
    const dirty = !!spawnSync('git', ['status', '--porcelain'], {
      cwd: root,
      encoding: 'utf8',
    }).stdout.trim();
    const manifest = {
      passed: true,
      source_commit: commit,
      source_dirty: dirty,
      rendering:
        'Actual Chrome rendering of the shipped operator frontend; synthetic device fixtures',
      physical_device_measured: false,
      shots,
    };
    writeFileSync(join(output, 'manifest.json'), JSON.stringify(manifest, null, 2));
    await call('Page.navigate', { url: 'about:blank' });
    await sleep(100);
    await call('Page.setDocumentContent', {
      frameId: (await call('Page.getFrameTree')).frameTree.frame.id,
      html:
        '<!doctype html><meta charset="utf-8"><style>body{margin:24px;background:#eee;font:18px sans-serif}main{display:grid;grid-template-columns:repeat(3,1fr);gap:16px}article{background:white;padding:12px}img{width:100%;height:270px;object-fit:contain}h2{font-size:18px;margin:0 0 8px}</style><h1>実施者画面一覧（合成入力・実ブラウザー）</h1><main>' +
        shots
          .map(
            (s) =>
              '<article><h2>' +
              s.title +
              '</h2><img src="data:image/png;base64,' +
              readFileSync(join(output, s.file)).toString('base64') +
              '"></article>',
          )
          .join('') +
        '</main>',
    });
    await call('Emulation.setDeviceMetricsOverride', {
      width: 1440,
      height: 2200,
      deviceScaleFactor: 1,
      mobile: false,
    });
    await sleep(300);
    const overview = await call('Page.captureScreenshot', {
      format: 'png',
      captureBeyondViewport: true,
    });
    writeFileSync(join(output, 'overview.png'), Buffer.from(overview.data, 'base64'));
    writeFileSync(
      join(output, 'index.html'),
      '<!doctype html><html lang="ja"><meta charset="utf-8"><title>実施者画面の確認</title><style>body{font-family:system-ui;background:#eee;margin:30px}article{background:white;padding:20px;margin:20px 0}img{max-width:100%;border:1px solid #aaa}a{color:#1756b8}</style><h1>実施者画面の実ブラウザー画像</h1><p>合成データを使用。実機・現地の検証ではありません。Source: ' +
        commit +
        '</p><p><a href="overview.png">画面一覧PNG</a></p>' +
        shots
          .map(
            (s) =>
              '<article><h2>' +
              s.title +
              '</h2><p>' +
              s.width +
              '×' +
              s.height +
              '</p><a href="' +
              s.file +
              '"><img src="' +
              s.file +
              '"></a>' +
              Object.values(s.crops)
                .map((f) => '<p><a href="' + f + '"><img src="' + f + '"></a></p>')
                .join('') +
              '</article>',
          )
          .join('') +
        '</html>',
    );
    rmSync(finalOutput + '.previous', { recursive: true, force: true });
    if (existsSync(finalOutput)) renameSync(finalOutput, finalOutput + '.previous');
    renameSync(output, finalOutput);
    makeShareable(finalOutput);
    console.log('実施者画面を撮影しました: ' + join(finalOutput, 'index.html'));
    return finalOutput;
  } finally {
    device();
    ws?.close();
    chrome.kill('SIGTERM');
    await app.close();
    await sleep(300);
    rmSync(profile, { recursive: true, force: true });
  }
}
if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url))
  captureConsole().catch((error) => {
    console.error(error);
    process.exitCode = 1;
  });
