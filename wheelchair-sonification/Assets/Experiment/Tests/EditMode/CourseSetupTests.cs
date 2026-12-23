using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using WheelchairSonification.Core;
using WheelchairSonification.Runtime;

namespace WheelchairSonification.Tests
{
    public sealed class CourseSetupTests
    {
        static readonly Vector2[] Field =
        {
            new Vector2(0, 0),
            new Vector2(3, 1),
            new Vector2(-3, 1),
        };

        [Test]
        public void FitRecoversKnownRigidTransform()
        {
            double angle = Math.PI / 5;
            var offset = new Vector2(1.5f, -2f);
            float c = (float)Math.Cos(-angle),
                s = (float)Math.Sin(-angle);
            var tracking = Field
                .Select(f =>
                {
                    var d = f - offset;
                    return new Vector2(c * d.x - s * d.y, s * d.x + c * d.y);
                })
                .ToArray();
            CourseGeometry.Fit(
                Field,
                tracking,
                out double cos,
                out double sin,
                out double tx,
                out double tz,
                out double[] residuals
            );
            Assert.That(cos, Is.EqualTo(Math.Cos(angle)).Within(1e-4));
            Assert.That(sin, Is.EqualTo(Math.Sin(angle)).Within(1e-4));
            Assert.That(tx, Is.EqualTo(offset.x).Within(1e-3));
            Assert.That(tz, Is.EqualTo(offset.y).Within(1e-3));
            Assert.That(residuals.Max(), Is.LessThan(1e-3));
        }

        [Test]
        public void FitReportsResidualForNonRigidPoints()
        {
            var tracking = Field.Select(f => f + new Vector2(.2f, 0)).ToArray();
            tracking[1] += new Vector2(.3f, 0);
            CourseGeometry.Fit(
                Field,
                tracking,
                out _,
                out _,
                out _,
                out _,
                out double[] residuals
            );
            Assert.That(residuals.Max(), Is.GreaterThan(.05));
        }

        [Test]
        public void DriftMeasuresReuseError()
        {
            var previous = new CourseSetupRecord { cos = 1, sin = 0, tx = 0, tz = 0 };
            var tracking = Field.Select(f => f + new Vector2(.1f, 0)).ToArray();
            Assert.That(
                CourseGeometry.DriftRms(previous, tracking, Field),
                Is.EqualTo(.1).Within(1e-4)
            );
        }

