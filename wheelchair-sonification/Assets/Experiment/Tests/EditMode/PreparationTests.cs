using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using WheelchairSonification.Core;
using WheelchairSonification.Runtime;

namespace WheelchairSonification.Tests
{
    // Consistent vehicle translation, wheel centres, cambered axle rotation, eccentric mounting, and nonrigid wrists.
    public static class ChairFixture
    {
        public static readonly Quaternion BodyMount = Quaternion.Euler(21, 33, -17);

        public static PoseFrame Frame(
            double t,
            double distance,
            double leftTurns,
            double rightTurns,
            bool wrists = true,
            float heading = 37
        )
        {
            var frame = new PoseFrame { time = t };
            var yaw = Quaternion.Euler(0, heading, 0);
            var body = yaw * new Vector3(0, 0, (float)distance);
            foreach (int role in new[] { 4, 3, 0, 2, 1 })
            {
                if (role < 2 && !wrists)
                    continue;
                bool wheel = role == 2 || role == 3;
                var axis = Quaternion.Euler(0, 0, role == 2 ? -12 : 12) * Vector3.right;
                var spin = wheel
                    ? Quaternion.AngleAxis(
                        (float)((role == 2 ? leftTurns : rightTurns) * 360),
                        axis
                    )
                    : Quaternion.identity;
                var mount =
                    role == 4 ? BodyMount : Quaternion.Euler(role * 19, role * 31, role * -13);
                var centre =
                    role == 2 ? new Vector3(-.38f, .32f, 0)
                    : role == 3 ? new Vector3(.38f, .32f, 0)
                    : role == 4 ? new Vector3(.07f, .85f, -.15f)
                    : new Vector3(role == 0 ? -.25f : .25f, .8f, .2f);
                Vector3 position =
                    body
                    + yaw * (centre + (wheel ? spin * new Vector3(0, .11f, .03f) : Vector3.zero));
                var rotation = yaw * spin * mount;
                if (role < 2)
                {
                    position +=
                        yaw
                        * new Vector3(
                            0,
                            (float)Math.Sin(t * 5) * .12f,
                            (float)Math.Sin(t * 3) * .19f
                        );
                    rotation *= Quaternion.Euler(
                        (float)Math.Sin(t * 5) * 24,
                        (float)Math.Cos(t * 3) * 35,
                        0
                    );
                }
                frame.poses.Add(
                    new TrackerPose
                    {
                        key = "fixture-" + role,
                        product = "KINEMATIC FIXTURE",
                        runtimeDeviceId = 100 + role,
                        position = position,
                        rotation = rotation,
                        valid = true,
                        acquiredTime = t,
                        inputSystemTime = t,
                    }
                );
            }
            return frame;
        }

        public static List<PoseFrame> Segment(
            bool backwards,
            bool wrists = true,
            float heading = 37
        )
        {
            var list = new List<PoseFrame>();
            for (int i = 0; i <= 80; i++)
            {
                double d = backwards ? 1 - i / 80.0 : i / 80.0;
                list.Add(
                    Frame(
                        (backwards ? 10 : 1) + i * .025,
                        d,
                        d / (2 * Math.PI * .3),
                        d / (2 * Math.PI * .3),
                        wrists,
                        heading
                    )
                );
            }
            return list;
        }
    }

    public sealed class PreparationTests
    {
        [TestCase(false)]
        [TestCase(true)]
        public void InfersThreeOrFiveDevicesWithIndependentMountingAndCamber(bool wrists)
        {
            var result = PreparationInference.Identify(
                ChairFixture.Segment(false, wrists),
                ChairFixture.Segment(true, wrists),
                new PreparationSettings()
            );
            Assert.That(result.ready, Is.True, result.reason);
            Assert.That(result.body, Is.EqualTo("fixture-4"));
            Assert.That(result.left, Is.EqualTo("fixture-2"));
            Assert.That(result.right, Is.EqualTo("fixture-3"));
            var expected =
                Quaternion.Inverse(ChairFixture.BodyMount)
                * (Quaternion.Euler(0, 0, -12) * Vector3.right);
            Assert.That(Vector3.Angle(result.leftAxis, expected), Is.LessThan(.1));
        }

        [Test]
        public void DeviceOrderAndHeadingDoNotDetermineRoles()
        {
            var a = ChairFixture.Segment(false, true, -120);
            var b = ChairFixture.Segment(true, true, -120);
            foreach (var f in a.Concat(b))
                f.poses.Reverse();
            var result = PreparationInference.Identify(a, b, new PreparationSettings());
            Assert.That(result.ready, Is.True, result.reason);
            Assert.That(result.left, Is.EqualTo("fixture-2"));
        }

        [Test]
        public void AmbiguousRigidDuplicateIsNeverConfirmed()
        {
            var a = ChairFixture.Segment(false, false);
            var b = ChairFixture.Segment(true, false);
            foreach (var f in a.Concat(b))
            {
                var p = PreparationInference.Copy(f).Find("fixture-4");
                p.key = "duplicate";
                f.poses.Add(p);
            }
            var result = PreparationInference.Identify(a, b, new PreparationSettings());
            Assert.That(result.ready, Is.False);
            Assert.That(result.reason, Does.Contain("複数"));
        }

