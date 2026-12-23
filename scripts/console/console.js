import { TrialClock, TrialOwnership, spaceStops, audioInterruptsClock } from './timing.mjs';
const $ = (id) => document.getElementById(id);
const csrf = document.querySelector('meta[name=csrf]').content;
const clock = new TrialClock(),
  clockSession = crypto.randomUUID();
const ownership = new TrialOwnership();
let orphanedTrial = false;
let view,
  state,
  pendingId = '',
  pendingAt = 0,
  oldVisit = '',
  oldSourceKind = '',
  audio,
  nodes = [],
  cueInfo = {},
  reminderEnd = 0,
  reminderName = '',
  lastClockState = 'idle',
  guardTrialId = '',
  guardSince = 0,
  headsetTimingSavedTrial = '';
const message = (text, error = false) => {
  $('message').textContent = text;
  $('message').hidden = !text;
  $('message').classList.toggle('error', error);
};
async function api(path, body) {
  const response = await fetch('/api/' + path, {
    method: body === undefined ? 'GET' : 'POST',
    headers: { 'Content-Type': 'application/json', 'X-CSRF-Token': csrf },
    body: body === undefined ? undefined : JSON.stringify(body),
  });
  const text = await response.text();
  let data;
  try {
    data = JSON.parse(text);
  } catch {
    throw new Error('PCサーバーから不正な応答がありました（HTTP ' + response.status + '）。');
  }
  if (!response.ok) throw new Error(data.error || '通信に失敗しました。');
  return data;
}
async function saveEntry(type, data) {
  if (!state?.visitId) throw new Error('先に来訪を作成してください。');
  const record = {
    visitId: state.visitId,
    entry: {
      id: crypto.randomUUID(),
      type,
      participantId: state.participantId,
      trialId: state.trialId,
      browserClockSession: clockSession,
      utc: new Date().toISOString(),
      ...data,
    },
  };
  const key = 'wheelchair-unsaved-' + record.entry.id;
  let stored = false;
  try {
    localStorage.setItem(key, JSON.stringify(record));
    stored = true;
  } catch {
    // Browser storage being full must not block saving to the PC.
  }
  try {
    await api('record', record);
    if (stored) localStorage.removeItem(key);
  } catch (e) {
    message('PC保存失敗。ブラウザーに未回収記録を保持：' + e.message);
    if (state.running) command('abort', 'pc_record_save_failure').catch(() => {});
    throw e;
  }
}
async function retryUnsaved() {
  let failure = '';
  for (const key of Object.keys(localStorage).filter((k) => k.startsWith('wheelchair-unsaved-'))) {
    try {
      await api('record', JSON.parse(localStorage.getItem(key)));
      localStorage.removeItem(key);
    } catch (e) {
      // One broken record must not block resending the rest.
      failure = e.message;
    }
  }
  if (failure) message('未保存のPC記録があります：' + failure);
}
async function command(action, value = '', number = 0) {
  if (pendingId && action !== 'abort' && action !== 'prep.cancel')
    throw new Error('前の操作の応答を待っています。');
  pendingId = 'sending';
  pendingAt = performance.now();
  render();
  try {
    const result = await api('command', {
      visitId: state?.visitId || '',
      revision: state?.revision || 0,
      action,
      value,
      number,
    });
    pendingId = result.id;
    if (action === 'start') ownership.requested(result.id);
  } catch (e) {
    pendingId = '';
    throw e;
  }
}
function safe(work) {
  return async () => {
    try {
      await work();
    } catch (e) {
      message(e.message, true);
      render();
    }
  };
}
function click(id, fn) {
  $(id).addEventListener('click', safe(fn));
}
function cancelAudio() {
  for (const node of nodes) {
    try {
      node.stop();
    } catch {}
  }
  nodes = [];
}
async function endClock(cancel = false, reason = '') {
  const result = cancel ? clock.cancel(reason) : clock.stop();
  if (!result) return;
  cancelAudio();
  await saveEntry('timing', { ...result, ...cueInfo, physicalAudioOnsetMeasured: false });
  message(
    cancel
      ? '計時を取り消し、理由を保存しました。'
      : '正式計時を保存しました。安全停止後に記録を終了してください。',
  );
}
async function startCue() {
  if (!view?.connected || !state?.running || state.phase === 'Training')
    throw new Error('評価の記録開始応答後に合図を出してください。');
  if (orphanedTrial)
    throw new Error('再読込前の時計を復元できません。中止して新しい記録でやり直してください。');
  if (clock.hasResultFor(state.trialId))
    throw new Error('この試行は計時済みです。再試行は新しい記録として開始してください。');
  if (!audio) {
    audio = new AudioContext();
    audio.addEventListener('statechange', () => {
      if (audioInterruptsClock(clock.state, audio.state))
        safe(() => endClock(true, 'pc_audio_' + audio.state))();
    });
  }
  await audio.resume();
  if (audio.state !== 'running') throw new Error('PCの音声出力を有効にしてください。');
  if (['preparing', 'running'].includes(clock.state)) return;
  cancelAudio();
  const nowMs = performance.now(),
    audioNow = audio.currentTime,
    lead = 0.08;
  clock.prepare((3 + lead) * 1000, state.trialId);
  cueInfo = {
    audioContextScheduledStartSeconds: audioNow + lead + 3,
    audioContextSampleSeconds: audioNow,
    performanceSampleMs: nowMs,
    softwareCueReachedAtMs: null,
  };
  for (let i = 0; i < 4; i++) {
    const oscillator = audio.createOscillator(),
      gain = audio.createGain(),
      at = audioNow + lead + i,
      duration = i === 3 ? 0.22 : 0.09;
    oscillator.frequency.value = i === 3 ? 880 : 440;
    gain.gain.setValueAtTime(0, at);
    gain.gain.linearRampToValueAtTime(0.15, at + 0.01);
    gain.gain.setValueAtTime(0.15, at + duration - 0.01);
    gain.gain.linearRampToValueAtTime(0, at + duration);
    oscillator.connect(gain).connect(audio.destination);
    oscillator.start(at);
    oscillator.stop(at + duration);
    nodes.push(oscillator);
  }
  await command('startCue');
  await saveEntry('cue_scheduled', {
    ...clock.result(),
    ...cueInfo,
    physicalAudioOnsetMeasured: false,
  });
  message('ゴーグルで開始合図を出します。ゴールは自動で判定します。');
}
click('pair', async () => {
  const candidate = view?.candidates?.[0];
  if (!candidate) throw new Error('ゴーグルの接続を待ってください。');
  await api('pair', { deviceId: candidate.deviceId, code: $('pair-code').value });
});
click('prep-cancel', () => command('prep.cancel'));
click('confirm-stopped', () => command('prep.confirmStopped'));
click('manual-assign', () =>
  command('prep.select', $('manual-device').value, state?.preparation?.manualRole),
);
click('create', () => command('createVisit', $('participant').value.trim()));
click('apply-group', () => command('setGroup', $('group').value));
const groupNames = {
  Auditory: '聴覚',
  Visual: '視覚',
  NoFeedback: '追加FBなし',
  unallocated: '未登録',
};
const deviceLabel = (device) =>
  '機器 ' +
  String.fromCharCode(
    65 +
      [...(state?.devices || [])]
        .map((d) => d.key)
        .sort()
        .indexOf(device.key),
  );
const phaseNames = {
  Preparation: '共通習熟',
  Baseline: '事前評価',
  Training: '練習',
  ImmediateAssessment: '直後評価',
  Rest: '休憩',
  RetentionAssessment: '保持評価',
};
const taskNames = { FigureEight: '8の字', Straight: '線課題', None: '未選択' };
const phases = [
    'Preparation',
    'Baseline',
    'Training',
    'ImmediateAssessment',
    'Rest',
    'RetentionAssessment',
  ],
  tasks = ['None', 'Straight', 'FigureEight'];
