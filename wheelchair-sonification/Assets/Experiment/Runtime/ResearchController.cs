using System;
using System.IO;
using UnityEngine;
using WheelchairSonification.Core;

namespace WheelchairSonification.Runtime
{
    public sealed class ResearchController : MonoBehaviour
    {
        public UnityFeedbackOutput Output;
        public string RootOverride;
        public string SaveRoot =>
            RootOverride ?? Path.Combine(Application.persistentDataPath, "ResearchSessions");
        public CalibrationWizard Wizard { get; } = new CalibrationWizard();
        public PoseFrame Frame { get; private set; }
        public IPoseSource Source { get; private set; }
        public IEyeTrackingSource EyeSource = new UnavailableEyeTrackingSource();
        public Func<DisplayObservation> ObserveDisplay;
        public Func<CourseSetupRecord> CourseRecordProvider;
        public TrialTiming Timing { get; } = new TrialTiming();
        public event Action<string> TimingEvent;
        public Func<bool> DisplayReady;
        public bool EyeCalibrationConfirmed;
        public string EyeStatus { get; private set; } = "取得確認前";
        public string EyeReason { get; private set; } = "";
        public EyeTrackingQuality EyeQuality { get; private set; }
        public bool Active { get; private set; }
        public bool PresentationReady;
        public string PresentationStatus = "ゴーグルの準備を待っています。";
        public bool TrainingEnded { get; private set; }
        public string Status { get; private set; } = "停止中";
        public string TrialId { get; private set; }
        public TrialSelection Selection = new TrialSelection();
        public string ParticipantId,
            VisitId;
        public StudyGroup Group;
        public float Volume = .1f;
        public FeedbackSettings Settings = new FeedbackSettings();
        public event Action<string> TrialClosed;
        public event Action<string> Interrupted;
        ResearchSessionLog log;
        WheelSpeedEstimator estimator;
        SpeedFeedbackEngine feedback;
        double flushAt,
            previousTime;
        bool wasValid;

        public void SetSource(IPoseSource source)
        {
            if (Active)
                throw new InvalidOperationException("記録中は入力を変更できません。");
            Source?.Dispose();
            Source = source;
            Wizard.Reset();
            if (source is SyntheticPoseSource)
                Wizard.UseSynthetic(SyntheticPoseSource.Calibration());
        }

        public string BeginTrial()
        {
            if (Active)
                throw new InvalidOperationException("既に記録中です。");
            if (!PresentationReady || Source == null || !Wizard.Calibration.Complete)
                throw new InvalidOperationException("提示・入力・校正の準備を確認してください。");
            if (Selection.task == StudyTask.None || Selection.phase == StudyPhase.Rest)
                throw new InvalidOperationException("記録する時点・課題を選択してください。");
            if (
                Group == StudyGroup.Visual
                && Selection.FeedbackAllowed
                && DisplayReady != null
                && !DisplayReady()
            )
                throw new InvalidOperationException(
                    "停止して正面を向き、表示位置を合わせてください。"
                );
            var frame = Source.Read(Time.realtimeSinceStartupAsDouble);
            var bindingError = Wizard.Calibration.BindingError(frame);
            if (bindingError != null)
                throw new InvalidOperationException(bindingError);
            TrialId = Guid.NewGuid().ToString("N");
            var settings = new ResearchSessionSettings
            {
                participant_id = ParticipantId,
                study_protocol = ResearchSessionSettings.StudyProtocol,
                visit_id = VisitId,
                trial_id = TrialId,
                phase = Selection.phase.ToString(),
                task = Selection.task.ToString(),
                repetition = Selection.repetition,
                group = Group.ToString(),
                input_source = Source.Kind,
                feedback = Settings,
                digital_volume = Volume,
                created_utc = DateTime.UtcNow.ToString("O"),
                application_version = Application.version,
                unity_version = Application.unityVersion,
                source_commit =
                    Resources.Load<TextAsset>("BuildIdentity")?.text ?? "development_worktree",
            };
            log = new ResearchSessionLog(
                SaveRoot,
                settings,
                Wizard.Calibration,
                EyeSource.Kind,
                EyeCalibrationConfirmed
            );
            try
            {
                EyeQuality = log.EyeLog.Quality;
                estimator = new WheelSpeedEstimator(
                    Wizard.Calibration,
                    Settings.maximumGapSeconds
                );
                feedback = new SpeedFeedbackEngine(Settings);
                Output.Volume = Volume;
                Output.FadeSeconds = Settings.fadeSeconds;
                Active = true;
                TrainingEnded = false;
                Timing.Reset();
                wasValid = true;
                previousTime = Time.realtimeSinceStartupAsDouble;
                flushAt = previousTime + .5;
                log.Event(previousTime, "record_started");
            }
            catch
            {
                Active = false;
                log.Dispose();
                log = null;
                throw;
            }
            Status = "記録中";
            return TrialId;
        }