        [Test]
        public void MissingReconnectedAndInsufficientMotionAreRejected()
        {
            var a = ChairFixture.Segment(false, false);
            var b = ChairFixture.Segment(true, false);
            foreach (var f in a.Take(20))
                f.Find("fixture-2").valid = false;
            Assert.That(
                PreparationInference.Identify(a, b, new PreparationSettings()).ready,
                Is.False
            );
            a = ChairFixture.Segment(false, false);
            foreach (var f in a.Skip(40))
                f.Find("fixture-2").runtimeDeviceId++;
            Assert.That(
                PreparationInference.Identify(a, b, new PreparationSettings()).ready,
                Is.False
            );
            a = ChairFixture.Segment(false, false).Take(20).ToList();
            Assert.That(
                PreparationInference.Identify(a, b, new PreparationSettings()).ready,
                Is.False
            );
        }

        [Test]
        public void ForcedLeftRightSwapAndWrongReturnAreRejected()
        {
            Assert.That(
                PreparationInference
                    .Identify(
                        ChairFixture.Segment(false, false),
                        ChairFixture.Segment(true, false),
                        new PreparationSettings(),
                        "fixture-3",
                        "fixture-2",
                        "fixture-4"
                    )
                    .ready,
                Is.False
            );
            Assert.That(
                PreparationInference
                    .Identify(
                        ChairFixture.Segment(false, false),
                        ChairFixture.Segment(false, false),
                        new PreparationSettings()
                    )
                    .ready,
                Is.False
            );
        }

        string folder;
        PreparationWorkflow workflow;
        CalibrationWizard wizard;
        double time,
            distance,
            lt,
            rt;
        BilateralFeedback output;

        [SetUp]
        public void Setup()
        {
            folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            time = distance = lt = rt = 0;
            wizard = new CalibrationWizard();
            workflow = new PreparationWorkflow(
                wizard,
                () => folder,
                () => "synthetic_kinematic_fixture",
                v => output = v,
                () => output = default
            );
            Tick();
        }

        [TearDown]
        public void Cleanup()
        {
            workflow.Dispose();
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
        }

        void Tick()
        {
            // All five trackers; registration requires the full set. The
            // fixture wrists swing, so they are not mistaken for rigid
            // chair parts during identification.
            workflow.Tick(
                ChairFixture.Frame(time, distance, lt, rt, true),
                time,
                true,
                new FeedbackSettings(),
                .1f
            );
        }

        void Hold(double seconds)
        {
            int n = (int)Math.Ceiling(seconds / .025);
            for (int i = 0; i < n; i++)
            {
                time += .025;
                Tick();
            }
        }

        void Move(double endDistance, double left, double right)
        {
            double start = distance,
                sl = lt,
                sr = rt;
            for (int i = 1; i <= 80; i++)
            {
                time += .025;
                distance = start + (endDistance - start) * i / 80;
                lt = sl + (left - sl) * i / 80;
                rt = sr + (right - sr) * i / 80;
                Tick();
            }
            Hold(2.3);
        }

        void Ready(string stage)
        {
            Assert.That(workflow.Stage, Is.EqualTo(stage));
            workflow.Execute("next");
            // During a wrist countdown the hands rest; the swinging
            // fixture wrists would otherwise enter the segment baseline
            // and look like the other hand moved.
            void Wait(double seconds)
            {
                if (!stage.StartsWith("Wrist"))
                {
                    Hold(seconds);
                    return;
                }
                int n = (int)Math.Ceiling(seconds / .025);
                for (int i = 0; i < n; i++)
                {
                    time += .025;
                    TickWrist(0, 0);
                }
            }
            Wait(2.9);
            Assert.That(workflow.Stage, Is.EqualTo("Countdown"));
            Wait(.2);
            Assert.That(workflow.Stage, Is.Not.EqualTo("Countdown"));
        }

        // A frame with all five trackers; the wrists sit at fixed offsets
        // from the chair (plus optional jitter), unlike ChairFixture's
        // continuously swinging wrists.
        PoseFrame WristFrame(
            double leftLift,
            double rightLift,
            Func<int, Vector3> jitter = null,
            int step = 0
        )
        {
            var frame = ChairFixture.Frame(time, distance, lt, rt, true);
            var yaw = Quaternion.Euler(0, 37, 0);
            var body = yaw * new Vector3(0, 0, (float)distance);
            foreach (int role in new[] { 0, 1 })
            {
                var pose = frame.Find("fixture-" + role);
                pose.position =
                    body
                    + yaw
                        * new Vector3(
                            role == 0 ? -.25f : .25f,
                            .8f + (float)(role == 0 ? leftLift : rightLift),
                            .2f
                        )
                    + (jitter?.Invoke(step) ?? Vector3.zero);
                pose.rotation = yaw;
            }
            if (jitter != null)
                foreach (var pose in frame.poses.Where(p => p.key != "fixture-0" && p.key != "fixture-1"))
                    pose.position += jitter(step + 1);
            return frame;
        }

        void TickWrist(
            double leftLift,
            double rightLift,
            Func<int, Vector3> jitter = null,
            int step = 0
        ) =>
            workflow.Tick(
                WristFrame(leftLift, rightLift, jitter, step),
                time,
                true,
                new FeedbackSettings(),
                .1f
            );