click('apply-selection', () => {
  manualOverride = true;
  const phase = phases.indexOf($('phase').value);
  const task = tasks.indexOf($('task').value);
  const repetition = Number($('repetition').value);
  if (phase < 0 || task < 0)
    throw new Error('現在の時点・課題はこの画面の選択肢にありません。状態を確認してください。');
  if (!Number.isInteger(repetition) || repetition < 1 || repetition > 99)
    throw new Error('反復は1–99の整数にしてください。');
  return command('setSelection', JSON.stringify({ phase, task, repetition }));
});
click('record-start', () => {
  cancelAudio();
  clock.reset();
  cueInfo = {};
  return command('start');
});
click('cue', startCue);
click('time-stop', () => endClock());
click('record-end', async () => {
  if (orphanedTrial) throw new Error('時計を引き継げない記録です。中止してやり直してください。');
  if (['preparing', 'running'].includes(clock.state))
    await endClock(true, 'record_ended_before_time_stop');
  await command('finishTrial');
});
click('training-end', () => command('trainingEnd'));
click('training-resume', () => command('trainingResume'));
click('abort', async () => {
  if (['preparing', 'running'].includes(clock.state)) await endClock(true, 'operator_abort');
  await command('abort', orphanedTrial ? 'browser_session_changed' : 'operator_abort');
});
click('set-input', () => command('setInput', $('input-kind').value));
click('set-volume', () => {
  const volume = $('volume').value === '' ? NaN : Number($('volume').value);
  if (!Number.isFinite(volume) || volume < 0 || volume > 0.3)
    throw new Error('音量の範囲は0–0.3です。');
  return command('setVolume', '', volume);
});
click('align-display', () => command('alignDisplay'));
click('eye-calibration', () => command('eyeCalibration', 'confirmed'));
click('capture', () => command('calibrate'));
click('reset-calibration', () => command('resetCalibration'));
click('export', () => command('export'));
click('export-usb', () => command('exportUsb'));
const startReminder = (name, minutes) => {
  reminderEnd = performance.now() + minutes * 60000;
  reminderName = name;
};
click('rest1-timer', () => startReminder('短い休憩', 1));
click('rest3-timer', () => startReminder('長い休憩', 3));
click('timer-cancel', () => {
  reminderEnd = 0;
});
const settingLabels = {
  stillSeconds: '静止確認（秒）',
  minimumTravelMeters: '前後それぞれの移動（m）',
  minimumRotationDegrees: '車輪回転（度）',
  minimumAxisCoherence: '定軸性（比率）',
  minimumValidRatio: '有効サンプル（比率）',
  motionTimeoutSeconds: '動作待機上限（秒）',
  stillSpeedMeters: '静止の並進（m/秒）',
  stillAngularDegrees: '静止の回転（度/秒）',
  maximumBodyRotationDegrees: '車体の姿勢変化（度）',
  minimumWheelSeparationMeters: '左右の間隔（m）',
  maximumAxisForwardDot: '軸と前進方向の内積',
  maximumReturnAxisAngleDegrees: '前後の軸の差（度）',
};
const settingsCard = document.createElement('div');
settingsCard.innerHTML =
  '<h2>準備の判定設定</h2><p class="hint">機能チェックの試作用設定です。変更後は割当・校正を取り直します。研究のFB設定とは別です。</p><div id="prep-settings" class="row"></div><button id="save-prep-settings">判定設定を保存</button> <button id="reset-prep-settings">初期値へ戻す</button><h2>チェックの詳細</h2><pre id="prep-diagnostics"></pre>';
document.querySelector('.technical-content').append(settingsCard);
for (const [key, label] of Object.entries(settingLabels)) {
  const e = document.createElement('label');
  e.textContent = label;
  const input = document.createElement('input');
  input.type = 'number';
  input.step = 'any';
  input.id = 'setting-' + key;
  e.append(input);
  $('prep-settings').append(e);
}
click('save-prep-settings', () => {
  const settings = Object.fromEntries(
    Object.keys(settingLabels).map((k) => [
      k,
      $('setting-' + k).value === '' ? NaN : Number($('setting-' + k).value),
    ]),
  );
  if (Object.values(settings).some((v) => !Number.isFinite(v)))
    throw new Error('判定設定に数値を入力してください。');
  return command('prep.settings', JSON.stringify(settings));
});
click('reset-prep-settings', () => command('prep.settings', 'default'));
click('save-understanding', async () => {
  await saveEntry('understanding', { notes: $('understanding').value });
  message('理解確認をPCへ保存しました。');
});
const scales = [
  [
    '精神的要求',
    '練習中、頭をどれくらい使いましたか。考えたり、判断したり、音や表示に注意を向けたりする負担です。',
    'まったく使わなかった',
    '非常に使った',
  ],
  [
    '身体的要求',
    '体をどれくらい使いましたか。漕ぐ動作そのものの、体への負担です。',
    'まったく使わなかった',
    '非常に使った',
  ],
  [
    '時間的圧迫感',
    '時間に追われる感じはどれくらいありましたか。急がなければ、と感じる圧迫感です。',
    'まったくなかった',
    '非常にあった',
  ],
  [
    '作業達成度',
    '練習で、思ったとおりに漕げたと思いますか。うまくいったと感じるほど小さい数字、うまくいかなかったと感じるほど大きい数字で答えてください。',
    '思ったとおりにできた',
    'まったくできなかった',
  ],
  [
    '努力',
    '思ったとおりに漕ぐために、どれくらい一生懸命やらなければなりませんでしたか。頭と体の両方を含みます。',
    'まったく一生懸命でなかった',
    '非常に一生懸命だった',
  ],
  [
    '不満',
    '練習中、不安やいらいら、ストレスをどれくらい感じましたか。安心して落ち着いていられたほど、小さい数字です。',
    'まったく感じなかった',
    '非常に感じた',
  ],
];
const labels = scales.map((scale) => scale[0]);
scales.forEach(([label, question, low, high], i) => {
  const e = document.createElement('div');
  e.className = 'scale-item';
  const text = document.createElement('div');
  const name = document.createElement('strong');
  name.textContent = label;
  const read = document.createElement('span');
  read.textContent = '「' + question + '」';
  const anchors = document.createElement('span');
  anchors.className = 'hint';
  anchors.textContent = '0：' + low + ' ／ 100：' + high;
  text.append(name, read, anchors);
  const input = document.createElement('input');
  input.type = 'number';
  input.min = '0';
  input.max = '100';
  input.id = 'scale-' + i;
  input.setAttribute('aria-label', label);
  e.append(text, input);
  $('scales').append(e);
});
click('save-questionnaire', async () => {
  const values = labels.map((_, i) =>
    $('scale-' + i).value === '' ? null : Number($('scale-' + i).value),
  );
  // VR sickness is recorded separately from the NASA-TLX values.
  const vrSickness =
    $('vr-sickness').value === '' ? null : Number($('vr-sickness').value);
  if (
    [...values, vrSickness].some(
      (x) => x !== null && (!Number.isFinite(x) || x < 0 || x > 100),
    )
  )
    throw new Error('尺度は0–100、未回答は空欄にしてください。');
  await saveEntry('questionnaire', {
    values,
    vrSickness,
    notes: $('question-notes').value,
  });
  message('質問紙をPCへ保存しました。');
});
for (const modality of ['Auditory', 'Visual']) {
  const row = document.createElement('div');
  row.className = 'row';
  const name = document.createElement('strong');
  name.textContent = modality === 'Auditory' ? '音' : '表示';
  row.append(name);
  for (const [label, leftFraction, rightFraction] of [
    ['左だけ', 0.5, 0],
    ['右だけ', 0, 0.5],
    ['左が速い', 0.8, 0.3],
  ]) {
    const b = document.createElement('button');
    b.textContent = label;
    b.dataset.modality = modality;
    b.onclick = safe(async () => {
      const range = state?.feedbackRangeRps;
      if (!(Number.isFinite(range) && range > 0))
        throw new Error('提示範囲を取得できません。APKとPCを同じ版に更新してください。');
      const l = leftFraction * range,
        r = rightFraction * range;
      await command('quick', `${modality}:${l}:${r}`);
      if (state.visitId)
        await saveEntry('example', {
          modality,
          leftRps: l,
          rightRps: r,
          rangeRps: range,
          presentationRequested: true,
          physicalOutputConfirmed: false,
        });
    });
    row.append(b);
  }
  $('examples').append(row);
}
window.addEventListener('keydown', (e) => {
  if (spaceStops(e) && clock.tick() === 'running') {
    e.preventDefault();
    safe(() => endClock())();
  }
});
for (const id of ['participant', 'group', 'phase', 'task', 'repetition']) {
  $(id).addEventListener('input', render);
  $(id).addEventListener('change', render);
}
for (const id of ['phase', 'task', 'repetition'])
  $(id).addEventListener('change', () => {
    manualOverride = true;
  });
