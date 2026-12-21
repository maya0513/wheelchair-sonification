using System;
using System.IO;
using System.Linq;
using UnityEngine;

namespace WheelchairSonification.Runtime
{
    // One course marker: its fixed position on the field and, per setup, the
    // position measured in the current tracking space. Field and tracking
    // ground-plane coordinates are in metres (x = right, z = forward in each
    // frame); trackingY is the measured height, kept so the course line can
    // be drawn at floor level. Records written before the line was drawn in
    // the headset have no trackingY and read back as 0.
    [Serializable]
    public sealed class CourseMarkerPoint
    {
        public string id;
        public double fieldX,
            fieldZ,
            trackingX,
            trackingY,
            trackingZ;
    }

    // The saved result of one course setup. The transform maps tracking-space
    // ground points to field coordinates: field = R * tracking + t, with
    // R = (cos, -sin; sin, cos). previousDriftRmsM is -1 when there is no
    // earlier record to compare against.
    [Serializable]
    public sealed class CourseSetupRecord
    {
        public const string FileName = "course.json";
        public const string LatestFileName = "course-setup-latest.json";
        // A setup whose largest marker residual exceeds this is not saved,
        // so a misplaced marker cannot overwrite the previous good record.
        public const double MaxResidualM = .05;
        public int version = 1;
        public string createdUtc,
            trackerKey,
            definitionSource;
        public CourseMarkerPoint[] markers;
        public double cos,
            sin,
            tx,
            tz;
        public double[] residualsM;
        public double previousDriftRmsM = -1;

        public Vector2 Apply(Vector2 tracking) =>
            new Vector2(
                (float)(cos * tracking.x - sin * tracking.y + tx),
                (float)(sin * tracking.x + cos * tracking.y + tz)
            );

        // Field point back into tracking space, for drawing the course.
        public Vector2 InverseApply(Vector2 field)
        {
            double x = field.x - tx,
                z = field.y - tz;
            return new Vector2((float)(cos * x + sin * z), (float)(-sin * x + cos * z));
        }

        // Floor height in tracking space: the mean height of the tracker
        // resting flat on the three markers.
        public double FloorY => markers.Average(m => m.trackingY);

        public static CourseSetupRecord LoadLatest(string root)
        {
            try
            {
                var path = Path.Combine(root, LatestFileName);
                if (!File.Exists(path))
                    return null;
                var record = JsonUtility.FromJson<CourseSetupRecord>(File.ReadAllText(path));
                if (
                    record == null
                    || record.markers == null
                    || record.markers.Length != 3
                    || !double.IsFinite(record.cos)
                    || !double.IsFinite(record.sin)
                    || !double.IsFinite(record.tx)
                    || !double.IsFinite(record.tz)
                    || Math.Abs(record.cos * record.cos + record.sin * record.sin - 1) > .01
                    || record.residualsM == null
                    || record.residualsM.Length != 3
                    || record.residualsM.Any(r => !double.IsFinite(r))
                    || record.markers.Any(m =>
                        m == null
                        || !double.IsFinite(m.fieldX)
                        || !double.IsFinite(m.fieldZ)
                        || !double.IsFinite(m.trackingX)
                        || !double.IsFinite(m.trackingY)
                        || !double.IsFinite(m.trackingZ)
                    )
                )
                    return null;
                return record;
            }
            catch
            {
                return null;
            }
        }
    }

    [Serializable]
    public sealed class CourseDefinitionFile
    {
        public CourseMarkerPoint[] markers;
    }

    // The field coordinates of the three fixed markers. The course is a
    // stadium: two 4 m straights joined by semicircles of radius 1 m. The
    // origin is the start point at the middle of one straight, x runs along
    // the straights in the start direction, and z runs across to the other
    // straight. M2 and M3 are the semicircle apexes. To move the course
    // without an app update, write course-definition.json (same shape as
    // CourseDefinitionFile) into the storage root to override these values.
    public static class CourseDefinition
    {
        public static readonly string[] MarkerIds = { "M1", "M2", "M3" };
        public static readonly string[] MarkerNames = { "スタート地点", "右端", "左端" };