        // Raise one wrist well past the movement threshold, then hold it.
        void ConfirmWrist(string readyStage, int role)
        {
            Ready(readyStage);
            for (int i = 1; i <= 20; i++)
            {
                time += .025;
                double lift = .25 * i / 20;
                TickWrist(role == 0 ? lift : 0, role == 1 ? lift : 0);
            }
            for (int i = 0; i < 120 && workflow.Stage.StartsWith("Wrist"); i++)
            {
                time += .025;
                TickWrist(role == 0 ? .25 : 0, role == 1 ? .25 : 0);
            }
            Assert.That(
                workflow.Stage,
                Is.Not.EqualTo(role == 0 ? "WristLeft" : "WristRight"),
                workflow.View.problem
            );
        }

        void Calibrate()
        {
            workflow.Execute("start");
            Hold(2.3);
            Ready("ForwardReady");
            Move(1, .6, .6);
            Ready("BackwardReady");
            Move(0, 0, 0);
            Assert.That(workflow.Stage, Is.EqualTo("Candidate"), workflow.View.problem);
            workflow.Execute("next");
            ConfirmWrist("WristLeftReady", 0);
            ConfirmWrist("WristRightReady", 1);
            Assert.That(workflow.Stage, Is.EqualTo("Result"));
            Assert.That(wizard.Calibration.roles[0].key, Is.EqualTo("fixture-0"));
            Assert.That(wizard.Calibration.roles[1].key, Is.EqualTo("fixture-1"));
            Assert.That(workflow.View.scope, Is.EqualTo("registration"));
        }

        [Test]
        public void StandaloneWholeCheckUsesVirtualClockAndRetainsSeparateRecords()
        {
            Calibrate();
            var registered = JsonUtility.ToJson(wizard.Calibration);
            workflow.Execute("motion");
            workflow.Execute("check.motion");
            Ready("VerifyReady");
            Hold(2.3);
            Ready("VerifyForwardReady");
            Move(1, .6, .6);
            Ready("VerifyBackwardReady");
            Move(0, 0, 0);
            Ready("VerifyLeftReady");
            Move(.3, .1, .3);
            Ready("VerifyRightReady");
            Move(.6, .4, .4);
            Assert.That(workflow.Stage, Is.EqualTo("Result"));
            Assert.That(JsonUtility.ToJson(wizard.Calibration), Is.EqualTo(registered));
            Assert.That(
                workflow.View.results.Single(r => r.id == "visual").status,
                Is.EqualTo("not_in_scope")
            );
            workflow.Execute("feedback");
            workflow.Execute("check.visual");
            workflow.Execute("next");
            Hold(1);
            Assert.That(output.enabled, Is.True);
            Assert.That(output.group, Is.EqualTo(StudyGroup.Visual));
            Hold(7);
            Assert.That(workflow.Stage, Is.EqualTo("VisualAnswer"));
            Assert.That(output.enabled, Is.False);
            workflow.Execute("yes");
            Assert.That(workflow.Stage, Is.EqualTo("Result"));
            workflow.Execute("feedback");
            workflow.Execute("check.audio");
            workflow.Execute("next");
            Hold(8);
            workflow.Execute("no");
            Assert.That(workflow.Stage, Is.EqualTo("Result"));
            Assert.That(workflow.Active, Is.False);
            Assert.That(
                workflow.View.results.Single(r => r.id == "audio").status,
                Is.EqualTo("attention")
            );
            Assert.That(workflow.View.physicalAccuracyVerified, Is.False);
            Assert.That(File.Exists(Path.Combine(workflow.View.directory, "poses.csv")), Is.True);
            var zip = SessionExporter.CreateCheckArchive(
                workflow.View.directory,
                Path.Combine(folder, "exports")
            );
            using var archive = ZipFile.OpenRead(zip);
            Assert.That(
                archive.Entries.Any(e =>
                    e.FullName.StartsWith("DeviceChecks/") && e.FullName.EndsWith("report.json")
                ),
                Is.True
            );
            Assert.That(archive.Entries.Any(e => e.FullName == "SHA256SUMS.txt"), Is.True);
        }

        [Test]
        public void LocalCancelStoresIncompleteChecksWithoutResearchTrial()
        {
            workflow.Execute("start");
            Hold(.2);
            workflow.Execute("cancel");
            Assert.That(workflow.Stage, Is.EqualTo("Result"));
            Assert.That(workflow.View.problem, Does.Contain("中断"));
            Assert.That(File.Exists(Path.Combine(workflow.View.directory, "report.json")), Is.True);
            Assert.That(
                File.Exists(Path.Combine(workflow.View.directory, "session.json")),
                Is.False
            );
        }

        [Test]
        public void ManualSelectionRejectsDuplicatesAndRequiresFreshMotion()
        {
            workflow.Execute("start");
            Hold(2.3);
            workflow.Execute("manual");
            workflow.Execute("select", "fixture-2", 2);
            Assert.Throws<InvalidOperationException>(
                () => workflow.Execute("select", "fixture-2", 3)
            );
            workflow.Execute("select", "fixture-3", 3);
            workflow.Execute("select", "fixture-4", 4);
            Assert.That(workflow.Stage, Is.EqualTo("ForwardReady"));
            Assert.That(
                workflow.View.results.Single(r => r.id == "axes").status,
                Is.EqualTo("pending")
            );
        }

