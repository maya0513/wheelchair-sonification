using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using WheelchairSonification.Core;

namespace WheelchairSonification.Runtime
{
    [Serializable]
    public sealed class OperatorCommand
    {
        public string id,
            visitId,
            action,
            value;
        public int revision;
        public double number;
        public bool flag;
    }

    [Serializable]
    public sealed class OperatorResult
    {
        public string id,
            message;
        public bool ok;
    }

    [Serializable]
    public sealed class DeviceSummary
    {
        public string key,
            product;
        public bool valid;
        public int runtimeDeviceId;
        public float x,
            y,
            z,
            rx,
            ry,
            rz;
    }

    [Serializable]
    public sealed class OperatorSnapshot
    {
        public int schema = 3,
            revision;
        public string visitId,
            participantId,
            trialId,
            group,
            sourceKind,
            phase,
            task,
            status,
            calibrationInstruction,
            exportStatus,
            error,
            presentationStatus;
        public int repetition;
        public bool running,
            calibrationReady,
            presentationReady,
            trainingEnded,
            transferring;
        public DeviceSummary[] devices;
        public string[] bindings;
        public PreparationSnapshot preparation;
        public bool displayAligned,
            canAlignDisplay,
            eyeCalibrationConfirmed;
        public string displayAlignmentReason;
        public double feedbackRangeRps;
        public string eyeStatus,
            eyeReason,
            timingState;
        public double timingSeconds,
            timingStartDistanceM;
        public int timingLaps;
        public EyeTrackingQuality eyeQuality;
    }

    public sealed class ResearchVisitHost : MonoBehaviour
    {
        public ResearchController Research { get; private set; }
        public PreparationWorkflow Preparation { get; private set; }
        public Func<string, IPoseSource> SourceFactory;
        public string RootOverride;
        public string VisitRoot =>
            RootOverride ?? Path.Combine(Application.persistentDataPath, "ResearchVisits");
        public string CheckRoot =>
            RootOverride == null
                ? Path.Combine(Application.persistentDataPath, "DeviceChecks")
                : Path.Combine(RootOverride, "DeviceChecks");
        public string ExportPath { get; private set; }
        public string ExportStatus { get; private set; } = "未回収";
        public string Error { get; private set; }
        public bool Transferring { get; private set; }
        public int Revision { get; private set; }
        public Action<StudyGroup, double, double> Present;
        public Func<bool> ExamplePresenting;
        public Action StopPresentation;
        public Action AlignDisplay,
            InvalidateDisplay;
        public IExportDestination UsbDestinationOverride;
        string visitId,
            participantId,
            exportTrialPath;
        bool groupAssigned,
            recoveryPaused;
        readonly List<string> pendingTrials = new List<string>();
        readonly HashSet<string> recoveredTrials = new HashSet<string>(StringComparer.Ordinal);
        double leaseUntil;
        OperatorResult lastResult;
        readonly Dictionary<string, OperatorResult> results =
            new Dictionary<string, OperatorResult>();

        public string DisplayAlignmentReason =>
            Research.Active ? "記録を終了してから表示位置を合わせてください。"
            : Transferring ? "記録のコピー完了をお待ちください。"
            : !Research.PresentationReady ? "ゴーグルの追跡と表示を確認してください。"
            : !Research.Wizard.Calibration.Complete
            || Research.Wizard.Calibration.BindingError(Research.Frame) != null
                ? "走行用3台の登録・追跡と校正を確認してください。"
            : Preparation.Moving ? "走行・動作確認を終了してから表示位置を合わせてください。"
            : Preparation.Presenting || ExamplePresenting?.Invoke() == true
                ? "見本の提示終了をお待ちください。"
            : !Preparation.TrackedStill ? "車いすを止めて、静止の確認をお待ちください。"
            : AlignDisplay == null ? "XR表示のあるアプリで操作してください。"
            : "";

        public void Initialize(ResearchController research)
        {
            Research = research;
            Research.TrialClosed += path =>
            {
                Preparation?.RequireStop();
                QueueTrial(path);
                Save();
            };
            Research.Interrupted += reason =>
            {
                Error = reason;
                Revision++;
                Save();
            };
            Preparation = new PreparationWorkflow(
                Research.Wizard,
                () => CheckRoot,
                () => Research.Source?.Kind ?? "none",
                value =>
                {
                    Research.Output.Volume = Research.Volume;
                    Research.Output.Apply(value);
                },
                () => Research.Output?.Stop()
            );
            Preparation.Changed += () =>
            {
                Revision++;
            };
            Research.CourseRecordProvider = () => Preparation.CourseRecord;
            Research.TimingEvent += _ =>
            {
                Revision++;
            };
            Preparation.Closed += QueueTrial;
        }