function render() {
  if (!view) return;
  $('mode').textContent = view.state?.sourceKind?.startsWith('synthetic')
    ? '合成入力・実計測には使用不可'
    : view.state?.sourceKind === 'vive_ultimate_tracker'
      ? '実測入力'
      : '入力確認待ち';
  const required = [2, 3, 4].filter((i) =>
    view.state?.devices?.some((d) => d.key === view.state.bindings?.[i] && d.valid),
  ).length;
  const wrists = [0, 1].filter((i) =>
    view.state?.devices?.some((d) => d.key === view.state.bindings?.[i] && d.valid),
  ).length;
  $('connection').textContent = view.connected
    ? required
      ? `接続中 ／ 走行 ${required}/3 ・ 手首 ${wrists}/2`
      : `接続中・${view.state?.devices?.filter((d) => d.valid).length || 0}台検出・割当前`
    : 'ゴーグル未接続';
  $('pair').disabled = !view.candidates?.length;
  $('pair-help').textContent = view.candidates?.length
    ? 'ゴーグルを検出しました。表示された6桁の番号を入力して承認してください。'
    : view.paired
      ? '接続を承認済みです。再接続が必要になったら、表示された6桁の番号を入力して承認してください。'
      : 'ゴーグルからの接続を待っています。PCとゴーグルを同じWi-Fiにつなぎ、アプリを開いてください。';
  $('data-path').textContent = 'PC保存先：' + view.dataDirectory;
  state = view.state;
  $('operation-status').textContent = state?.running
    ? '試行を記録中'
    : state?.transferring
      ? 'PCへコピー中'
      : state?.preparation?.active
        ? state.preparation.mode === 'free'
          ? '自由走行・保存なし'
          : '準備チェック中'
        : '停止中';
  const problems = {
    operator_connection_lost:
      'PCとの通信が途切れたため、試行を未完了で停止しました。接続を確認し、再開する課題を選んでください。',
    browser_session_changed:
      'ブラウザーの時計を引き継げないため、未完了で中止しました。新しい記録でやり直してください。',
    application_pause: 'ゴーグルが中断されました。再装着と追跡を確認してください。',
    xr_or_head_tracking_lost: 'ゴーグルの追跡・表示を確認してください。復帰後も自動再開しません。',
    tracking_origin_changed_recalibrate: '計測原点が変わりました。校正を取り直してください。',
  };
  const systemProblem = state?.error
    ? problems[state.error] || '確認が必要です：' + state.error
    : state && !state.presentationReady
      ? state.presentationStatus || 'ゴーグルの表示・追跡を確認してください。'
      : '';
  $('system-problem').hidden = !systemProblem;
  $('system-problem').textContent = systemProblem;
  if (state && oldVisit !== state.visitId) {
    oldVisit = state.visitId;
    if (state.visitId && flowVisitId && flowVisitId !== state.visitId) resetFlow(state.visitId);
    else if (state.visitId && !flowVisitId) {
      flowVisitId = state.visitId;
      persistFlow();
    }
    $('participant').value = state.participantId || '';
    $('group').value = ['Auditory', 'Visual', 'NoFeedback'].includes(state.group)
      ? state.group
      : '';
    $('phase').value = state.phase;
    $('task').value = state.task;
    $('repetition').value = state.repetition;
    $('understanding').value = '';
    $('question-notes').value = '';
    labels.forEach((_, i) => ($('scale-' + i).value = ''));
  }
  if (state && oldSourceKind !== state.sourceKind) {
    oldSourceKind = state.sourceKind;
    $('input-kind').value = state.sourceKind?.startsWith('synthetic') ? 'synthetic' : 'actual';
  }
  if (state?.running) {
    // Disabled editors describe the active trial, never an earlier unsubmitted draft.
    $('participant').value = state.participantId || '';
    $('group').value = ['Auditory', 'Visual', 'NoFeedback'].includes(state.group)
      ? state.group
      : '';
    $('phase').value = state.phase;
    $('task').value = state.task;
    $('repetition').value = state.repetition;
  }
  const busy = !!pendingId || !!view.pending,
    active = !!state?.running,
    preparing = !!state?.preparation?.active,
    usable = view.connected && !busy && !state?.transferring;
  $('identity').textContent = state?.visitId
    ? `${state.participantId} ／ ${groupNames[state.group] || state.group} ／ 来訪 ${state.visitId.slice(0, 8)}`
    : '来訪未作成';
  $('selected').textContent = state
    ? `${phaseNames[state.phase] || state.phase} ／ ${taskNames[state.task] || state.task} ／ ${state.repetition}回目`
    : '課題未登録';
  $('record-state').textContent = state
    ? `${state.status}${state.trialId ? ' ／ ' + state.trialId.slice(0, 8) : ''}`
    : '接続待ち';
  const draftTask =
    state &&
    ($('phase').value !== state.phase ||
      $('task').value !== state.task ||
      Number($('repetition').value) !== state.repetition);
  const draftGroup = state && ($('group').value || 'unallocated') !== state.group;
  const startReason = !view.connected
    ? 'ゴーグルを接続してください。'
    : busy
      ? '操作の反映を待っています。'
      : state?.transferring
        ? '記録をPCへコピーしています。'
        : preparing
          ? '準備チェックを終了してください。'
          : !state?.visitId
            ? '研究IDを入力し、来訪を作成してください。'
            : $('participant').value.trim() !== state.participantId
              ? '研究IDの変更は新しい来訪で登録してください。'
              : draftTask
                ? manualOverride
                  ? '課題の変更を登録してください。'
                  : '手順の課題を登録しています…'
                : draftGroup
                  ? '群の変更を登録してください。'
                  : state.phase === 'Training' && state.group === 'unallocated'
                    ? '練習前に群を登録してください。'
                    : !state?.calibrationReady
                      ? '準備・チェックで割当と校正を行ってください。'
                      : !state?.presentationReady
                        ? 'ゴーグルの追跡と表示を確認してください。'
                        : state?.phase === 'Training' &&
                            state?.group === 'Visual' &&
                            !state?.displayAligned
                          ? '準備・チェックの手順へ戻って表示位置を合わせてください。'
                          : '';
  $('record-start').disabled = !!startReason || active;
  $('start-disabled').textContent = active ? '' : startReason;
  $('cue').disabled =
    !usable ||
    !active ||
    orphanedTrial ||
    state?.phase === 'Training' ||
    ['preparing', 'running'].includes(clock.state) ||
    clock.hasResultFor(state?.trialId);
  $('time-stop').disabled = clock.tick() !== 'running';
  $('record-end').disabled = !usable || !active || orphanedTrial;
  if (active && state?.trialId && state.trialId !== guardTrialId) {
    guardTrialId = state.trialId;
    guardSince = performance.now();
  }
  const guardLeft = active ? Math.ceil(30 - (performance.now() - guardSince) / 1000) : 0;
  $('training-end').disabled =
    !usable || !active || state?.phase !== 'Training' || state?.trainingEnded || guardLeft > 0;
  $('training-end').textContent =
    guardLeft > 0 && active && state?.phase === 'Training' && !state?.trainingEnded
      ? `練習終了・FB停止（あと${guardLeft}秒）`
      : '練習終了・FB停止';
  $('training-resume').disabled =
    !usable || !active || state?.phase !== 'Training' || !state?.trainingEnded;
  $('abort').disabled = !view.connected || !active;
  for (const id of [
    'create',
    'apply-group',
    'apply-selection',
    'set-input',
    'set-volume',
    'capture',
    'reset-calibration',
    'export',
    'export-usb',
  ])
    $(id).disabled = !usable || active || preparing;
  for (const id of ['participant', 'group', 'phase', 'task', 'repetition', 'input-kind', 'volume'])
    $(id).disabled = active;
  $('health').textContent = state
    ? `入力：${state.sourceKind?.startsWith('synthetic') ? '合成' : '実測'} ／ 校正：${state.calibrationReady ? '有効' : '未完了'} ／ ゴーグル：${state.presentationReady ? '準備済み' : '未準備'}`
    : '機器情報を待っています。';
  $('align-display').disabled = !usable || state?.canAlignDisplay !== true;
  $('align-state').textContent = state?.displayAligned
    ? '設定済み・停止中に何度でも合わせ直せます。'
    : '着座して正面を向き、表示位置を合わせます。';
  $('align-reason').textContent = !view.connected
    ? 'ゴーグルを接続してください。'
    : busy
      ? '操作の反映を待っています。'
      : typeof state?.canAlignDisplay !== 'boolean'
        ? 'APKとPCを同じ版に更新してください。'
        : state?.displayAlignmentReason || '';
  const exampleUnavailable =
    !Number.isFinite(state?.feedbackRangeRps) || state.feedbackRangeRps <= 0;
  const exampleReason = !view.connected
    ? '見本を出すには、ゴーグルを接続してください。'
    : busy
      ? '操作の反映を待っています。終わるまで見本を出せません。'
      : state?.transferring
        ? '記録をPCへコピーしています。終わるまで見本を出せません。'
        : active
          ? '試行の記録中は見本を出せません。記録を終了してから行ってください。'
          : preparing
            ? '準備チェック中は見本を出せません。準備チェックを終了してから行ってください。'
            : !state?.presentationReady
              ? 'ゴーグルの追跡と表示を確認してください。準備が終わるまで見本を出せません。'
              : exampleUnavailable
                ? '見本の強さを取得できません。APKとPCを同じ版に更新してください。'
                : '';
  for (const b of $('examples').querySelectorAll('button')) {
    const visualNotAligned = b.dataset.modality === 'Visual' && !state?.displayAligned;
    b.disabled = !!exampleReason || visualNotAligned;
    b.title = b.disabled
      ? visualNotAligned && !exampleReason
        ? '表示位置合わせが終わるまで押せません。準備・チェックの手順へ戻って表示位置を合わせてください。'
        : exampleReason
      : '';
  }
  $('example-status').textContent = exampleReason
    ? exampleReason
    : !state?.displayAligned
      ? '音の見本は出せます。表示の見本は、表示位置合わせが終わるまで押せません。準備・チェックの手順へ戻って表示位置を合わせてください。'
      : '音と表示の見本を出せます。';
  $('example-range').textContent = exampleUnavailable
    ? '見本の強さを取得できません。APKとPCを同じ版に更新してください。'
    : `見本の速さは、提示できる上限 ${state.feedbackRangeRps} 回転/秒を基準に、片側だけのときはその50%、左右差のときは左80%・右30%です。`;
  $('eye-calibration').disabled = !usable || active;
  $('eye-state').textContent = state
    ? `表示位置：${state.displayAligned ? '設定済み' : '位置合わせが必要'} ／ 視線：${state.eyeStatus || '未確認'} ／ 眼球校正：${state.eyeCalibrationConfirmed ? '確認済み' : '未確認'}`
    : '接続待ち';
  $('eye-detail').textContent = JSON.stringify(
    { source: state?.eyeQuality?.source, reason: state?.eyeReason, quality: state?.eyeQuality },
    null,
    2,
  );
  $('health').textContent += state ? ` ／ 視線：${state.eyeStatus || '未確認'}` : '';
  $('calibration').textContent = state?.calibrationInstruction || '接続待ち';
  $('export-state').textContent = state?.exportStatus || '未回収';
  const cs = clock.tick(),
    training = state?.phase === 'Training';
  $('record-start').hidden = active;
  $('cue').hidden =
    !active ||
    training ||
    ['preparing', 'running'].includes(cs) ||
    clock.hasResultFor(state?.trialId);
  $('time-stop').hidden = !active || cs !== 'running';
  document.querySelector('.trial-fb').hidden = !active || !training;
  $('training-end').hidden = !active || !training || state?.trainingEnded;
  $('training-resume').hidden = !active || !training || !state?.trainingEnded;
  $('record-end').hidden = !active;
  $('abort').hidden = !active;
  $('next-action').textContent = !active
    ? '記録開始のあと、開始合図を出します。'
    : training
      ? state.trainingEnded
        ? 'FB停止済み。再開するか、安全停止後に記録を終了します。'
        : 'セットを数え、残りを伝えます。決めたセット数を終えたら練習終了でFBを止め、安全停止まで記録します。'
      : cs === 'preparing'
        ? '開始音を準備中です。'
        : cs === 'running'
          ? 'ゴールを見て計時終了、またはSpaceを押します。'
          : clock.hasResultFor(state?.trialId)
            ? '計時を保存しました。安全停止後に記録を終了します。'
            : '開始合図を押すと3秒後に計時を始めます。';
  if (orphanedTrial) {
    $('next-action').textContent =
      'このブラウザーでは時計を引き継げません。中止して新しい記録でやり直してください。';
    $('cue').hidden = true;
  }
  if (
    state?.timingState === 'Finished' &&
    state.trialId &&
    headsetTimingSavedTrial !== state.trialId
  ) {
    headsetTimingSavedTrial = state.trialId;
    clock.completedTrials.add(state.trialId);
    clock.reset();
    cancelAudio();
    saveEntry('timing', {
      trialId: state.trialId,
      state: 'stopped',
      seconds: state.timingSeconds,
      laps: state.timingLaps,
      startDistanceM: state.timingStartDistanceM,
      clock: 'headset chassis crossing of the start line after two laps',
      physicalAudioOnsetMeasured: false,
    })
      .then(() => message('ゴーグルでゴールを判定し、計時を保存しました。'))
      .catch((e) => message(e.message, true));
  }
  renderPreparation(usable, active, busy);
  renderFlow();
  $('devices').replaceChildren(
    ...(state?.devices || []).map((d) => {
      const e = document.createElement('div');
      e.textContent = `${d.valid ? '有効' : '欠測'}　${d.key}　${d.product || ''}`;
      return e;
    }),
  );
  $('setup-device-poses').replaceChildren(
    ...(state?.devices || []).map((d) => {
      const e = document.createElement('p');
      const n = (x) => (Number.isFinite(x) ? x.toFixed(2) : '—');
      e.textContent =
        d.key +
        (d.valid
          ? `　位置 ${n(d.x)}, ${n(d.y)}, ${n(d.z)} ／ 姿勢 ${n(d.rx)}, ${n(d.ry)}, ${n(d.rz)}`
          : '　欠測・位置姿勢なし');
      return e;
    }),
  );
  const bindingsKey = JSON.stringify([state?.devices?.map((d) => d.key), state?.bindings]);
  if ($('roles').dataset.key !== bindingsKey) {
    $('roles').dataset.key = bindingsKey;
    $('roles').replaceChildren(
      ...['左手首', '右手首', '左車輪', '右車輪', '車体'].map((name, i) => {
        const row = document.createElement('div');
        row.className = 'row';
        const label = document.createElement('label');
        label.textContent = name;
        const select = document.createElement('select');
        const blank = new Option('未割当（解除）', '');
        select.append(blank);
        for (const d of state?.devices || []) {
          const o = document.createElement('option');
          o.value = d.key;
          o.textContent = d.key + (d.valid ? ' ／ 追跡中' : ' ／ 欠測');
          select.append(o);
        }
        select.value = state?.bindings?.[i] || '';
        label.append(select);
        const b = document.createElement('button');
        b.textContent = '割り当て';
        b.onclick = safe(() => command('assignRole', select.value, i));
        row.append(label, b);
        return row;
      }),
    );
  }
  for (const b of $('roles').querySelectorAll('button'))
    b.disabled = !usable || active || preparing;
  $('archives').replaceChildren(
    ...view.archives.map((a) => {
      const link = document.createElement('a');
      link.href = '/api/archive/' + a.id;
      link.textContent = `${a.name} ／ SHA-256 ${a.sha256.slice(0, 16)}…`;
      return link;
    }),
  );
}