        [Test]
        public void InterruptionCannotAutoResumeAndDoesNotRequireAController()
        {
            Calibrate();
            workflow.Execute("check.motion");
            Ready("VerifyReady");
            workflow.Interrupt("fixture disconnect");
            Hold(3);
            Assert.That(workflow.Stage, Is.EqualTo("Paused"));
            Hold(20 * 60);
            Assert.That(workflow.Stage, Is.EqualTo("Paused"));
            Assert.That(output.enabled, Is.False);
        }

        [Test]
        public void SavingFailureCannotProduceASuccessfulResult()
        {
            workflow.Execute("start");
            string path = workflow.View.directory;
            Directory.Move(path, path + "-original");
            File.WriteAllText(path, "blocked");
            Hold(1);
            Assert.That(workflow.Stage, Is.EqualTo("Result"));
            Assert.That(
                workflow.View.results.Single(r => r.id == "storage").status,
                Is.EqualTo("attention")
            );
            Assert.That(output.enabled, Is.False);
        }

        [Test]
        public void OutputRecheckHasItsOwnScopeAndDoesNotRepeatMovement()
        {
            workflow.Execute("recheck", "audio");
            Assert.That(workflow.Stage, Is.EqualTo("AudioReady"));
            workflow.Execute("next");
            Hold(8);
            workflow.Execute("yes");
            Assert.That(workflow.Stage, Is.EqualTo("Result"));
            Assert.That(workflow.View.scope, Is.EqualTo("audio"));
            Assert.That(
                workflow.View.results.Single(r => r.id == "roles").status,
                Is.EqualTo("not_in_scope")
            );
            Assert.That(
                workflow.View.results.Single(r => r.id == "audio").status,
                Is.EqualTo("confirmed")
            );
        }

        [Test]
        public void MotionRecheckRequiresAnExistingCalibration()
        {
            Assert.Throws<InvalidOperationException>(() => workflow.Execute("recheck", "left"));
            Calibrate();
            workflow.Execute("cancel");
            workflow.Execute("recheck", "left");
            Assert.That(workflow.Stage, Is.EqualTo("VerifyLeftReady"));
        }

        [Test]
        public void PausedCheckCanRetryWithoutLosingItsOriginalRecord()
        {
            workflow.Execute("start");
            Hold(2.3);
            workflow.Interrupt("fixture pause");
            Hold(2.3);
            Assert.That(workflow.Stage, Is.EqualTo("Paused"));
            string first = workflow.View.directory;
            workflow.Execute("retry");
            Assert.That(workflow.Stage, Is.EqualTo("Still"));
            Assert.That(workflow.View.directory, Is.Not.EqualTo(first));
            Assert.That(File.Exists(Path.Combine(first, "closed.json")), Is.True);
        }

        [Test]
        public void SettingsRejectInvalidValuesAndInvalidatePriorCalibration()
        {
            Assert.Throws<ArgumentException>(
                () => workflow.Execute("settings", "{\"minimumValidRatio\":5}")
            );
            workflow.Execute("settings", "default");
            Assert.That(workflow.Stage, Is.EqualTo("Home"));
            Assert.That(workflow.Settings.minimumValidRatio, Is.EqualTo(.95));
        }

        [Test]
        public void EndedPoseSourceStopsInsteadOfReusingLastKnownPositions()
        {
            workflow.Execute("start");
            workflow.Tick(null, time + .1, true, new FeedbackSettings(), .1f);
            Assert.That(workflow.Stage, Is.EqualTo("Stopping"));
            Assert.That(workflow.View.problem, Does.Contain("位置姿勢"));
            Assert.That(output.enabled, Is.False);
        }

        [Test]
        public void ReconnectionUpdatesEntryReasonWithoutASecondMenuAction()
        {
            var missing = ChairFixture.Frame(1, 0, 0, 0, false);
            missing.Find("fixture-2").valid = false;
            workflow.Tick(missing, 1, true, new FeedbackSettings(), .1f);
            var entry = workflow.View.entries.Single(e => e.id == "register");
            Assert.That(entry.enabled, Is.False);
            Assert.That(entry.reason, Does.Contain("2／5"));
            Assert.Throws<InvalidOperationException>(() => workflow.Execute("register"));
            // Three trackers are not enough: registration needs all five.
            workflow.Tick(
                ChairFixture.Frame(1.025, 0, 0, 0, false),
                1.025,
                true,
                new FeedbackSettings(),
                .1f
            );
            Assert.That(workflow.View.entries.Single(e => e.id == "register").enabled, Is.False);
            Assert.Throws<InvalidOperationException>(() => workflow.Execute("register"));
            time = 1.05;
            TickWrist(0, 0);
            Assert.That(workflow.View.entries.Single(e => e.id == "register").enabled, Is.True);
            workflow.Execute("register");
            Assert.That(workflow.Stage, Is.EqualTo("Still"));
        }

        Dictionary<string, string> Files() =>
            Directory.Exists(folder)
                ? Directory
                    .GetFiles(folder, "*", SearchOption.AllDirectories)
                    .ToDictionary(p => p, File.ReadAllText)
                : new Dictionary<string, string>();