        public void ObserveOperator(bool connected, double leaseSeconds)
        {
            if (connected)
                leaseUntil =
                    Time.realtimeSinceStartupAsDouble + Math.Min(3, Math.Max(0, leaseSeconds));
        }

        void Update()
        {
            if (Research == null)
                return;
            if (Research.Active && Time.realtimeSinceStartupAsDouble >= leaseUntil)
                Suspend("operator_connection_lost");
            if (!Research.Active)
                Preparation.Tick(
                    Research.Frame,
                    Time.realtimeSinceStartupAsDouble,
                    Research.PresentationReady,
                    Research.Settings,
                    Research.Volume,
                    Research.DisplayReady?.Invoke() ?? true,
                    DisplayAlignmentReason
                );
        }

        public void Suspend(string reason)
        {
            StopPresentation?.Invoke();
            Research?.Interrupt(reason);
            Preparation?.Interrupt(reason);
            Error = reason;
        }

        public OperatorResult ExecuteLocal(string action, string value = "", int number = 0) =>
            Execute(
                new OperatorCommand
                {
                    id = Guid.NewGuid().ToString("N"),
                    visitId = visitId ?? "",
                    revision = Revision,
                    action = action,
                    value = value,
                    number = number,
                }
            );

        public void SetInput(string kind)
        {
            if (Research.Active || Transferring)
                throw new InvalidOperationException("停止してから入力を変更してください。");
            if (kind == "synthetic")
                Research.SetSource(new SyntheticPoseSource());
            else if (kind == "actual" && SourceFactory != null)
                Research.SetSource(SourceFactory(kind));
            else
                throw new InvalidOperationException("この環境では実測入力を開始できません。");
        }

