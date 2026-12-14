using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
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
            Assert.That(
                PreparationWorkflow.Preview("Home").entries.Select(e => e.id),
                Does.Contain("course")
            );
        }
    }
}