        [TestCase(StudyGroup.Visual)]
        [TestCase(StudyGroup.Auditory)]
        public void FreeRunUsesActualSpeedAndNeverWritesFiles(StudyGroup group)
        {
            Calibrate();
            Hold(2.3);
            var before = Files();
            int closed = 0;
            workflow.Closed += _ => closed++;
            workflow.Execute("free");
            workflow.Execute(group == StudyGroup.Visual ? "freeVisual" : "freeAuditory");
            Assert.That(workflow.Stage, Is.EqualTo("Countdown"));
            Assert.That(output.enabled, Is.False);
            Hold(2.9);
            Assert.That(workflow.Stage, Is.EqualTo("Countdown"));
            Assert.That(output.enabled, Is.False);
            Hold(.2);
            Assert.That(workflow.Stage, Is.EqualTo("Free"));
            for (int i = 0; i < 20; i++)
            {
                time += .025;
                distance += .01;
                lt += .005;
                rt += .015;
                Tick();
            }
            Assert.That(output.enabled, Is.True);
            Assert.That(output.group, Is.EqualTo(group));
            Assert.That(output.right.normalized, Is.GreaterThan(output.left.normalized));
            Assert.Throws<InvalidOperationException>(() => workflow.Execute("register"));
            Assert.Throws<InvalidOperationException>(() => workflow.Execute("freeAuditory"));
            var missing = ChairFixture.Frame(time + .025, distance, lt, rt, false);
            missing.Find("fixture-3").valid = false;
            workflow.Tick(missing, time + .025, true, new FeedbackSettings(), .1f);
            Assert.That(output.enabled, Is.False);
            time += .05;
            Tick();
            Hold(.2);
            Assert.That(workflow.Stage, Is.EqualTo("Free"));
            workflow.Execute("cancel");
            Assert.That(output.enabled, Is.False);
            Assert.That(workflow.Stage, Is.EqualTo("FreeStopping"));
            Hold(2.3);
            Assert.That(workflow.Stage, Is.EqualTo("Result"));
            Assert.That(closed, Is.Zero);
            Assert.That(workflow.View.directory, Is.Empty);
            CollectionAssert.AreEquivalent(before, Files());
        }

        [Test]
        public void FreeInterruptionNeverResumesAndRequiresRegistrationAfterReconnection()
        {
            Calibrate();
            Hold(2.3);
            workflow.Execute("freeVisual");
            Hold(5.2);
            workflow.Interrupt("application_pause");
            Assert.That(output.enabled, Is.False);
            Hold(3);
            Assert.That(workflow.Stage, Is.EqualTo("Result"));
            Hold(10);
            Assert.That(workflow.Stage, Is.EqualTo("Result"));
            wizard.Calibration.Invalidate("critical_device_reconnected");
            Assert.Throws<InvalidOperationException>(() => workflow.Execute("freeVisual"));
        }

        [Test]
        public void AudioInspectionDoesNotRequireTrackersButVisualRequiresAlignment()
        {
            time = 1;
            workflow.Tick(new PoseFrame { time = 1 }, 1, true, new FeedbackSettings(), .1f, false);
            workflow.Execute("feedback");
            Assert.That(workflow.View.actions.Single(a => a.id == "check.audio").enabled, Is.True);
            Assert.That(
                workflow.View.actions.Single(a => a.id == "check.visual").enabled,
                Is.False
            );
            workflow.Execute("check.audio");
            workflow.Execute("next");
            Hold(8);
            workflow.Execute("yes");
            Assert.That(workflow.Stage, Is.EqualTo("Result"));
            Assert.That(workflow.Mode, Is.EqualTo("feedback"));
        }

        [Test]
        public void AlignDisplayIsOfferedConsistentlyAcrossScreens()
        {
            Assert.That(
                PreparationWorkflow.Preview("Home").actions.Select(a => a.id),
                Does.Contain("alignDisplay")
            );
            Assert.That(
                PreparationWorkflow.Preview("FeedbackMenu").actions.Select(a => a.id),
                Does.Contain("alignDisplay")
            );
            Assert.That(
                PreparationWorkflow.Preview("FreeMenu").actions.Select(a => a.id),
                Does.Contain("alignDisplay")
            );
            Assert.That(
                PreparationWorkflow.Preview("VisualReady").actions.Select(a => a.id),
                Does.Contain("alignDisplay")
            );
            Assert.That(
                PreparationWorkflow.Preview("AudioReady").actions.Select(a => a.id),
                Does.Not.Contain("alignDisplay")
            );
        }

        static PoseFrame CourseFrame(double t, Vector3 chassis)
        {
            var frame = new PoseFrame { time = t };
            void Add(int role, Vector3 pos) =>
                frame.poses.Add(
                    new TrackerPose
                    {
                        key = "fixture-" + role,
                        runtimeDeviceId = 100 + role,
                        position = pos,
                        rotation = Quaternion.identity,
                        valid = true,
                        acquiredTime = t,
                        inputSystemTime = t,
                    }
                );
            Add(2, new Vector3(-.38f, .32f, 0));
            Add(3, new Vector3(.38f, .32f, 0));
            Add(4, chassis);
            return frame;
        }

        void HoldCourse(double seconds, Vector3 from, Vector3 to)
        {
            int n = (int)Math.Ceiling(seconds / .025);
            for (int i = 1; i <= n; i++)
            {
                time += .025;
                var pos = Vector3.Lerp(from, to, (float)i / n);
                workflow.Tick(CourseFrame(time, pos), time, true, new FeedbackSettings(), .1f);
            }
        }