        public OperatorResult Execute(OperatorCommand c)
        {
            if (c.id != null && results.TryGetValue(c.id, out var cached))
                return cached;
            var result = new OperatorResult { id = c.id };
            try
            {
                if (
                    (c.visitId != (visitId ?? "") || c.revision != Revision)
                    && c.action != "abort"
                    && c.action != "prep.cancel"
                )
                    throw new InvalidOperationException(
                        "画面が更新されました。最新の状態で選び直してください。"
                    );
                if (Transferring && c.action != "abort" && c.action != "prep.cancel")
                    throw new InvalidOperationException("転送結果を待ってください。");
                if (
                    Research.Active
                    && c.action != "finishTrial"
                    && c.action != "trainingEnd"
                    && c.action != "trainingResume"
                    && c.action != "startCue"
                    && c.action != "abort"
                )
                    throw new InvalidOperationException("記録中に設定は変更できません。");
                if (
                    Preparation.Active
                    && !c.action.StartsWith("prep.", StringComparison.Ordinal)
                    && c.action != "abort"
                    && c.action != "alignDisplay"
                    && c.action != "eyeCalibration"
                )
                    throw new InvalidOperationException(
                        "準備チェックを終了してから実験の操作をしてください。"
                    );
                if (c.action.StartsWith("prep.", StringComparison.Ordinal))
                {
                    if (c.action == "prep.alignDisplay")
                    {
                        string prepAlignmentReason = DisplayAlignmentReason;
                        if (prepAlignmentReason != "")
                            throw new InvalidOperationException(prepAlignmentReason);
                        AlignDisplay();
                        Error = null;
                        Revision++;
                        result.ok = true;
                        result.message = "表示位置を合わせました。";
                        Remember(result);
                        return result;
                    }
                    if (
                        c.action == "prep.next"
                        && Preparation.Stage == "VisualReady"
                        && Research.DisplayReady != null
                        && !Research.DisplayReady()
                    )
                        throw new InvalidOperationException(
                            "停止して正面を向き、表示位置を合わせてください。"
                        );
                    if (
                        (c.action == "prep.start" || c.action == "prep.recheck")
                        && !Research.PresentationReady
                    )
                        throw new InvalidOperationException(Research.PresentationStatus);
                    Error = null;
                    StopPresentation?.Invoke();
                    Preparation.Execute(c.action.Substring(5), c.value, (int)c.number);
                    Revision++;
                    result.ok = true;
                    result.message = "準備画面へ反映しました。";
                    Remember(result);
                    return result;
                }
                switch (c.action)
                {
                    case "createVisit":
                        if (Research.Active)
                            throw new InvalidOperationException("記録を閉じてください。");
                        if (
                            !System.Text.RegularExpressions.Regex.IsMatch(
                                c.value ?? "",
                                "\\A[A-Za-z0-9_-]{1,40}\\z"
                            )
                        )
                            throw new ArgumentException(
                                "実名を使わず英数字の研究IDを入力してください。"
                            );
                        if (Preparation.Selecting || Preparation.IsFreeSession)
                            Preparation.Execute("home");
                        visitId = Guid.NewGuid().ToString("N");
                        participantId = c.value;
                        Research.VisitId = visitId;
                        Research.ParticipantId = participantId;
                        groupAssigned = false;
                        Research.Group = StudyGroup.NoFeedback;
                        Research.EyeCalibrationConfirmed = false;
                        InvalidateDisplay?.Invoke();
                        break;
                    case "alignDisplay":
                        string alignmentReason = DisplayAlignmentReason;
                        if (alignmentReason != "")
                            throw new InvalidOperationException(alignmentReason);
                        AlignDisplay();
                        break;
                    case "eyeCalibration":
                        Research.EyeCalibrationConfirmed = c.value == "confirmed";
                        break;
                    case "setInput":
                        SetInput(c.value);
                        break;
                    case "setGroup":
                        if (
                            !Enum.TryParse(c.value, out StudyGroup parsedGroup)
                            || !Enum.IsDefined(typeof(StudyGroup), parsedGroup)
                        )
                            throw new ArgumentException("割付群を確認してください。");
                        Research.Group = parsedGroup;
                        groupAssigned = true;
                        break;
                    case "setSelection":
                        var selection = JsonUtility.FromJson<TrialSelection>(c.value);
                        if (
                            selection == null
                            || !Enum.IsDefined(typeof(StudyPhase), selection.phase)
                            || !Enum.IsDefined(typeof(StudyTask), selection.task)
                            || selection.repetition < 1
                            || selection.repetition > 99
                        )
                            throw new ArgumentException("時点・課題・反復を確認してください。");
                        Research.Selection = selection;
                        break;
                    case "start":
                        if (string.IsNullOrEmpty(visitId))
                            throw new InvalidOperationException("来訪を作成してください。");
                        if (Research.Selection.phase == StudyPhase.Training && !groupAssigned)
                            throw new InvalidOperationException(
                                "練習前に割付群を登録してください。"
                            );
                        Error = null;
                        StopPresentation?.Invoke();
                        if (Preparation.Selecting || Preparation.IsFreeSession)
                            Preparation.Execute("home");
                        Research.BeginTrial();
                        break;
                    case "finishTrial":
                        Research.EndTrial();
                        break;
                    case "trainingEnd":
                        Research.StopTraining();
                        break;
                    case "trainingResume":
                        Research.ResumeTraining();
                        break;
                    case "startCue":
                        Research.StartCue();
                        break;
                    case "abort":
                        Suspend(string.IsNullOrEmpty(c.value) ? "operator_abort" : c.value);
                        break;
                    case "assignRole":
                        if (
                            !double.IsFinite(c.number)
                            || c.number != Math.Floor(c.number)
                            || c.number < 0
                            || c.number > 4
                        )
                            throw new ArgumentException("役割を確認してください。");
                        if (string.IsNullOrEmpty(c.value))
                            Research.Wizard.Unbind((TrackerRole)(int)c.number);
                        else
                            Research.Wizard.Bind(
                                (TrackerRole)(int)c.number,
                                Research.Frame?.Find(c.value)
                            );
                        break;
                    case "calibrate":
                        Research.Wizard.Capture(Research.Frame);
                        break;
                    case "resetCalibration":
                        Research.Wizard.Reset();
                        break;
                    case "setVolume":
                        if (c.number < 0 || c.number > .3 || !double.IsFinite(c.number))
                            throw new ArgumentException("音量の範囲は0–0.3です。");
                        Research.Volume = (float)c.number;
                        break;
                    case "quick":
                        if (!Research.PresentationReady)
                            throw new InvalidOperationException(Research.PresentationStatus);
                        var parts = c.value.Split(':');
                        if (
                            parts.Length != 3
                            || !Enum.TryParse(parts[0], out StudyGroup group)
                            || !Enum.IsDefined(typeof(StudyGroup), group)
                            || !double.TryParse(
                                parts[1],
                                System.Globalization.NumberStyles.Float,
                                System.Globalization.CultureInfo.InvariantCulture,
                                out double exampleLeft
                            )
                            || !double.TryParse(
                                parts[2],
                                System.Globalization.NumberStyles.Float,
                                System.Globalization.CultureInfo.InvariantCulture,
                                out double exampleRight
                            )
                            || !double.IsFinite(exampleLeft)
                            || !double.IsFinite(exampleRight)
                        )
                            throw new ArgumentException("見本を選んでください。");
                        if (group == StudyGroup.Visual && Research.DisplayReady?.Invoke() == false)
                            throw new InvalidOperationException("表示位置を合わせてください。");
                        Present?.Invoke(group, exampleLeft, exampleRight);
                        break;
                    case "export":
                        FindUnrecoveredTrials();
                        recoveryPaused = false;
                        PrepareNextTransfer();
                        break;
                    case "exportUsb":
                        StartCoroutine(ExportUsb());
                        break;
                    default:
                        throw new ArgumentException("未対応の操作です。");
                }
                if (c.action != "abort")
                    Error = null;
                Revision++;
                bool saved = true;
                if (c.action != "abort" || !Preparation.IsFreeSession)
                    saved = Save();
                result.ok = saved;
                result.message = saved ? "反映しました。" : Error;
            }
            catch (Exception e)
            {
                result.ok = false;
                result.message = e.Message;
                Error = e.Message;
            }
            Remember(result);
            return result;
        }