        public static CourseMarkerPoint[] Default() =>
            new[]
            {
                new CourseMarkerPoint { id = "M1", fieldX = 0, fieldZ = 0 },
                new CourseMarkerPoint { id = "M2", fieldX = 3, fieldZ = 1 },
                new CourseMarkerPoint { id = "M3", fieldX = -3, fieldZ = 1 },
            };

        public static CourseMarkerPoint[] Load(string root, out string source)
        {
            source = "default";
            var path = Path.Combine(root, "course-definition.json");
            if (!File.Exists(path))
                return Default();
            CourseDefinitionFile parsed;
            try
            {
                parsed = JsonUtility.FromJson<CourseDefinitionFile>(File.ReadAllText(path));
            }
            catch (Exception e)
            {
                throw new InvalidOperationException("コース定義ファイルを読めませんでした。", e);
            }
            var markers = parsed?.markers;
            if (markers == null || markers.Length != 3)
                throw new InvalidOperationException(
                    "コース定義ファイルにはマーカー3点が必要です。"
                );
            for (int i = 0; i < 3; i++)
            {
                if (
                    markers[i] == null
                    || markers[i].id != MarkerIds[i]
                    || !double.IsFinite(markers[i].fieldX)
                    || !double.IsFinite(markers[i].fieldZ)
                )
                    throw new InvalidOperationException(
                        "コース定義ファイルのマーカー " + MarkerIds[i] + " を確認してください。"
                    );
            }
            double area =
                0.5
                * Math.Abs(
                    (markers[1].fieldX - markers[0].fieldX)
                        * (markers[2].fieldZ - markers[0].fieldZ)
                        - (markers[2].fieldX - markers[0].fieldX)
                            * (markers[1].fieldZ - markers[0].fieldZ)
                );
            if (area < 0.5)
                throw new InvalidOperationException(
                    "コース定義のマーカー3点が一直線に近いため、位置合わせできません。"
                );
            source = "file";
            return markers;
        }
    }

    public static class CourseGeometry
    {
        // Least-squares 2D rigid transform (rotation + translation, no scale)
        // mapping tracking points onto field points, plus per-marker residuals.
        public static void Fit(
            Vector2[] field,
            Vector2[] tracking,
            out double cos,
            out double sin,
            out double tx,
            out double tz,
            out double[] residualsM
        )
        {
            Vector2 fc = Vector2.zero,
                tc = Vector2.zero;
            for (int i = 0; i < field.Length; i++)
            {
                fc += field[i];
                tc += tracking[i];
            }
            fc /= field.Length;
            tc /= tracking.Length;
            double cross = 0,
                dot = 0;
            for (int i = 0; i < field.Length; i++)
            {
                Vector2 f = field[i] - fc,
                    t = tracking[i] - tc;
                cross += t.x * f.y - t.y * f.x;
                dot += t.x * f.x + t.y * f.y;
            }
            double angle = Math.Atan2(cross, dot);
            cos = Math.Cos(angle);
            sin = Math.Sin(angle);
            tx = fc.x - (cos * tc.x - sin * tc.y);
            tz = fc.y - (sin * tc.x + cos * tc.y);
            residualsM = new double[field.Length];
            for (int i = 0; i < field.Length; i++)
            {
                double x = cos * tracking[i].x - sin * tracking[i].y + tx,
                    z = sin * tracking[i].x + cos * tracking[i].y + tz;
                double dx = x - field[i].x,
                    dz = z - field[i].y;
                residualsM[i] = Math.Sqrt(dx * dx + dz * dz);
            }
        }

        // How far off the field points land when new tracking points are mapped
        // through an earlier setup's transform: the practical answer to "can
        // the previous setup be reused after a restart".
        public static double DriftRms(
            CourseSetupRecord previous,
            Vector2[] tracking,
            Vector2[] field
        )
        {
            double sum = 0;
            for (int i = 0; i < field.Length; i++)
            {
                Vector2 mapped = previous.Apply(tracking[i]);
                sum += (mapped - field[i]).sqrMagnitude;
            }
            return Math.Sqrt(sum / field.Length);
        }
    }
}