        [Test]
        public void CourseSetupRequiresRegistration()
        {
            Assert.That(() => workflow.Execute("course"), Throws.InvalidOperationException);
        }

        [Test]
        public void CourseSetupCapturesMarkersWithChassisTrackerAndWritesRecord()
        {
            Calibrate();
            Assert.That(workflow.View.entries.Select(e => e.id), Does.Contain("course"));
            workflow.Execute("course");
            Assert.That(workflow.Stage, Is.EqualTo("CourseReady"));
            workflow.Execute("next");
            Assert.That(workflow.Stage, Is.EqualTo("CourseMark1"));
            var field = CourseDefinition
                .Default()
                .Select(m => new Vector2((float)m.fieldX, (float)m.fieldZ))
                .ToArray();
            double angle = Math.PI / 6;
            var offset = new Vector2(1.5f, -2f);
            var current = new Vector3(.07f, .85f, -.15f);
            for (int m = 0; m < 3; m++)
            {
                var d = field[m] - offset;
                float c = (float)Math.Cos(-angle),
                    s = (float)Math.Sin(-angle);
                var target = new Vector3(
                    c * d.x - s * d.y,
                    .1f,
                    s * d.x + c * d.y
                );
                HoldCourse(.6, current, target);
                HoldCourse(2.6, target, target);
                Assert.That(
                    workflow.Stage,
                    Is.EqualTo(m < 2 ? "CourseMark" + (m + 2) : "Result"),
                    workflow.View.problem + workflow.View.technicalProblem
                );
                current = target;
            }
            Assert.That(workflow.View.courseReady, Is.True);
            var recordPath = Path.Combine(workflow.View.directory, "course.json");
            Assert.That(File.Exists(recordPath), Is.True);
            var record = JsonUtility.FromJson<CourseSetupRecord>(
                File.ReadAllText(recordPath)
            );
            Assert.That(record.trackerKey, Is.EqualTo("fixture-4"));
            Assert.That(record.residualsM.Max(), Is.LessThan(.01));
            Assert.That(record.previousDriftRmsM, Is.EqualTo(-1));
            Assert.That(File.Exists(Path.Combine(folder, "course-setup-latest.json")), Is.True);
            // The marker height is kept so the course line can be drawn at
            // floor level, and the record is available for drawing until
            // the tracking space moves.
            Assert.That(record.FloorY, Is.EqualTo(.1).Within(.01));
            Assert.That(workflow.CourseRecord, Is.Not.Null);
            // The result screen shows the line for checking. Toggling it
            // cycles both shapes and hidden, without touching the PC task
            // selection or any other preparation item.
            Assert.That(workflow.CoursePreviewTask, Is.EqualTo(StudyTask.Straight));
            Assert.That(
                workflow.View.actions.Single(a => a.id == "courseLine").label,
                Is.EqualTo("コース線：線課題")
            );
            var entriesBefore = workflow.View.entries
                .Select(e => e.id + ":" + e.enabled)
                .ToArray();
            workflow.Execute("courseLine");
            Assert.That(workflow.CoursePreviewTask, Is.EqualTo(StudyTask.FigureEight));
            Assert.That(
                workflow.View.actions.Single(a => a.id == "courseLine").label,
                Is.EqualTo("コース線：8の字")
            );
            workflow.Execute("courseLine");
            Assert.That(workflow.CoursePreviewTask, Is.EqualTo(StudyTask.None));
            Assert.That(
                workflow.View.actions.Single(a => a.id == "courseLine").label,
                Is.EqualTo("コース線：非表示")
            );
            Assert.That(
                workflow.View.entries.Select(e => e.id + ":" + e.enabled).ToArray(),
                Is.EqualTo(entriesBefore)
            );
            Assert.That(
                workflow.View.actions.Where(a => a.id != "courseLine").All(a => a.enabled),
                Is.True
            );
            // Leaving the result screen hides the line; home can show it
            // again on request, and other items stay selectable.
            workflow.Execute("courseLine");
            Assert.That(workflow.CoursePreviewTask, Is.EqualTo(StudyTask.Straight));
            workflow.Execute("home");
            Assert.That(workflow.CoursePreviewTask, Is.EqualTo(StudyTask.None));
            Assert.That(
                workflow.View.actions.Select(a => a.id),
                Does.Contain("courseLine")
            );
            workflow.Execute("courseLine");
            Assert.That(workflow.CoursePreviewTask, Is.EqualTo(StudyTask.Straight));
            workflow.Execute("wait");
            Assert.That(workflow.Stage, Is.EqualTo("Waiting"));
            Assert.That(workflow.CoursePreviewTask, Is.EqualTo(StudyTask.None));
            workflow.InvalidateCourse();
            Assert.That(workflow.CourseRecord, Is.Null);
            Assert.That(workflow.View.courseReady, Is.False);
        }

        void RunCourseSetup(params Vector3[] targets)
        {
            workflow.Execute("course");
            workflow.Execute("next");
            var current = new Vector3(.07f, .85f, -.15f);
            foreach (var target in targets)
            {
                HoldCourse(.6, current, target);
                HoldCourse(2.6, target, target);
                current = target;
            }
            Assert.That(
                workflow.Stage,
                Is.EqualTo("Result"),
                workflow.View.problem + workflow.View.technicalProblem
            );
        }