        void Remember(OperatorResult result)
        {
            lastResult = result;
            if (results.Count >= 128)
                results.Remove(results.Keys.First());
            if (!string.IsNullOrEmpty(result.id))
                results[result.id] = result;
        }

        IEnumerator ExportUsb()
        {
            Transferring = true;
            ExportStatus = "Downloadへ書き出し中";
            string root = Research.SaveRoot,
                staging = Path.Combine(Application.persistentDataPath, "ExportStaging");
            IExportDestination destination = UsbDestinationOverride ?? new AndroidDownloadExport();
            // Android JNI attach/detach belongs to this worker, never to Unity's main thread.
            var task = Task.Run(() =>
            {
                string zip = SessionExporter.CreateResearchBundle(
                    root,
                    VisitRoot,
                    staging,
                    CheckRoot
                );
                return destination.Write(zip, Path.GetFileName(zip));
            });
            while (!task.IsCompleted)
                yield return null;
            Transferring = false;
            ExportStatus = task.IsFaulted
                ? "Download書き出し失敗・元記録保持：" + task.Exception.GetBaseException().Message
                : task.Result;
        }

        void FindUnrecoveredTrials()
        {
            if (Directory.Exists(Research.SaveRoot))
                foreach (
                    string path in Directory
                        .GetDirectories(Research.SaveRoot)
                        .Where(p => File.Exists(Path.Combine(p, "session.json")))
                        .OrderBy(Directory.GetCreationTimeUtc)
                )
                    if (!recoveredTrials.Contains(path) && !pendingTrials.Contains(path))
                        pendingTrials.Add(path);
            if (Directory.Exists(CheckRoot))
                foreach (
                    string path in Directory
                        .GetDirectories(CheckRoot)
                        .Where(p => File.Exists(Path.Combine(p, "report.json")))
                )
                    if (!recoveredTrials.Contains(path) && !pendingTrials.Contains(path))
                        pendingTrials.Add(path);
            if (pendingTrials.Count == 0)
                throw new InvalidOperationException(
                    "未回収の記録がありません。再起動後の再回収では既存のZIPと重複する場合があります。"
                );
        }

        void QueueTrial(string path)
        {
            if (path == null)
                throw new InvalidOperationException("回収する記録がありません。");
            if (!recoveredTrials.Contains(path) && !pendingTrials.Contains(path))
                pendingTrials.Add(path);
            PrepareNextTransfer();
        }