// ---- 実験の流れ（手順リスト） ----
// 課題の登録は手順から自動で行う。保存・通信の形式は従来どおり
// setSelection / start / finishTrial などの既存コマンドだけを使う。
const PACE =
  '安全な範囲で、無理のない速さで進んでください。止まっても、ゆっくりでも大丈夫です。線から外れてもそのまま続けてください。頭を大きく振らずに進んでください。';
const FE_SAY =
  '「開始音が鳴ったら、ゴーグルに表示される8の字の線に沿って2周してください。' +
  PACE +
  '途中で中央を通る時はゴールではありません。スタートの印に戻ってきて、2周目を終えて印を通過してから、その先でゆっくり止まってください。」';
const ST_SAY =
  '「開始音が鳴ったら、ゴーグルに表示される水色の線の中心に車いすの中心を合わせ続けて、コースを2周してください。' +
  PACE +
  '1周目にスタートの印の位置に戻ってきてもゴールではありません。2周目を終えて印を通過してから、その先でゆっくり止まってください。」';
const PRACTICE_INTRO =
  '「これから練習をします。8の字を6セット、短い休憩1分、線課題を6セット、長い休憩3分、8の字を6セット、短い休憩1分、線課題を6セット、長い休憩3分の順に行います。どちらも2周で1セットです。長い休憩ではゴーグルを外して、遠くを見て、水を飲んでください。' +
  PACE +
  '途中で一休みしたくなったら、止まって休んでください。再開するときは声をかけてください。吐き気やめまい、痛みがあれば、すぐに止まって伝えてください。」\n' +
  '「練習中、私は走っている間は声をかけません。声をかけないのは条件をそろえるためです。止まっているときに、残りのセット数だけをお伝えします。痛みや気分の悪さがあれば、いつでも止まって伝えてください。」\n' +
  '「練習中、音または棒が車輪の回る速さを表すことがあります。左は左車輪、右は右車輪です。前後どちらへ回しても、速いほど音が高く／縦の棒が上へ伸びます。目標値や正誤の指示ではありません。周囲の確認を優先してください。」';