        void Update() => Tick(Time.realtimeSinceStartupAsDouble);

        void LateUpdate() => CaptureObservation(Time.realtimeSinceStartupAsDouble, Time.frameCount);

        public void CaptureObservation(double time, int frameNumber)
        {
            if (!Active && Selection.phase == StudyPhase.Rest)
            {
                EyeStatus = "休憩中";
                EyeReason = "rest_not_sampled";
                return;
            }
            EyeTrackingFrame eyes;
            try
            {
                eyes =
                    EyeSource.Read(time, frameNumber)
                    ?? new EyeTrackingFrame { reason = "eye_source_empty" };
            }
            catch (Exception)
            {
                eyes = new EyeTrackingFrame { reason = "eye_source_exception" };
            }
            eyes.time = time;
            eyes.frame = frameNumber;
            eyes.Sanitize();
            EyeStatus = eyes.Status;
            EyeReason = eyes.reason ?? "";
            if (!Active)
                return;
            try
            {
                log.EyeLog.Write(eyes, ObserveDisplay?.Invoke() ?? new DisplayObservation());
            }
            catch (Exception e)
            {
                Interrupt("observation_save_failure:" + e.Message);
            }
        }

        public void Tick(double time)
        {
            if (Source == null)
                return;
            try
            {
                Frame = Source.Read(time);
                if (Frame == null)
                {
                    if (Active)
                        Interrupt("pose_source_ended");
                    return;
                }
                foreach (
                    var role in new[]
                    {
                        TrackerRole.LeftWheel,
                        TrackerRole.RightWheel,
                        TrackerRole.Chassis,
                    }
                )
                {
                    var binding = Wizard.Calibration.roles[(int)role];
                    var pose = Frame.Find(binding.key);
                    if (
                        pose != null
                        && pose.runtimeDeviceId != binding.runtimeDeviceId
                        && !string.IsNullOrEmpty(binding.key)
                    )
                        Wizard.Calibration.Invalidate("critical_device_reconnected");
                }
                Wizard.Observe(Frame);
                if (!Active)
                    return;
                log.Poses(Frame, Wizard.Calibration);
                UpdateTiming(time);
                var sample = estimator.Update(Frame);
                var value = feedback.Update(
                    Frame.time,
                    sample.leftRps,
                    sample.rightRps,
                    sample.valid,
                    Group,
                    Selection.FeedbackAllowed && !TrainingEnded
                );
                if (wasValid != sample.valid)
                    log.Event(
                        time,
                        sample.valid ? "critical_tracking_recovered" : "critical_tracking_missing",
                        sample.reason
                    );
                wasValid = sample.valid;
                Output.Apply(value);
                log.Speed(Frame.time, sample, value);
                log.Diagnostic(time, time - previousTime);
                previousTime = time;
                if (time >= flushAt)
                {
                    FileStorage.EnsureReserve(SaveRoot);
                    log.Flush();
                    flushAt = time + FeedbackProtocol.FlushIntervalSeconds;
                }
            }
            catch (Exception e)
            {
                Frame = null;
                Interrupt("storage_or_input_failure:" + e.Message);
            }
        }