        [Test]
        public void CourseSetupOverResidualLimitIsNotSavedAndKeepsPreviousRecord()
        {
            Directory.CreateDirectory(folder);
            var latest = Path.Combine(folder, "course-setup-latest.json");
            File.WriteAllText(latest, "previous-good-record");
            Calibrate();
            // M1 placed 9 cm off in z: the largest residual is 6 cm.
            RunCourseSetup(
                new Vector3(0, .1f, .09f),
                new Vector3(3, .1f, 1),
                new Vector3(-3, .1f, 1)
            );
            Assert.That(workflow.View.courseReady, Is.False);
            Assert.That(workflow.CourseRecord, Is.Null);
            Assert.That(File.ReadAllText(latest), Is.EqualTo("previous-good-record"));
            Assert.That(
                File.Exists(Path.Combine(workflow.View.directory, "course.json")),
                Is.False
            );
            Assert.That(workflow.View.instruction, Does.Contain("残差 M1 6.0 cm"));
            Assert.That(
                workflow.View.instruction,
                Does.Contain("マーカーを置き直してください")
            );
            Assert.That(
                workflow.View.actions.Select(a => a.id),
                Does.Not.Contain("courseLine")
            );
            // Placing the markers again from the result screen works.
            workflow.Execute("course");
            Assert.That(workflow.Stage, Is.EqualTo("CourseReady"));
        }

        [Test]
        public void CourseSetupWithinResidualLimitIsSaved()
        {
            Calibrate();
            // M1 placed 7.4 cm off in z: the largest residual is about 4.9 cm,
            // within the 5 cm limit.
            RunCourseSetup(
                new Vector3(0, .1f, .074f),
                new Vector3(3, .1f, 1),
                new Vector3(-3, .1f, 1)
            );
            Assert.That(workflow.View.courseReady, Is.True);
            var record = JsonUtility.FromJson<CourseSetupRecord>(
                File.ReadAllText(Path.Combine(folder, "course-setup-latest.json"))
            );
            Assert.That(record.residualsM.Max(), Is.EqualTo(.0493).Within(.001));
            Assert.That(CourseSetupRecord.MaxResidualM, Is.EqualTo(.05));
            Assert.That(
                File.Exists(Path.Combine(workflow.View.directory, "course.json")),
                Is.True
            );
        }

        [Test]
        public void CourseSetupCapturesDespiteTrackerJitterAndWheelMovement()
        {
            Calibrate();
            workflow.Execute("course");
            workflow.Execute("next");
            var start = new Vector3(.07f, .85f, -.15f);
            var target = new Vector3(1.2f, .1f, .4f);
            HoldCourse(.6, start, target);
            // Slow drift must not be captured as a marker position.
            HoldCourse(3, target, target + new Vector3(.09f, 0, 0));
            Assert.That(workflow.Stage, Is.EqualTo("CourseMark1"));
            // Millimetre jitter on the chassis tracker and movement of the
            // wheel trackers left on the chair must not block the capture.
            var rest = target + new Vector3(.09f, 0, 0);
            for (int i = 0; i < 120; i++)
            {
                time += .025;
                var jitter = new Vector3(
                    i % 2 == 0 ? .008f : -.008f,
                    i % 3 == 0 ? .006f : -.004f,
                    i % 2 == 0 ? -.007f : .007f
                );
                var frame = CourseFrame(time, rest + jitter);
                frame.Find("fixture-2").position += new Vector3(0, .01f * (i % 5), 0);
                frame.Find("fixture-3").rotation = Quaternion.Euler(i * 3, 0, 0);
                workflow.Tick(frame, time, true, new FeedbackSettings(), .1f);
            }
            Assert.That(workflow.Stage, Is.EqualTo("CourseMark2"));
        }

        [Test]
        public void WristConfirmsDespiteTrackerJitterAndChairSway()
        {
            // Reach the left-wrist stage through registration.
            workflow.Execute("start");
            Hold(2.3);
            Ready("ForwardReady");
            Move(1, .6, .6);
            Ready("BackwardReady");
            Move(0, 0, 0);
            workflow.Execute("next");
            Ready("WristLeftReady");
            // Millimetre jitter on every tracker, alternating each frame:
            // per-frame speed exceeds the old stillness threshold, so the
            // old judgement reset forever.
            Vector3 Jitter(int i) =>
                new Vector3(
                    i % 2 == 0 ? .008f : -.008f,
                    i % 3 == 0 ? .006f : -.004f,
                    i % 2 == 0 ? -.007f : .007f
                );
            for (int i = 1; i <= 20; i++)
            {
                time += .025;
                TickWrist(.25 * i / 20, 0, Jitter, i);
            }
            for (int i = 0; i < 160 && workflow.Stage == "WristLeft"; i++)
            {
                time += .025;
                TickWrist(.25, 0, Jitter, i);
            }
            Assert.That(workflow.Stage, Is.EqualTo("WristRightReady"), workflow.View.problem);
            Assert.That(wizard.Calibration.roles[0].key, Is.EqualTo("fixture-0"));
        }