const trial = (key, title, phase, task, repetition, say, note = '') => ({
  key,
  title,
  kind: 'trial',
  phase,
  task,
  repetition,
  say,
  note,
});
const practice = (key, title, task, block, target, unit) => ({
  key,
  title,
  kind: 'practice',
  phase: 'Training',
  task,
  repetition: block,
  target,
  unit,
});
const STEPS = [
  { key: 'setup', title: '準備・チェック', kind: 'setup', panel: 'panel-setup',
    note: '接続・登録・校正・表示位置・眼球校正を確認し、研究IDで来訪を作ります。' },
  trial('prep-fe', '共通習熟：8の字 1セット', 'Preparation', 'FigureEight', 1, FE_SAY,
    '追加FBなし。停止と方向転換もここで練習します。'),
  trial('prep-straight', '共通習熟：線課題 1セット', 'Preparation', 'Straight', 1, ST_SAY, '追加FBなし。'),
  trial('baseline-fe-1', '事前評価：8の字 1セット目', 'Baseline', 'FigureEight', 1, FE_SAY, '追加FBなし。'),
  trial('baseline-fe-2', '事前評価：8の字 2セット目', 'Baseline', 'FigureEight', 2, FE_SAY,
    '位置を戻し、原則30秒休んでから始めます。'),
  trial('baseline-straight-1', '事前評価：線課題 1セット目', 'Baseline', 'Straight', 1, ST_SAY, '追加FBなし。'),
  trial('baseline-straight-2', '事前評価：線課題 2セット目', 'Baseline', 'Straight', 2, ST_SAY,
    '位置を戻し、原則30秒休んでから始めます。'),
  { key: 'understanding', title: '音と表示の理解確認', kind: 'panel', panel: 'panel-understanding',
    note: '群を伝える前に行います。' },
  { key: 'group', title: '群の登録', kind: 'group', panel: 'panel-group',
    note: '割付表の群を登録します。練習の前に登録してください。' },
  practice('training-fe-1', '練習：8の字 前半（6セット）', 'FigureEight', 1, 6, 'セット'),
  { key: 'rest-1', title: '短い休憩 1分', kind: 'rest', panel: 'panel-timer', minutes: 1,
    note: '記録を終了してから休憩します。安全のための口頭確認のみ行います。吐き気、めまい、痛みの訴えがあれば中止します。',
    say: '「ここまでです。短い休憩を1分取ります。体調はどうですか。」' },
  practice('training-straight-1', '練習：線課題 前半（6セット）', 'Straight', 1, 6, 'セット'),
  { key: 'rest-2', title: '長い休憩 3分', kind: 'rest', panel: 'panel-timer', minutes: 3,
    note: '記録を終了してから休憩します。HMDを外し、遠くを見て、水を飲みます。安全のための口頭確認のみ行います。吐き気、めまい、痛みの訴えがあれば中止します。',
    say: '「ここまでです。長い休憩を3分取ります。ゴーグルを外して、遠くを見て、水を飲んでください。体調はどうですか。」' },
  practice('training-fe-2', '練習：8の字 後半（6セット）', 'FigureEight', 2, 6, 'セット'),
  { key: 'rest-3', title: '短い休憩 1分', kind: 'rest', panel: 'panel-timer', minutes: 1,
    note: '記録を終了してから休憩します。安全のための口頭確認のみ行います。吐き気、めまい、痛みの訴えがあれば中止します。',
    say: '「ここまでです。短い休憩を1分取ります。体調はどうですか。」' },
  practice('training-straight-2', '練習：線課題 後半（6セット）', 'Straight', 2, 6, 'セット'),
  { key: 'rest-4', title: '長い休憩 3分（直後評価の前）', kind: 'rest', panel: 'panel-timer', minutes: 3,
    note: '記録を終了してから休憩します。HMDを外し、遠くを見て、水を飲みます。安全のための口頭確認のみ行います。吐き気、めまい、痛みの訴えがあれば中止します。',
    say: '「ここまでです。長い休憩を3分取ります。ゴーグルを外して、遠くを見て、水を飲んでください。体調はどうですか。」' },
  trial('immediate-fe-1', '直後評価：8の字 1セット目', 'ImmediateAssessment', 'FigureEight', 1, FE_SAY, '追加FBなし。'),
  trial('immediate-fe-2', '直後評価：8の字 2セット目', 'ImmediateAssessment', 'FigureEight', 2, FE_SAY,
    '位置を戻し、原則30秒休んでから始めます。'),
  trial('immediate-straight-1', '直後評価：線課題 1セット目', 'ImmediateAssessment', 'Straight', 1, ST_SAY, '追加FBなし。'),
  trial('immediate-straight-2', '直後評価：線課題 2セット目', 'ImmediateAssessment', 'Straight', 2, ST_SAY,
    '位置を戻し、原則30秒休んでから始めます。'),
  { key: 'questionnaire', title: '質問紙', kind: 'panel', panel: 'panel-questionnaire',
    note: '練習中の負担とVR酔いを聞きます。' },
  { key: 'records', title: '保存・回収確認', kind: 'panel', panel: 'panel-records',
    note: '回収結果を確認して終わります。' },
];
// 左メニューの大きな区分。右側には現在の区分の手順だけを並べる。
const SECTIONS = [
  { key: 'setup', title: '準備・チェック' },
  { key: 'experiment', title: '実験' },
  { key: 'answer', title: '回答' },
  { key: 'records', title: '記録' },
];
function sectionOf(step) {
  if (step.key === 'setup') return 'setup';
  if (step.key === 'questionnaire') return 'answer';
  if (step.key === 'records') return 'records';
  return 'experiment';
}
let stepIndex = 0;
let manualOverride = false;
let autoKey = '';
let autoAt = 0;
let flowVisitId = '';
// 周回数・一休みは手順ごとに数える。保存済みの値は二重に保存しない。
const laps = {};
for (const step of STEPS)
  if (step.kind === 'practice')
    laps[step.key] = { done: 0, breaks: 0, breakSeconds: 0, breakSince: 0, saved: '' };