        // Headset-side start cue and goal detection. The operator
        // starts the recording and asks for the cue; the countdown is
        // shown and sounded in the headset, and the goal is the
        // chassis crossing the start line after two laps. Manual
        // console timing remains available as a fallback.
        public void StartCue()
        {
            if (!Active || Selection.phase == StudyPhase.Training)
                throw new InvalidOperationException(
                    "評価の記録開始後に合図を出してください。"
                );
            var record = CourseRecordProvider?.Invoke();
            if (record == null)
                throw new InvalidOperationException(
                    "コース設定がこの起動で完了していません。"
                );
            var field = ChassisFieldPosition(record);
            if (field == null)
                throw new InvalidOperationException(
                    "車体トラッカーが見えていません。"
                );
            Timing.StartCountdown(
                Time.realtimeSinceStartupAsDouble,
                Selection.task,
                field.Value
            );
            log.Event(
                Time.realtimeSinceStartupAsDouble,
                "cue_scheduled_headset",
                "start_distance_m="
                    + Timing.StartDistanceM.ToString(
                        "0.00",
                        System.Globalization.CultureInfo.InvariantCulture
                    )
            );
        }

        Vector2? ChassisFieldPosition(CourseSetupRecord record)
        {
            var binding = Wizard.Calibration.roles[(int)TrackerRole.Chassis];
            var pose = Frame?.Find(binding.key);
            if (pose == null || !pose.valid)
                return null;
            return record.Apply(new Vector2(pose.position.x, pose.position.z));
        }

        void UpdateTiming(double time)
        {
            if (
                Timing.Current != TrialTiming.State.Countdown
                && Timing.Current != TrialTiming.State.Running
            )
                return;
            var record = CourseRecordProvider?.Invoke();
            var field = record == null ? null : ChassisFieldPosition(record);
            string happened = Timing.Update(
                time,
                field ?? Vector2.zero,
                field != null
            );
            if (happened == null)
                return;
            string reason =
                happened == "goal"
                    ? "seconds="
                        + Timing.Seconds.ToString(
                            "0.000",
                            System.Globalization.CultureInfo.InvariantCulture
                        )
                    : "laps=" + Timing.LapsCompleted;
            log.Event(time, "headset_" + happened, reason);
            TimingEvent?.Invoke(happened);
        }

        public void StopTraining()
        {
            if (!Active || Selection.phase != StudyPhase.Training)
                throw new InvalidOperationException("練習の記録中に使います。");
            TrainingEnded = true;
            Output?.Stop();
            log.Event(Time.realtimeSinceStartupAsDouble, "training_feedback_ended");
        }

        public void ResumeTraining()
        {
            if (!Active || Selection.phase != StudyPhase.Training)
                throw new InvalidOperationException("練習の記録中に使います。");
            TrainingEnded = false;
            log.Event(Time.realtimeSinceStartupAsDouble, "training_feedback_resumed");
        }

        public void EndTrial(bool complete = true, string reason = "operator_record_end")
        {
            if (!Active)
                return;
            Active = false;
            Output?.Stop();
            string path = log.DirectoryPath;
            try
            {
                log.Complete(Time.realtimeSinceStartupAsDouble, complete, reason);
                Status = complete ? "記録終了" : "未完了：" + reason;
            }
            catch (Exception e)
            {
                log.Dispose();
                Status = "保存失敗・元記録を保持：" + e.Message;
                Interrupted?.Invoke("save_failure");
            }
            log = null;
            TrialClosed?.Invoke(path);
        }

        public void Interrupt(string reason)
        {
            if (!Active)
            {
                Output?.Stop();
                return;
            }
            EndTrial(false, reason);
            Interrupted?.Invoke(reason);
        }

        public void InvalidateCalibration(string reason)
        {
            Wizard.Calibration.Invalidate(reason);
            Output?.Stop();
        }

        void OnDestroy()
        {
            Interrupt("application_closed");
            Source?.Dispose();
            EyeSource?.Dispose();
        }
    }
}