        [Test]
        public void DefaultDefinitionIsUsedWithoutFile()
        {
            var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                var markers = CourseDefinition.Load(root, out var source);
                Assert.That(source, Is.EqualTo("default"));
                Assert.That(markers.Select(m => m.id), Is.EqualTo(new[] { "M1", "M2", "M3" }));
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        [Test]
        public void LoadLatestRejectsBrokenRecord()
        {
            var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                var record = new CourseSetupRecord
                {
                    cos = 0,
                    sin = 0,
                    tx = double.NaN,
                    residualsM = new[] { .001, .002 },
                    markers = CourseDefinition
                        .Default()
                        .Select(m => new CourseMarkerPoint
                        {
                            id = m.id,
                            fieldX = m.fieldX,
                            fieldZ = m.fieldZ,
                            trackingX = m.fieldX,
                            trackingZ = m.fieldZ,
                        })
                        .ToArray(),
                };
                File.WriteAllText(
                    Path.Combine(root, CourseSetupRecord.LatestFileName),
                    JsonUtility.ToJson(record)
                );
                Assert.That(CourseSetupRecord.LoadLatest(root), Is.Null);

                record.cos = 1;
                record.tx = 0;
                record.residualsM = new[] { .001, .002, .0015 };
                File.WriteAllText(
                    Path.Combine(root, CourseSetupRecord.LatestFileName),
                    JsonUtility.ToJson(record)
                );
                Assert.That(CourseSetupRecord.LoadLatest(root), Is.Not.Null);
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }


        static CourseSetupRecord Record(double angle, Vector2 offset, double floorY)
        {
            return new CourseSetupRecord
            {
                cos = Math.Cos(angle),
                sin = Math.Sin(angle),
                tx = offset.x,
                tz = offset.y,
                residualsM = new[] { .001, .002, .0015 },
                markers = CourseDefinition
                    .Default()
                    .Select(m => new CourseMarkerPoint
                    {
                        id = m.id,
                        fieldX = m.fieldX,
                        fieldZ = m.fieldZ,
                        trackingX = m.fieldX,
                        trackingY = floorY,
                        trackingZ = m.fieldZ,
                    })
                    .ToArray(),
            };
        }

        [Test]
        public void InverseApplyUndoesApply()
        {
            var record = Record(Math.PI / 5, new Vector2(1.5f, -2f), -1.1);
            foreach (var field in new[] { new Vector2(0, 0), new Vector2(3, 1), new Vector2(-2, 2) })
                Assert.That(
                    Vector2.Distance(record.Apply(record.InverseApply(field)), field),
                    Is.LessThan(1e-4f)
                );
        }

        [Test]
        public void StadiumMatchesReferenceShape()
        {
            var points = CourseLineGeometry.FieldPoints(StudyTask.Straight);
            Assert.That(points.Min(p => p.x), Is.EqualTo(-3).Within(1e-3));
            Assert.That(points.Max(p => p.x), Is.EqualTo(3).Within(1e-3));
            Assert.That(points.Min(p => p.y), Is.EqualTo(0).Within(1e-3));
            Assert.That(points.Max(p => p.y), Is.EqualTo(2).Within(1e-3));
            // Start, both apexes, and the far straight are on the line.
            foreach (
                var expected in new[]
                {
                    new Vector2(0, 0),
                    new Vector2(3, 1),
                    new Vector2(-3, 1),
                    new Vector2(0, 2),
                }
            )
            {
                float closest = float.MaxValue;
                for (int i = 0; i < points.Length; i++)
                    closest = Math.Min(
                        closest,
                        DistanceToSegment(
                            expected,
                            points[i],
                            points[(i + 1) % points.Length]
                        )
                    );
                Assert.That(closest, Is.LessThan(1e-3f), expected.ToString());
            }
            // Two 4 m straights and two semicircles of radius 1 m.
            Assert.That(Perimeter(points), Is.EqualTo(8 + 2 * Math.PI).Within(.01));
        }

        [Test]
        public void FigureEightMatchesReferenceShape()
        {
            var points = CourseLineGeometry.FieldPoints(StudyTask.FigureEight);
            Assert.That(points.Min(p => p.x), Is.EqualTo(-3).Within(1e-3));
            Assert.That(points.Max(p => p.x), Is.EqualTo(3).Within(1e-3));
            Assert.That(points.Min(p => p.y), Is.EqualTo(0).Within(1e-3));
            Assert.That(points.Max(p => p.y), Is.EqualTo(2).Within(1e-3));
            Assert.That(points[0], Is.EqualTo(new Vector2(3, 1)));
            // The diagonals cross at the centre (0, 1).
            float closest = float.MaxValue;
            for (int i = 0; i < points.Length; i++)
                closest = Math.Min(
                    closest,
                    DistanceToSegment(
                        new Vector2(0, 1),
                        points[i],
                        points[(i + 1) % points.Length]
                    )
                );
            Assert.That(closest, Is.LessThan(1e-3f));
            // Two 240-degree arcs and two diagonals of length sqrt(12).
            Assert.That(
                Perimeter(points),
                Is.EqualTo(8 * Math.PI / 3 + 2 * Math.Sqrt(12)).Within(.01)
            );
        }

        static double Perimeter(Vector2[] points)
        {
            double total = 0;
            for (int i = 0; i < points.Length; i++)
                total += Vector2.Distance(points[i], points[(i + 1) % points.Length]);
            return total;
        }

        static float DistanceToSegment(Vector2 point, Vector2 from, Vector2 to)
        {
            Vector2 along = to - from;
            float t = Mathf.Clamp01(Vector2.Dot(point - from, along) / along.sqrMagnitude);
            return Vector2.Distance(point, from + along * t);
        }

        [Test]
        public void TrackingPointsSitAtMeasuredFloorHeight()
        {
            var record = Record(0, Vector2.zero, -1.1);
            var points = CourseLineGeometry.TrackingPoints(record, StudyTask.Straight);
            Assert.That(
                points.All(p => Math.Abs(p.y - (-1.1f + CourseLineGeometry.LiftM)) < 1e-5f),
                Is.True
            );
            Assert.That(record.FloorY, Is.EqualTo(-1.1).Within(1e-9));
        }

        [Test]
        public void RibbonHasTapeWidthAroundCentreline()
        {
            var record = Record(Math.PI / 3, new Vector2(.5f, -.5f), 0);
            var (vertices, triangles) = CourseLineGeometry.LineMesh(record, StudyTask.FigureEight);
            var centreline = CourseLineGeometry.TrackingPoints(record, StudyTask.FigureEight);
            Assert.That(vertices.Length, Is.EqualTo(centreline.Length * 2));
            Assert.That(triangles.Length, Is.EqualTo(centreline.Length * 6));
            Assert.That(triangles.All(t => t >= 0 && t < vertices.Length), Is.True);
            for (int i = 0; i < centreline.Length; i++)
            {
                Assert.That(
                    Vector3.Distance(vertices[i * 2], vertices[i * 2 + 1]),
                    Is.EqualTo(CourseLineGeometry.WidthM).Within(1e-4f)
                );
                Assert.That(
                    Vector3.Distance((vertices[i * 2] + vertices[i * 2 + 1]) / 2, centreline[i]),
                    Is.LessThan(1e-4f)
                );
            }
        }

        [Test]
        public void StartBarCrossesTheLineAtTheStartPoint()
        {
            var record = Record(0, Vector2.zero, -1);
            var (lineVertices, _) = CourseLineGeometry.StartMesh(record, StudyTask.Straight);
            var centre = lineVertices.Aggregate(Vector3.zero, (sum, v) => sum + v) / 4;
            Assert.That(centre.x, Is.EqualTo(0).Within(1e-4));
            Assert.That(centre.z, Is.EqualTo(0).Within(1e-4));
            // Across the driving direction (+x), so the bar spans z.
            Assert.That(
                lineVertices.Max(v => v.z) - lineVertices.Min(v => v.z),
                Is.EqualTo(CourseLineGeometry.StartLengthM).Within(1e-4)
            );
            var (eightVertices, _) = CourseLineGeometry.StartMesh(
                record,
                StudyTask.FigureEight
            );
            var eightCentre = eightVertices.Aggregate(Vector3.zero, (sum, v) => sum + v) / 4;
            Assert.That(eightCentre.x, Is.EqualTo(3).Within(1e-4));
            Assert.That(eightCentre.z, Is.EqualTo(1).Within(1e-4));
            // Driving in +z at the right end, so the bar spans x.
            Assert.That(
                eightVertices.Max(v => v.x) - eightVertices.Min(v => v.x),
                Is.EqualTo(CourseLineGeometry.StartLengthM).Within(1e-4)
            );
        }

        [Test]
        public void LineShowsForEveryPhaseExceptRestAndSetup()
        {
            foreach (
                var phase in new[]
                {
                    StudyPhase.Preparation,
                    StudyPhase.Baseline,
                    StudyPhase.Training,
                    StudyPhase.ImmediateAssessment,
                }
            )
            foreach (var task in new[] { StudyTask.Straight, StudyTask.FigureEight })
            {
                // The figure-eight line is not drawn; only the line
                // task shows its course line.
                Assert.That(
                    CourseLineGeometry.VisibleTask(phase, task, true, false),
                    Is.EqualTo(
                        task == StudyTask.FigureEight ? StudyTask.None : task
                    )
                );
                // No course measured this session, or re-measuring now.
                Assert.That(
                    CourseLineGeometry.VisibleTask(phase, task, false, false),
                    Is.EqualTo(StudyTask.None)
                );
                Assert.That(
                    CourseLineGeometry.VisibleTask(phase, task, true, true),
                    Is.EqualTo(StudyTask.None)
                );
            }
            Assert.That(
                CourseLineGeometry.VisibleTask(
                    StudyPhase.Rest,
                    StudyTask.Straight,
                    true,
                    false
                ),
                Is.EqualTo(StudyTask.None)
            );
            Assert.That(
                CourseLineGeometry.VisibleTask(
                    StudyPhase.Baseline,
                    StudyTask.None,
                    true,
                    false
                ),
                Is.EqualTo(StudyTask.None)
            );
            // On the preparation screens the toggled shape shows for
            // checking even when the PC selection is rest or no task, but
            // never before a course is measured or while re-measuring.
            foreach (var shape in new[] { StudyTask.Straight })
            {
                Assert.That(
                    CourseLineGeometry.VisibleTask(
                        StudyPhase.Rest,
                        StudyTask.None,
                        true,
                        false,
                        shape
                    ),
                    Is.EqualTo(shape)
                );
                Assert.That(
                    CourseLineGeometry.VisibleTask(
                        StudyPhase.Rest,
                        StudyTask.None,
                        false,
                        false,
                        shape
                    ),
                    Is.EqualTo(StudyTask.None)
                );
                Assert.That(
                    CourseLineGeometry.VisibleTask(
                        StudyPhase.Rest,
                        StudyTask.None,
                        true,
                        true,
                        shape
                    ),
                    Is.EqualTo(StudyTask.None)
                );
            }
            // Choosing hidden on the preparation screens hides the line
            // even when the PC has a task selected.
            Assert.That(
                CourseLineGeometry.VisibleTask(
                    StudyPhase.Baseline,
                    StudyTask.Straight,
                    true,
                    false,
                    StudyTask.None,
                    true
                ),
                Is.EqualTo(StudyTask.None)
            );
        }

        [Test]
        public void LineColourIsDistinctFromFeedbackAndPointer()
        {
            var gaugeBlue = new Color32(21, 92, 179, 255);
            var pointerCyan = new Color(.1f, .8f, .8f, 1f);
            float Distance(Color a, Color b) =>
                Vector3.Distance(new Vector3(a.r, a.g, a.b), new Vector3(b.r, b.g, b.b));
            Assert.That(
                Distance(CourseLineGeometry.LineColor, gaugeBlue),
                Is.GreaterThan(.35f)
            );
            Assert.That(
                Distance(CourseLineGeometry.LineColor, pointerCyan),
                Is.GreaterThan(.25f)
            );
            // Brighter than the gauge bars so it reads on a grey carpet.
            Assert.That(
                CourseLineGeometry.LineColor.grayscale,
                Is.GreaterThan(((Color)gaugeBlue).grayscale + .2f)
            );
        }

        [Test]
        public void CourseScreensAppearInPreviews()
        {
            Assert.That(PreparationWorkflow.Preview("CourseReady").title, Is.EqualTo("コース設定"));
            Assert.That(
                PreparationWorkflow.Preview("CourseMark1").title,
                Is.EqualTo("コース設定 1／3")
            );
            var result = PreparationWorkflow.Preview("CourseResult");
            Assert.That(result.mode, Is.EqualTo("course"));
            Assert.That(result.courseReady, Is.True);
            Assert.That(result.instruction, Does.Contain("残差"));
            var rejected = PreparationWorkflow.Preview("CourseRejected");
            Assert.That(rejected.mode, Is.EqualTo("course"));
            Assert.That(rejected.courseReady, Is.False);
            Assert.That(
                rejected.instruction,
                Does.Contain("マーカーを置き直してください")
            );
            Assert.That(
                rejected.actions.Select(x => x.id),
                Does.Not.Contain("courseLine")
            );
            Assert.That(
                PreparationWorkflow.Preview("Home").entries.Select(e => e.id),
                Does.Contain("course")
            );
            // The shape toggle appears once a course exists.
            Assert.That(
                result.actions.Select(a => a.id),
                Does.Contain("courseLine")
            );
            Assert.That(
                PreparationWorkflow.Preview("Home").actions.Select(a => a.id),
                Does.Not.Contain("courseLine")
            );
        }

        [Test]
        public void HeadsetTimingCountsTwoLapsFromStartLineCrossings()
        {
            var timing = new TrialTiming();
            timing.StartCountdown(0, StudyTask.Straight, new Vector2(0, 0));
            Assert.That(timing.Update(2.9, new Vector2(0, 0), true), Is.Null);
            Assert.That(timing.Update(3.0, new Vector2(0, 0), true), Is.EqualTo("cue"));
            // Leaving and returning across the start line counts laps;
            // the initial position does not.
            Assert.That(timing.Update(4, new Vector2(1.5f, 0), true), Is.Null);
            Assert.That(timing.Update(10, new Vector2(-.1f, 0), true), Is.Null);
            Assert.That(timing.Update(10.1, new Vector2(.1f, 0), true), Is.EqualTo("lap"));
            Assert.That(timing.Update(12, new Vector2(1.5f, 0), true), Is.Null);
            Assert.That(timing.Update(20, new Vector2(-.1f, 0), true), Is.Null);
            Assert.That(timing.Update(20.2, new Vector2(.1f, 0), true), Is.EqualTo("goal"));
            Assert.That(timing.Seconds, Is.EqualTo(17.1).Within(.01));
        }
    }
}