function persistFlow() {
  try {
    localStorage.setItem(
      'wheelchair-flow',
      JSON.stringify({
        visitId: flowVisitId,
        stepIndex,
        laps: Object.fromEntries(
          Object.entries(laps).map(([k, v]) => [
            k,
            { done: v.done, breaks: v.breaks, breakSeconds: v.breakSeconds, saved: v.saved },
          ]),
        ),
      }),
    );
  } catch {}
}
function restoreFlow() {
  try {
    const saved = JSON.parse(localStorage.getItem('wheelchair-flow') || 'null');
    if (!saved) return;
    flowVisitId = saved.visitId || '';
    if (Number.isInteger(saved.stepIndex))
      stepIndex = Math.min(Math.max(saved.stepIndex, 0), STEPS.length - 1);
    for (const [k, v] of Object.entries(saved.laps || {}))
      if (laps[k]) Object.assign(laps[k], v, { breakSince: 0 });
  } catch {}
}
function resetFlow(visitId) {
  flowVisitId = visitId;
  stepIndex = 0;
  manualOverride = false;
  for (const v of Object.values(laps))
    Object.assign(v, { done: 0, breaks: 0, breakSeconds: 0, breakSince: 0, saved: '' });
  persistFlow();
}
const stepEls = [];
const sectionEls = [];
function buildFlow() {
  const nav = $('section-nav');
  SECTIONS.forEach((section, i) => {
    const button = document.createElement('button');
    button.type = 'button';
    button.dataset.sectionKey = section.key;
    const num = document.createElement('span');
    num.textContent = String(i + 1);
    const label = document.createElement('span');
    label.className = 'section-label';
    label.textContent = section.title;
    const mark = document.createElement('span');
    mark.className = 'section-mark';
    button.append(num, label, mark);
    // 区分を押すと、その区分の先頭の手順へ移る。順序は強制しない。
    button.onclick = () => {
      const first = STEPS.findIndex((s) => sectionOf(s) === section.key);
      if (first >= 0) goToStep(first);
    };
    nav.append(button);
    sectionEls.push({ button, mark });
  });
  const note = document.createElement('p');
  note.textContent = '区分や手順名を押せば、飛ばす・戻る・やり直すことができます。';
  nav.append(note);
  const flow = $('flow');
  STEPS.forEach((step, i) => {
    const li = document.createElement('li');
    li.className = 'step';
    li.dataset.stepKey = step.key;
    const head = document.createElement('button');
    head.className = 'step-head';
    head.type = 'button';
    const num = document.createElement('span');
    num.className = 'step-num';
    num.textContent = String(i + 1);
    const title = document.createElement('span');
    title.className = 'step-title';
    title.textContent = step.title;
    const mark = document.createElement('span');
    mark.className = 'step-mark';
    head.append(num, title, mark);
    head.onclick = () => goToStep(i);
    const body = document.createElement('div');
    body.className = 'step-body';
    if (step.note) {
      const note = document.createElement('p');
      note.className = 'hint';
      note.textContent = step.note;
      body.append(note);
    }
    if (step.key === 'training-fe-1') {
      const intro = document.createElement('p');
      intro.className = 'read-aloud';
      intro.textContent = PRACTICE_INTRO;
      body.append(intro);
    }
    if (step.say) {
      const say = document.createElement('p');
      say.className = 'read-aloud';
      say.textContent = '読み上げ：' + step.say;
      body.append(say);
    }
    if (step.kind === 'practice') body.append(buildLapCounter(step));
    const slot = document.createElement('div');
    slot.className = 'step-slot';
    body.append(slot);
    const nav = document.createElement('div');
    nav.className = 'step-nav';
    const back = document.createElement('button');
    back.textContent = '← 戻る';
    back.className = 'step-back';
    back.onclick = () => goToStep(stepIndex - 1);
    const why = document.createElement('span');
    why.className = 'hint step-why';
    const next = document.createElement('button');
    next.textContent = i === STEPS.length - 1 ? '最後の手順です' : '次へ →';
    next.className = 'primary step-next';
    next.onclick = () => safe(advanceStep)();
    nav.append(back, why, next);
    body.append(nav);
    li.append(head, body);
    flow.append(li);
    stepEls.push({ li, head, mark, body, slot, back, next, why });
  });
}
function buildLapCounter(step) {
  const wrap = document.createElement('div');
  wrap.className = 'lap-counter';
  const remaining = document.createElement('output');
  remaining.className = 'lap-remaining';
  const detail = document.createElement('p');
  detail.className = 'hint lap-detail';
  const row = document.createElement('div');
  row.className = 'row';
  const plus = document.createElement('button');
  plus.className = 'primary lap-plus';
  plus.textContent =
    '1セット終わった＋1';
  plus.onclick = () => {
    const v = laps[step.key];
    if (v.done < step.target) v.done += 1;
    persistFlow();
    renderFlow();
  };
  const minus = document.createElement('button');
  minus.textContent = '−1（数え間違い）';
  minus.onclick = () => {
    const v = laps[step.key];
    if (v.done > 0) v.done -= 1;
    persistFlow();
    renderFlow();
  };
  const rest = document.createElement('button');
  rest.className = 'lap-break';
  rest.textContent = '一休み開始';
  rest.onclick = () => {
    const v = laps[step.key];
    if (v.breakSince) {
      v.breakSeconds += Math.round((performance.now() - v.breakSince) / 1000);
      v.breakSince = 0;
    } else {
      v.breaks += 1;
      v.breakSince = performance.now();
    }
    persistFlow();
    renderFlow();
  };
  const reset = document.createElement('button');
  reset.className = 'text-button';
  reset.textContent = '数え直す（0に戻す）';
  reset.onclick = () => {
    Object.assign(laps[step.key], {
      done: 0,
      breaks: 0,
      breakSeconds: 0,
      breakSince: 0,
      saved: '',
    });
    persistFlow();
    renderFlow();
  };
  row.append(plus, minus, rest, reset);
  const phrases = document.createElement('p');
  phrases.className = 'read-aloud lap-phrases';
  wrap.append(remaining, detail, row, phrases);
  step.lapEls = { remaining, detail, rest, phrases };
  return wrap;
}
function lapSnapshot(step) {
  const v = laps[step.key];
  const breakSeconds =
    v.breakSeconds + (v.breakSince ? Math.round((performance.now() - v.breakSince) / 1000) : 0);
  return { done: v.done, breaks: v.breaks, breakSeconds };
}
async function saveLaps(step) {
  if (step.kind !== 'practice' || !state?.visitId) return;
  const snap = lapSnapshot(step);
  const signature = JSON.stringify(snap);
  if (laps[step.key].saved === signature) return;
  await saveEntry('practice_laps', {
    phase: 'Training',
    task: step.task,
    block: step.repetition,
    target: step.target,
    unit: step.unit,
    completed: snap.done,
    breaks: snap.breaks,
    breakSeconds: snap.breakSeconds,
  });
  laps[step.key].saved = signature;
  persistFlow();
}
async function advanceStep() {
  await saveLaps(STEPS[stepIndex]);
  goToStep(stepIndex + 1);
}
function goToStep(index) {
  if (index < 0 || index >= STEPS.length || index === stepIndex) return;
  stepIndex = index;
  manualOverride = false;
  autoKey = '';
  message('');
  persistFlow();
  renderFlow();
  stepEls[stepIndex].li.scrollIntoView({ block: 'start', behavior: 'smooth' });
}
function currentStep() {
  return STEPS[stepIndex];
}
// 手順に合わせて課題を自動登録する。手動変更中・記録中・反映待ちは触らない。
function autoRegister() {
  const step = currentStep();
  if (!step.phase || manualOverride || !state?.visitId || state.running) return;
  if (pendingId || view?.pending || state.transferring || state.preparation?.active) return;
  if (state.phase === step.phase && state.task === step.task && state.repetition === step.repetition) {
    // 既に登録済みでも、選択欄が古いまま残らないように手順へ揃える。
    $('phase').value = step.phase;
    $('task').value = step.task;
    $('repetition').value = step.repetition;
    return;
  }
  const key = [state.visitId, step.key, state.phase, state.task, state.repetition].join('|');
  if (key === autoKey && performance.now() - autoAt < 3000) return;
  autoKey = key;
  autoAt = performance.now();
  $('phase').value = step.phase;
  $('task').value = step.task;
  $('repetition').value = step.repetition;
  const phase = phases.indexOf(step.phase);
  const task = tasks.indexOf(step.task);
  safe(() =>
    command('setSelection', JSON.stringify({ phase, task, repetition: step.repetition })),
  )();
}
function renderFlow() {
  const step = currentStep();
  const section = sectionOf(step);
  const sectionTitle = SECTIONS.find((s) => s.key === section).title;
  $('flow-progress').textContent =
    `${sectionTitle} ／ 手順 ${stepIndex + 1} / ${STEPS.length}：${step.title}`;
  SECTIONS.forEach((s, i) => {
    const el = sectionEls[i];
    const selected = s.key === section;
    el.button.classList.toggle('selected', selected);
    if (selected) el.button.setAttribute('aria-current', 'true');
    else el.button.removeAttribute('aria-current');
    const indexes = STEPS.map((step, index) => index).filter(
      (index) => sectionOf(STEPS[index]) === s.key,
    );
    const done = indexes.filter((index) => index < stepIndex).length;
    el.mark.textContent = selected
      ? '今ここ'
      : done === indexes.length
        ? '済'
        : done > 0
          ? `${done}/${indexes.length}`
          : '';
  });
  STEPS.forEach((s, i) => {
    const el = stepEls[i];
    el.li.hidden = sectionOf(s) !== section;
    el.li.classList.toggle('current', i === stepIndex);
    el.li.classList.toggle('done', i < stepIndex);
    el.body.hidden = i !== stepIndex;
    el.mark.textContent = i < stepIndex ? '済' : i === stepIndex ? '今ここ' : '';
  });
  // 操作パネルは現在の手順の中へ移す。
  const panelId =
    step.kind === 'trial' || step.kind === 'practice' ? 'panel-trial' : step.panel;
  if (panelId && $(panelId).parentElement !== stepEls[stepIndex].slot)
    stepEls[stepIndex].slot.append($(panelId));
  const el = stepEls[stepIndex];
  el.back.disabled = stepIndex === 0;
  // 順序は強制しない。飛ばす・戻る・やり直す操作をいつでもできるようにし、
  // 注意が必要な場合だけ理由を表示する。
  const groupUnregistered =
    step.kind === 'group' &&
    (!state?.visitId ||
      state.group === 'unallocated' ||
      ($('group').value || 'unallocated') !== state.group);
  el.next.disabled = stepIndex === STEPS.length - 1;
  el.why.textContent = state?.running
    ? '記録中です。移っても記録は続きます。'
    : groupUnregistered
      ? '群が未登録です（進むことはできます）。'
      : '';
  if (step.kind === 'group')
    $('group-state').textContent = state?.visitId
      ? `現在の群：${groupNames[state.group] || state.group}`
      : '先に準備・チェックで来訪を作成してください。';
  for (const s of STEPS) {
    if (s.kind !== 'practice' || !s.lapEls) continue;
    const v = laps[s.key];
    const left = Math.max(0, s.target - v.done);
    s.lapEls.remaining.textContent =
      left > 0 ? `あと ${left} ${s.unit}` : `完了（${s.target} ${s.unit}）`;
    const snap = lapSnapshot(s);
    s.lapEls.detail.textContent =
      `${v.done} / ${s.target} ${s.unit} 終わり` +
      (snap.breaks ? ` ／ 一休み ${snap.breaks} 回・約 ${snap.breakSeconds} 秒` : '') +
      (v.saved === JSON.stringify(snap) && state?.visitId ? ' ／ 周回数を保存済み' : '');
    s.lapEls.rest.textContent = v.breakSince ? '一休み終了・再開' : '一休み開始';
    s.lapEls.phrases.textContent =
      left > 0
        ? `止まっているときだけ伝えます：「あと${left}${s.unit}です。」一休み：「一休みして大丈夫です。再開するときは声をかけてください。」再開：「残りはあと${left}${s.unit}です。準備ができたら始めてください。」`
        : '決めた回数を終えました。安全に止まったら「練習終了・FB停止」を押し、記録を終了して「次へ」。';
  }
  autoRegister();
}

