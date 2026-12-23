using System;
using System.Collections;
using TMPro;
using UnityEngine;
using UnityEngine.XR;
using UnityEngine.XR.Management;
using UnityEngine.XR.OpenXR;
using VIVE.OpenXR;
using VIVE.OpenXR.Passthrough;
using WheelchairSonification.Core;
using WheelchairSonification.Runtime;
using LayerType = VIVE.OpenXR.CompositionLayer.LayerType;

namespace WheelchairSonification.XR
{
    [DefaultExecutionOrder(100), RequireComponent(typeof(DemoController))]
    public sealed class FocusVisionDemo : MonoBehaviour
    {
        public FocusVisionRig Rig { get; private set; }
        public XrGauge Gauge { get; private set; }
        public CourseLineView CourseLine { get; private set; }
        public ResearchController Research { get; private set; }
        public ResearchVisitHost VisitHost { get; private set; }
        public OperatorLink Link { get; private set; }
        public TMP_Text WaitingLabel { get; private set; }
        public PreparationView PreparationUi { get; private set; }
        public bool IsEditorPreview { get; private set; }
        public bool Ready => ready;
        UnityFeedbackOutput output;
        UltimatePoseSource actualInput;
        XRManagerSettings manager;
        VivePassthrough feature;
        XrPassthroughHTC passthrough;
        bool hasPassthrough,
            nativeStarted,
            paused,
            ready,
            attempted,
            wasTracking,
            focused = true;
        double nextAttempt,
            exampleUntil;
        string runtimeStatus = "OpenXR準備中";
        SpeedFeedbackEngine exampleEngine;
        StudyGroup exampleGroup;
        RectTransform cueCanvas;
        TMP_Text cueLabel;
        AudioSource cueAudio;
        int cueBeepedFor = -1;
        double cueShownUntil;
        double exampleLeft,
            exampleRight;

        void Awake()
        {
            output = GetComponent<DemoController>().Output;
            Rig = new FocusVisionRig(transform);
            Gauge = XrGauge.InstantiateFor(Rig.Camera);
            CourseLine = new CourseLineView(Rig.TrackingOrigin);
            output.BindGauge(Gauge);
            Research = gameObject.AddComponent<ResearchController>();
            Research.Output = output;
            Research.EyeSource = new FocusVisionEyeSource();
            Research.ObserveDisplay = ObserveDisplay;
            Research.DisplayReady = () =>
                Gauge.Anchor.IsValid(Research.Frame, Research.Wizard.Calibration);
            actualInput = new UltimatePoseSource();
            Research.SetSource(new BorrowedPoseSource(actualInput));
            VisitHost = gameObject.AddComponent<ResearchVisitHost>();
            VisitHost.Initialize(Research);
            VisitHost.SourceFactory = _ => new BorrowedPoseSource(actualInput);
            VisitHost.Present = PresentExample;
            VisitHost.ExamplePresenting = () => exampleEngine != null;
            VisitHost.StopPresentation = StopExample;
            VisitHost.AlignDisplay = AlignDisplay;
            VisitHost.InvalidateDisplay = Gauge.Invalidate;
            Link = gameObject.AddComponent<OperatorLink>();
            Link.Host = VisitHost;
            PreparationUi = new PreparationView(Rig, VisitHost, transform);
            cueCanvas = XrUi.Canvas(
                "Timing cue",
                Rig.Camera.transform,
                new Vector2(600, 300)
            );
            cueCanvas.localPosition = new Vector3(0, 0, 1.4f);
            cueCanvas.localScale = Vector3.one * .00065f;
            XrUi.Fill(cueCanvas, XrUi.Paper);
            cueLabel = XrUi.Text(cueCanvas, "Cue", "", 24, 60, 552, 180, 96);
            cueLabel.alignment = TMPro.TextAlignmentOptions.Center;
            cueCanvas.gameObject.SetActive(false);
            cueAudio = gameObject.AddComponent<AudioSource>();
            cueAudio.playOnAwake = false;
            cueAudio.spatialBlend = 0;
            Research.TimingEvent += happened =>
            {
                if (happened == "cue")
                {
                    Beep(880, .22f);
                    cueShownUntil = Time.realtimeSinceStartupAsDouble + 1;
                }
                else if (happened == "goal")
                {
                    Beep(1320, .3f);
                    cueShownUntil = Time.realtimeSinceStartupAsDouble + 3;
                }
            };
            WaitingLabel = PreparationUi.Title;
        }