        void PrepareNextTransfer()
        {
            if (ExportPath != null || recoveryPaused || pendingTrials.Count == 0)
                return;
            try
            {
                exportTrialPath = pendingTrials[0];
                var staging = Path.Combine(Application.persistentDataPath, "ExportStaging");
                ExportPath = File.Exists(Path.Combine(exportTrialPath, "report.json"))
                    ? SessionExporter.CreateCheckArchive(exportTrialPath, staging)
                    : SessionExporter.CreateTrialArchive(exportTrialPath, staging);
                ExportStatus = "記録コピー待ち・未照合 " + pendingTrials.Count + "件";
            }
            catch (Exception e)
            {
                ExportPath = null;
                recoveryPaused = true;
                ExportStatus = "ZIP失敗・元データ保持：" + e.Message;
            }
        }

        public bool BeginTransfer()
        {
            if (Transferring || Research.Active || Preparation.Active)
                return false;
            Transferring = true;
            return true;
        }

        public void TransferFinished(bool ok, string message)
        {
            Transferring = false;
            if (ok && exportTrialPath != null)
            {
                recoveredTrials.Add(exportTrialPath);
                pendingTrials.Remove(exportTrialPath);
            }
            recoveryPaused = !ok;
            ExportStatus = ok
                ? "PCへコピー・SHA-256照合済み。元記録を保持。"
                : "転送失敗・未照合 " + pendingTrials.Count + "件。再回収できます：" + message;
            // Retry is explicit after a failed transfer; don't loop a failed upload every 500 ms.
            ExportPath = null;
            exportTrialPath = null;
            if (ok)
                PrepareNextTransfer();
        }

        bool Save()
        {
            if (string.IsNullOrEmpty(visitId))
                return true;
            try
            {
                FileStorage.EnsureReserve(VisitRoot);
                string file = Path.Combine(VisitRoot, visitId + ".json");
                File.WriteAllText(file + ".partial", JsonUtility.ToJson(Snapshot(), true));
                if (File.Exists(file))
                    File.Replace(file + ".partial", file, null);
                else
                    File.Move(file + ".partial", file);
                return true;
            }
            catch (Exception e)
            {
                Error = "visit_save_failure:" + e.Message;
                Research.Interrupt("visit_save_failure");
                return false;
            }
        }

        public OperatorSnapshot Snapshot() =>
            new OperatorSnapshot
            {
                revision = Revision,
                visitId = visitId ?? "",
                participantId = participantId ?? "",
                trialId = Research.TrialId ?? "",
                group = groupAssigned ? Research.Group.ToString() : "unallocated",
                sourceKind = Research.Source?.Kind ?? "none",
                phase = Research.Selection.phase.ToString(),
                task = Research.Selection.task.ToString(),
                repetition = Research.Selection.repetition,
                running = Research.Active,
                status = Research.Status,
                error = Error ?? "",
                trainingEnded = Research.TrainingEnded,
                timingState = Research.Timing.Current.ToString(),
                timingSeconds = Research.Timing.Seconds,
                timingLaps = Research.Timing.LapsCompleted,
                timingStartDistanceM = Research.Timing.StartDistanceM,
                calibrationReady =
                    Research.Wizard.Calibration.Complete
                    && Research.Wizard.Calibration.BindingError(Research.Frame) == null,
                calibrationInstruction = Research.Wizard.Instruction,
                presentationReady = Research.PresentationReady,
                presentationStatus = Research.PresentationStatus,
                exportStatus = ExportStatus,
                transferring = Transferring,
                displayAligned = Research.DisplayReady?.Invoke() ?? false,
                canAlignDisplay = DisplayAlignmentReason == "",
                displayAlignmentReason = DisplayAlignmentReason,
                feedbackRangeRps = Research.Settings.rangeRps,
                eyeStatus = Research.EyeStatus,
                eyeReason = Research.EyeReason,
                eyeQuality = Research.EyeQuality,
                eyeCalibrationConfirmed = Research.EyeCalibrationConfirmed,
                devices =
                    Research
                        .Frame?.poses.Select(p => new DeviceSummary
                        {
                            key = p.key,
                            product = p.product,
                            valid = p.valid,
                            runtimeDeviceId = p.runtimeDeviceId,
                            x = p.position.x,
                            y = p.position.y,
                            z = p.position.z,
                            rx = p.rotation.eulerAngles.x,
                            ry = p.rotation.eulerAngles.y,
                            rz = p.rotation.eulerAngles.z,
                        })
                        .ToArray() ?? Array.Empty<DeviceSummary>(),
                bindings = Research.Wizard.Calibration.roles.Select(r => r.key ?? "").ToArray(),
                preparation = Preparation.Snapshot(),
            };

        void OnDestroy()
        {
            Preparation?.Dispose();
        }
    }
}