function renderPreparation(usable, active, busy) {
  const p = state?.preparation;
  const entries = p?.entries || [];
  const entriesKey = JSON.stringify(entries.map((e) => [e.id, e.label]));
  if ($('preparation-entries').dataset.key !== entriesKey) {
    $('preparation-entries').dataset.key = entriesKey;
    $('preparation-entries').replaceChildren(
      ...entries.map((entry) => {
        const item = document.createElement('div');
        const button = document.createElement('button');
        button.textContent = entry.label;
        button.onclick = safe(() => command('prep.' + entry.id));
        const reason = document.createElement('p');
        reason.className = 'hint';
        item.append(button, reason);
        return item;
      }),
    );
  }
  for (const [i, item] of [...$('preparation-entries').children].entries()) {
    const entry = entries[i];
    const reason = !view.connected
      ? 'ゴーグルを接続してください。'
      : active
        ? '研究試行の記録中です。'
        : state?.transferring
          ? 'コピーの完了をお待ちください。'
          : busy
            ? '操作を反映中です。'
            : !state?.presentationReady
              ? 'ゴーグルの追跡と表示を確認してください。'
              : entry?.reason || '';
    item.querySelector('button').disabled =
      !usable || active || !state?.presentationReady || entry?.enabled === false;
    item
      .querySelector('button')
      .classList.toggle(
        'selected',
        entry?.id === (p?.mode === 'registration' ? 'register' : p?.mode),
      );
    item.querySelector('p').textContent = reason;
  }
  $('guide-title').textContent = p?.title || 'ゴーグルの接続を待っています';
  $('guide-instruction').textContent =
    p?.stage === 'Free'
      ? 'FBを確かめながら自由に走れます。'
      : p?.instruction || '接続後に案内付きチェックを始められます。';
  $('guide-detail').textContent =
    p?.stage === 'Free'
      ? '終了でFBを止めます。データは保存しません。'
      : p
        ? p.detail || ''
        : 'ゴーグル単体でも準備・チェックを行えます。';
  $('guide-step').textContent =
    {
      registration: 'トラッカー登録',
      motion: '動作確認',
      feedback: 'FB検査',
      free: '自由走行・保存なし',
    }[p?.mode] || '準備機能を選択';
  $('guide-running').textContent = busy
    ? '変更を反映中…'
    : p?.canConfirmStopped
      ? '安全停止を待っています'
      : p?.stage === 'Free'
        ? '自由走行中'
        : p?.moving
          ? '動作を確認中'
          : p?.active
            ? 'チェック中'
            : '';
  $('prep-issue').hidden = !p?.problem;
  $('prep-issue').textContent = p?.problem || '';
  $('guide-disabled').textContent = !view.connected
    ? 'PCから操作する場合はゴーグルを接続してください。'
    : active
      ? '研究試行の記録中です。終了してから準備を変更してください。'
      : state?.transferring
        ? 'PCへのコピーが終わるまでお待ちください。'
        : '';
  const actions = p?.actions || [];
  const key = JSON.stringify(actions);
  if ($('guide-actions').dataset.key !== key) {
    $('guide-actions').dataset.key = key;
    $('guide-actions').replaceChildren(
      ...actions.map((a, i) => {
        const b = document.createElement('button');
        b.textContent = a.label;
        b.className = i === 0 ? 'primary' : '';
        b.onclick = safe(() => command('prep.' + a.id));
        return b;
      }),
    );
  }
  for (const [i, b] of [...$('guide-actions').children].entries())
    b.disabled = !usable || active || !state?.presentationReady || actions[i]?.enabled === false;
  const actionReasons = [...new Set(actions.map((a) => a.reason).filter(Boolean))];
  if (usable && actionReasons.length) $('guide-disabled').textContent = actionReasons.join(' ');
  $('prep-cancel').hidden = !p?.active;
  $('prep-cancel').disabled = !view.connected;
  $('prep-cancel').textContent = p?.mode === 'free' ? '自由走行を終了・FB停止' : 'チェックを中断';
  $('confirm-stopped').hidden = !p?.canConfirmStopped;
  $('confirm-stopped').disabled = !usable || active;
  $('free-state').hidden = p?.mode !== 'free';
  const rps = (v) => (Number.isFinite(v) ? v.toFixed(2) : '—');
  $('free-state').textContent =
    `自由走行・保存なし ／ ${groupNames[p?.freeGroup] || ''} ／ ` +
    (p?.stage === 'Free' && p?.speedValid
      ? `左 ${rps(p.leftRps)}、右 ${rps(p.rightRps)} 回転/秒`
      : p?.stage === 'Free'
        ? '追跡欠測・FB停止中'
        : '停止中・準備中') +
    (Number.isFinite(state?.feedbackRangeRps)
      ? ` ／ 提示上限 ${state.feedbackRangeRps} 回転/秒`
      : '');
  $('manual-selection').hidden = p?.stage !== 'Manual';
  const devicesKey = JSON.stringify(state?.devices?.map((d) => [d.key, d.valid]));
  if ($('manual-device').dataset.key !== devicesKey) {
    const old = $('manual-device').value;
    $('manual-device').dataset.key = devicesKey;
    $('manual-device').replaceChildren(
      new Option('目印の機器を選択', ''),
      ...(state?.devices || [])
        .filter((d) => d.valid)
        .map((d) => new Option(deviceLabel(d), d.key)),
    );
    $('manual-device').value = old;
  }
  $('manual-assign').disabled = !usable || active || !$('manual-device').value;
  $('role-status').replaceChildren(
    ...[2, 3, 4, 0, 1].map((i) => {
      const key = p?.proposedBindings?.[i] || state?.bindings?.[i],
        device = state?.devices?.find((d) => d.key === key),
        row = document.createElement('div');
      row.className = 'role-row' + (device?.valid ? ' ok' : '');
      const label = document.createElement('strong');
      label.textContent = ['左手首', '右手首', '左車輪', '右車輪', '車体'][i];
      const status = document.createElement('span');
      status.textContent = !key
        ? i < 2
          ? '追加・未割当'
          : '未割当'
        : device?.valid
          ? `${deviceLabel(device)}・${p?.stage === 'Candidate' ? '候補' : '追跡中'}`
          : '追跡待ち';
      row.append(label, status);
      return row;
    }),
  );
  const resultKey = JSON.stringify(p?.results || []);
  if ($('prep-results').dataset.key !== resultKey) {
    $('prep-results').dataset.key = resultKey;
    $('prep-results').replaceChildren(
      ...(p?.results?.length
        ? p.results
            .filter((item) => item.status !== 'not_in_scope')
            .map((item) => {
              const e = document.createElement('div');
              e.className = 'check-item ' + item.status;
              const name = document.createElement('strong');
              name.textContent = item.label;
              const status = document.createElement('span');
              status.textContent =
                {
                  confirmed: '確認済み',
                  attention: '要確認',
                  pending: '未実施',
                  not_tested: '未実施',
                }[item.status] || item.status;
              e.title = item.detail || '';
              e.append(name, status);
              if (item.id !== 'storage') {
                const button = document.createElement('button');
                button.textContent = '再確認';
                button.className = 'text-button recheck';
                button.onclick = safe(() => command('prep.recheck', item.id));
                e.append(button);
              }
              return e;
            })
        : [
            Object.assign(document.createElement('p'), {
              textContent: 'まだチェックを行っていません。',
            }),
          ]),
    );
  }
  for (const b of $('prep-results').querySelectorAll('button'))
    b.disabled = !usable || active || p?.active;
  const settingsKey = JSON.stringify(p?.settings || {});
  if ($('prep-settings').dataset.key !== settingsKey) {
    $('prep-settings').dataset.key = settingsKey;
    for (const key of Object.keys(settingLabels))
      $('setting-' + key).value = p?.settings?.[key] ?? '';
  }
  for (const input of $('prep-settings').querySelectorAll('input'))
    input.disabled = !usable || active || p?.active;
  $('save-prep-settings').disabled = $('reset-prep-settings').disabled =
    !usable || active || p?.active || !p?.settings;
  $('prep-diagnostics').textContent = JSON.stringify(
    {
      checkId: p?.checkId,
      scope: p?.scope,
      input: state?.sourceKind,
      technicalProblem: p?.technicalProblem,
      valid: p?.speedValid,
      leftRps: p?.leftRps,
      rightRps: p?.rightRps,
      results: p?.results,
    },
    null,
    2,
  );
}
$('manual-device').addEventListener('change', () => render());
let polling = false;
async function poll() {
  if (polling) return;
  polling = true;
  try {
    await api('heartbeat', {});
    view = await api('state');
    orphanedTrial = ownership.observe(view.state, view.result);
    if (pendingId && view.result?.id === pendingId) {
      message(view.result.ok ? '操作を反映しました。' : view.result.message, !view.result.ok);
      pendingId = '';
    }
    if (clock.state === 'running' || clock.state === 'preparing') {
      if (!view.connected || !view.state?.running)
        await endClock(true, 'hmd_or_connection_interrupted');
      else if (clock.trialId !== view.state.trialId) await endClock(true, 'trial_changed');
    }
    if (pendingId && performance.now() - pendingAt > 5000) {
      pendingId = '';
      message('操作の応答を確認できません。最新の状態を確認してから操作してください。');
    }
    render();
  } catch (e) {
    message('通信エラー：' + e.message);
    if (view) view.connected = false;
    if (['running', 'preparing'].includes(clock.state)) {
      try {
        await endClock(true, 'pc_server_connection_lost');
      } catch {}
    }
    render();
  } finally {
    polling = false;
  }
}
setInterval(() => {
  const cs = clock.tick();
  if (cs === 'running' && lastClockState === 'preparing')
    cueInfo.softwareCueReachedAtMs = performance.now();
  lastClockState = cs;
  $('stopwatch').textContent =
    cs === 'cancelled'
      ? '計時取消'
      : cs === 'preparing'
        ? `開始まで ${Math.max(0, (clock.startedAt - performance.now()) / 1000).toFixed(1)} s`
        : `${clock.elapsed().toFixed(1)} s`;
  $('time-stop').disabled = cs !== 'running';
  $('reminder').textContent = reminderEnd
    ? performance.now() >= reminderEnd
      ? `${reminderName}：目安時間です。終了は手動で操作してください。`
      : `${reminderName} ${Math.ceil((reminderEnd - performance.now()) / 1000)} s`
    : '未開始';
}, 50);
restoreFlow();
buildFlow();
renderFlow();
await retryUnsaved();
await poll();
setInterval(poll, 500);