        IEnumerator Start()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            Link.Begin();
            manager = XRGeneralSettings.Instance?.Manager;
            if (manager == null)
            {
                SetReady(false, "Android XR設定なし");
                yield break;
            }
            yield return manager.InitializeLoader();
            if (manager.activeLoader == null)
            {
                SetReady(false, "OpenXR起動失敗");
                yield break;
            }
            manager.StartSubsystems();
            nativeStarted = true;
            feature = OpenXRSettings.Instance.GetFeature<VivePassthrough>();
            var input = manager.activeLoader.GetLoadedSubsystem<XRInputSubsystem>();
            if (input != null)
                input.trackingOriginUpdated += OnTrackingOriginUpdated;
#else
            yield break;
#endif
        }

        void Update()
        {
            if (nativeStarted && !paused && focused)
                UpdateRuntime();
            Gauge.Follow(Research.Frame, Research.Wizard.Calibration, Rig.TrackingOrigin);
            UpdateCourseLine();
            if (Rig.TogglePressed)
                PreparationUi.Toggle();
            if (Rig.RecenterPressed)
                PreparationUi.Recenter();
            bool example =
                exampleEngine != null && Time.realtimeSinceStartupAsDouble < exampleUntil;
            if (example)
                output.Apply(
                    exampleEngine.Update(
                        Time.realtimeSinceStartupAsDouble,
                        exampleLeft,
                        exampleRight,
                        true,
                        exampleGroup,
                        true
                    )
                );
            else if (exampleEngine != null)
                StopExample();
            UpdateCue();
            PreparationUi.Render(
                Link.Paired,
                Link.PairingCode ?? "------",
                ready,
                Link.Status.Contains("形式"),
                Link.Searching,
                Link.Status
            );
            if (example)
                PreparationUi.HideForPresentation();
        }

        // The course line defines the task, so during a trial it follows
        // the selected task in every phase and group once the course has
        // been measured in this session. On the preparation screens the
        // shape toggled there is drawn instead, so the measured course
        // can be checked before the experiment. See
        // CourseLineGeometry.VisibleTask for the rule.
        void UpdateCourseLine()
        {
            var preparation = VisitHost.Preparation;
            var task = CourseLineGeometry.VisibleTask(
                Research.Selection.phase,
                Research.Selection.task,
                preparation.CourseRecord != null,
                preparation.CourseSetupInProgress,
                Research.Active ? StudyTask.None : preparation.CoursePreviewTask,
                // Hidden on the preparation screens unless toggled on
                // there; the waiting screen still shows the selected
                // task's line for positioning before recording starts.
                !Research.Active
                    && preparation.Stage != "Waiting"
                    && preparation.CoursePreviewTask == StudyTask.None
            );
            CourseLine.Show(preparation.CourseRecord, task);
        }

        void Beep(float frequency, float seconds)
        {
            int rate = AudioSettings.outputSampleRate;
            var clip = AudioClip.Create("cue", (int)(rate * seconds), 1, rate, false);
            var samples = new float[clip.samples];
            for (int i = 0; i < samples.Length; i++)
            {
                float t = (float)i / rate;
                float envelope = Math.Min(1, Math.Min(i, samples.Length - i) / (rate * .01f));
                samples[i] = .2f * envelope * Mathf.Sin(2 * Mathf.PI * frequency * t);
            }
            clip.SetData(samples, 0);
            cueAudio.PlayOneShot(clip);
        }