        [Test]
        public void SlowlyMovingWristDoesNotConfirm()
        {
            workflow.Execute("start");
            Hold(2.3);
            Ready("ForwardReady");
            Move(1, .6, .6);
            Ready("BackwardReady");
            Move(0, 0, 0);
            workflow.Execute("next");
            Ready("WristLeftReady");
            // Raise past the movement threshold, then keep drifting up
            // slowly: the window samples spread beyond 2 cm from their
            // mean, so this must not confirm as still.
            for (int i = 1; i <= 20; i++)
            {
                time += .025;
                TickWrist(.25 * i / 20, 0);
            }
            for (int i = 1; i <= 160; i++)
            {
                time += .025;
                TickWrist(.25 + .05 * i * .025, 0);
            }
            Assert.That(workflow.Stage, Is.EqualTo("WristLeft"));
            // Stopping after the drift confirms.
            double lift = .25 + .05 * 160 * .025;
            for (int i = 0; i < 160 && workflow.Stage == "WristLeft"; i++)
            {
                time += .025;
                TickWrist(lift, 0);
            }
            Assert.That(workflow.Stage, Is.EqualTo("WristRightReady"), workflow.View.problem);
        }

        [Test]
        public void RegisteredStillnessIgnoresWristsButRequiresEveryCriticalDevice()
        {
            Calibrate();
            for (int i = 0; i < 100; i++)
            {
                time += .025;
                workflow.Tick(
                    ChairFixture.Frame(time, distance, lt, rt, true),
                    time,
                    true,
                    new FeedbackSettings(),
                    .1f
                );
            }
            Assert.That(
                workflow.TrackedStill,
                Is.True,
                "Moving wrists must not block positioning."
            );
            time += .025;
            lt += .02;
            workflow.Tick(
                ChairFixture.Frame(time, distance, lt, rt, true),
                time,
                true,
                new FeedbackSettings(),
                .1f
            );
            Assert.That(
                workflow.TrackedStill,
                Is.False,
                "One rotating wheel must not be outvoted."
            );
        }

        [Test]
        public void MissingTrackingCanReturnToPreparationOnlyAfterExplicitStopConfirmation()
        {
            Calibrate();
            Hold(2.3);
            var before = Files();
            workflow.Execute("freeVisual");
            Hold(3.2);
            workflow.Execute("cancel");
            for (int i = 0; i < 100; i++)
            {
                time += .025;
                var missing = ChairFixture.Frame(time, distance, lt, rt, false);
                missing.Find("fixture-2").valid = false;
                workflow.Tick(missing, time, true, new FeedbackSettings(), .1f);
            }
            Assert.That(workflow.Stage, Is.EqualTo("FreeStopping"));
            Assert.That(output.enabled, Is.False);
            Assert.That(workflow.View.canConfirmStopped, Is.True);
            workflow.Execute("confirmStopped");
            Assert.That(workflow.Stage, Is.EqualTo("Result"));
            Assert.That(workflow.View.safeToShowPanel, Is.True);
            Assert.That(workflow.View.stopConfirmedManually, Is.True);
            Assert.That(workflow.TrackedStill, Is.False);
            Assert.Throws<InvalidOperationException>(() => workflow.Execute("freeVisual"));
            CollectionAssert.AreEquivalent(before, Files());
            time += .025;
            distance += .05;
            Tick();
            time += .025;
            distance += .05;
            Tick();
            Assert.That(
                workflow.View.safeToShowPanel,
                Is.False,
                "New motion revokes manual confirmation."
            );
            Hold(2.3);
            Assert.That(
                workflow.Stage,
                Is.EqualTo("Result"),
                "Tracking recovery must not resume feedback."
            );
            workflow.Execute("freeVisual");
            Assert.That(workflow.Stage, Is.EqualTo("Countdown"));
        }

        [Test]
        public void ManualStopCannotBypassAnActiveRunOrCompleteAnInterruptedCheck()
        {
            Assert.Throws<InvalidOperationException>(() => workflow.Execute("confirmStopped"));
            workflow.Execute("register");
            string path = workflow.View.directory;
            Assert.Throws<InvalidOperationException>(() => workflow.Execute("confirmStopped"));
            workflow.Interrupt("fixture_missing");
            workflow.Tick(null, time + .1, true, new FeedbackSettings(), .1f);
            workflow.Execute("confirmStopped");
            Assert.That(workflow.Stage, Is.EqualTo("Result"));
            Assert.That(
                File.ReadAllText(Path.Combine(path, "closed.json")),
                Does.Contain("\"check_complete\":false")
            );
            Assert.That(workflow.View.safeToShowPanel, Is.True);
            Assert.That(
                workflow.View.results.Single(r => r.id == "roles").status,
                Is.EqualTo("pending")
            );
        }

        [Test]
        public void CancelledMotionCheckCanReturnWithoutRewritingItsClosedRecord()
        {
            Calibrate();
            workflow.Execute("check.forward");
            workflow.Execute("next");
            Hold(3.2);
            time += .025;
            var frame = ChairFixture.Frame(time, distance, lt, rt, false);
            frame.Find("fixture-2").valid = false;
            workflow.Tick(frame, time, true, new FeedbackSettings(), .1f);
            workflow.Execute("cancel");
            Assert.That(workflow.Stage, Is.EqualTo("Result"));
            Assert.That(workflow.View.canConfirmStopped, Is.True);
            var before = Files();
            workflow.Execute("confirmStopped");
            Assert.That(workflow.View.safeToShowPanel, Is.True);
            Assert.That(workflow.View.canConfirmStopped, Is.False);
            CollectionAssert.AreEquivalent(before, Files());
        }
    }
}