        // Start cue and goal are shown at the centre of the view.
        void UpdateCue()
        {
            double now = Time.realtimeSinceStartupAsDouble;
            var timing = Research.Timing;
            string text = null;
            if (timing.Current == TrialTiming.State.Countdown)
            {
                int remaining = (int)Math.Ceiling(timing.CountdownRemaining(now));
                text = remaining.ToString();
                if (remaining != cueBeepedFor && remaining >= 1 && remaining <= 3)
                {
                    cueBeepedFor = remaining;
                    Beep(440, .09f);
                }
            }
            else if (timing.Current == TrialTiming.State.Finished && now < cueShownUntil)
                text = "ゴール";
            else if (timing.Current == TrialTiming.State.Running && now < cueShownUntil)
                text = "スタート";
            cueCanvas.gameObject.SetActive(text != null);
            if (text != null)
                cueLabel.text = text;
        }

        public void PresentExample(StudyGroup group, double left, double right)
        {
            if (!ready || Research.Active || VisitHost.Preparation.Active)
                return;
            exampleGroup = group;
            exampleLeft = left;
            exampleRight = right;
            exampleEngine = new SpeedFeedbackEngine(Research.Settings);
            output.Volume = Research.Volume;
            exampleUntil = Time.realtimeSinceStartupAsDouble + 2;
        }

        public void StopExample()
        {
            exampleEngine = null;
            if (!Research.Active)
                output.Stop();
        }

        public void Recenter()
        {
            PreparationUi?.Recenter();
        }

        public void AlignDisplay()
        {
            var origin = Rig.TrackingOrigin;
            Gauge.Anchor.Align(
                Research.Frame,
                Research.Wizard.Calibration,
                origin.InverseTransformPoint(Rig.Camera.transform.position),
                Quaternion.Inverse(origin.rotation) * Rig.Camera.transform.rotation
            );
            Gauge.Follow(Research.Frame, Research.Wizard.Calibration, origin);
        }

        DisplayObservation ObserveDisplay()
        {
            var origin = Rig.TrackingOrigin;
            bool valid =
                IsEditorPreview
                || (
                    InputDevices
                        .GetDeviceAtXRNode(XRNode.Head)
                        .TryGetFeatureValue(CommonUsages.isTracked, out bool t) && t
                );
            var pose = Gauge.Anchor.IsValid(Research.Frame, Research.Wizard.Calibration)
                ? Gauge.Anchor.Pose(Research.Frame, Research.Wizard.Calibration)
                : new Pose();
            return new DisplayObservation
            {
                headValid = valid,
                headPosition = origin.InverseTransformPoint(Rig.Camera.transform.position),
                headRotation = Quaternion.Inverse(origin.rotation) * Rig.Camera.transform.rotation,
                originPosition = origin.position,
                originRotation = origin.rotation,
                anchorValid = Gauge.Anchor.IsValid(Research.Frame, Research.Wizard.Calibration),
                visible = Gauge.Visible,
                displayPosition = pose.position,
                displayRotation = pose.rotation,
                placement = Gauge.Anchor.Placement,
                left = Gauge.Left,
                right = Gauge.Right,
            };
        }

        public void TogglePanel() => PreparationUi.Toggle();

        private void UpdateRuntime()
        {
            if (feature == null || !feature.enabled)
            {
                SetReady(false, "パススルー機能が無効です。");
                return;
            }
            bool tracking =
                InputDevices
                    .GetDeviceAtXRNode(XRNode.Head)
                    .TryGetFeatureValue(CommonUsages.isTracked, out bool tracked) && tracked;
            if (!tracking)
            {
                SetReady(false, "HMD追跡を待っています。復帰後に操作して再開。");
                wasTracking = false;
                return;
            }
            if (!wasTracking)
                Recenter();
            wasTracking = true;
            if (!feature.XrSessionCreated || feature.XrSessionEnding)
            {
                hasPassthrough = false;
                attempted = false;
                SetReady(false, "OpenXRセッションの準備を待っています。");
                return;
            }
            if (!hasPassthrough && !attempted && Time.realtimeSinceStartupAsDouble >= nextAttempt)
            {
                if (!OpenXRRuntime.IsExtensionEnabled("XR_HTC_passthrough"))
                {
                    attempted = true;
                    SetReady(false, "パススルー拡張が使えません。設定を確認してください。");
                    return;
                }
                attempted = true;
                var result = PassthroughAPI.CreatePlanarPassthrough(
                    out passthrough,
                    LayerType.Underlay
                );
                hasPassthrough = result == XrResult.XR_SUCCESS;
                if (!hasPassthrough)
                {
                    // A transient failure must not disable passthrough until
                    // the next pause/resume; retry after a short interval.
                    attempted = false;
                    nextAttempt = Time.realtimeSinceStartupAsDouble + 2;
                    SetReady(false, "パススルー生成失敗：" + result);
                    return;
                }
            }
            if (hasPassthrough)
            {
                // Hands are free during propulsion. Losing an idle controller must not stop a real trial.
                SetReady(true, "パススルー準備完了");
            }
        }

        private void SetReady(bool value, string message)
        {
            if (ready == value && runtimeStatus == message)
                return;
            bool lost = ready && !value;
            ready = value;
            runtimeStatus = message;
            Research.PresentationReady = value;
            Research.PresentationStatus = message;
            if (lost)
            {
                Gauge.Invalidate();
                Research.EyeCalibrationConfirmed = false;
                VisitHost.Suspend("xr_or_head_tracking_lost");
                Research.InvalidateCalibration("xr_or_head_tracking_lost");
                StopExample();
            }
        }

        private void OnTrackingOriginUpdated(XRInputSubsystem _)
        {
            Gauge.Invalidate();
            VisitHost.Preparation.InvalidateCourse();
            Research.EyeCalibrationConfirmed = false;
            VisitHost.Suspend("calibration_invalid");
            Research.InvalidateCalibration("tracking_origin_changed_recalibrate");
        }

#if UNITY_EDITOR
        public void EnableEditorPreview(bool technician = false)
        {
            IsEditorPreview = true;
            Rig.Camera.stereoTargetEye = StereoTargetEyeMask.None;
            Research.SetSource(new SyntheticPoseSource());
            SetReady(true, "Editor synthetic");
        }

        public void ShowParticipantPreview(string text, bool visible)
        {
            PreparationUi.Panel.gameObject.SetActive(visible);
            PreparationUi.Footer.gameObject.SetActive(false);
            WaitingLabel.text = text;
        }
#endif

        void ReleasePassthrough()
        {
            if (
                hasPassthrough
                && feature != null
                && feature.XrSessionCreated
                && !feature.XrSessionEnding
            )
                PassthroughAPI.DestroyPassthrough(passthrough);
            hasPassthrough = false;
            attempted = false;
        }

        void OnApplicationPause(bool pause)
        {
            paused = pause;
            if (Research == null)
                return;
            if (pause)
            {
                VisitHost.Suspend("application_pause");
                SetReady(false, "アプリ中断");
                ReleasePassthrough();
            }
            else
                nextAttempt = Time.realtimeSinceStartupAsDouble + .2;
        }

        void OnApplicationFocus(bool focus)
        {
#if UNITY_EDITOR
            if (IsEditorPreview)
                return;
#endif
            focused = focus;
            if (!focus && Research != null)
            {
                VisitHost.Suspend("application_focus_lost");
                SetReady(false, "フォーカス喪失");
            }
        }

        void OnDestroy()
        {
            Research?.Interrupt("xr_scene_closed");
            actualInput?.Dispose();
            ReleasePassthrough();
            if (nativeStarted && manager != null)
            {
                var input = manager.activeLoader?.GetLoadedSubsystem<XRInputSubsystem>();
                if (input != null)
                    input.trackingOriginUpdated -= OnTrackingOriginUpdated;
                manager.StopSubsystems();
                manager.DeinitializeLoader();
            }
            Rig?.Dispose();
            PreparationUi?.Dispose();
            CourseLine?.Dispose();
        }
    }
}
