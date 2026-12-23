using System;
using System.Collections.Generic;
using UnityEngine;
using WheelchairSonification.Core;

namespace WheelchairSonification.Runtime
{
    // The course line shown in the headset instead of tape on the floor.
    // Field coordinates follow CourseDefinition: the origin is the line-task
    // start, x runs along the straights, and z runs across to the other
    // straight. Vector2 values here carry (x, z) in metres. The shapes match
    // research/implementation/line-reference.csv and figure8-reference.csv,
    // sampled more finely so the drawn band does not cut the curves.
    // The line defines the task, so it is shown to every group in every
    // phase; it is not feedback.
    public static class CourseLineGeometry
    {
        public const float WidthM = .05f;
        public const float LiftM = .01f;
        public const float StartLengthM = .6f;
        public const float StartWidthM = .08f;

        // Light sky blue, in the spirit of Wii Sports Resort action accents.
        // The visual-feedback bars and the UI blue are the dark blue
        // (21, 92, 179), so this is the same family at roughly twice the
        // luminance; the controller pointer is the greener cyan
        // (0.1, 0.8, 0.8) and only appears with the panel, never while
        // driving. The start bar is amber so the start point reads at a
        // glance against both the line and a grey carpet.
        public static readonly Color LineColor = new Color(.25f, .65f, 1f, 1f);
        public static readonly Color StartColor = new Color(1f, .75f, .1f, 1f);

        // Which course to draw, or None to draw nothing. A course measured
        // in this app session is required: after a restart the tracking
        // space may have moved, so an earlier record must not be drawn.
        // While markers are being re-measured the old line is hidden so it
        // cannot mislead placement. On the preparation screens (no trial
        // recording) the shape chosen there is drawn for checking, even
        // when the PC selection is rest or no task, and choosing hidden
        // there hides it outright so it cannot interfere with other
        // preparation items; during a trial the selected task rules.
        public static StudyTask VisibleTask(
            StudyPhase phase,
            StudyTask task,
            bool hasCourseRecord,
            bool courseSetupInProgress,
            StudyTask preparationTask = StudyTask.None,
            bool preparationHidden = false
        )
        {
            if (!hasCourseRecord || courseSetupInProgress)
                return StudyTask.None;
            // The figure-eight line is not drawn; only the line task
            // shows its course line.
            if (task == StudyTask.FigureEight || preparationTask == StudyTask.FigureEight)
                return StudyTask.None;
            if (preparationTask != StudyTask.None)
                return preparationTask;
            if (preparationHidden)
                return StudyTask.None;
            if (phase == StudyPhase.Rest || task == StudyTask.None)
                return StudyTask.None;
            return task;
        }

        // Closed centreline of the course in field coordinates, in driving
        // order, without repeating the first point at the end.
        public static Vector2[] FieldPoints(StudyTask task)
        {
            var points = new List<Vector2>();
            void Add(Vector2 point)
            {
                if (points.Count == 0 || Vector2.Distance(points[points.Count - 1], point) > 1e-4f)
                    points.Add(point);
            }
            void Arc(Vector2 center, float fromDegrees, float toDegrees)
            {
                float step = toDegrees > fromDegrees ? 7.5f : -7.5f;
                for (float angle = fromDegrees; ; angle += step)
                {
                    float radians = angle * Mathf.Deg2Rad;
                    Add(center + new Vector2(Mathf.Cos(radians), Mathf.Sin(radians)));
                    if (Mathf.Abs(angle - toDegrees) < .01f)
                        break;
                }
            }
            if (task == StudyTask.Straight)
            {
                // Stadium: two 4 m straights joined by semicircles of
                // radius 1 m centred at (±2, 1). Start at the origin,
                // driving in +x.
                Add(new Vector2(0, 0));
                Add(new Vector2(2, 0));
                Arc(new Vector2(2, 1), -90, 90);
                Add(new Vector2(-2, 2));
                Arc(new Vector2(-2, 1), 90, 270);
            }
            else if (task == StudyTask.FigureEight)
            {
                // Two 240-degree arcs of radius 1 m centred at (±2, 1),
                // joined by the two tangent diagonals that cross at (0, 1).
                // Start at the right end (3, 1), driving in +z.
                Add(new Vector2(3, 1));
                Arc(new Vector2(2, 1), 0, 120);
                Arc(new Vector2(-2, 1), -60, -300);
                Arc(new Vector2(2, 1), -120, 0);
            }
            else
                throw new ArgumentException("コースのある課題を選んでください。");
            if (points.Count > 1 && Vector2.Distance(points[0], points[points.Count - 1]) <= 1e-4f)
                points.RemoveAt(points.Count - 1);
            return points.ToArray();
        }

        // Start point and driving direction there, in field coordinates.
        public static (Vector2 point, Vector2 direction) StartPose(StudyTask task) =>
            task == StudyTask.Straight
                ? (new Vector2(0, 0), new Vector2(1, 0))
                : task == StudyTask.FigureEight
                    ? (new Vector2(3, 1), new Vector2(0, 1))
                    : throw new ArgumentException("コースのある課題を選んでください。");

        // Tracking-space centreline: the field shape through the inverse of
        // the course-setup transform, at the measured floor height plus a
        // small lift so it does not z-fight the floor in passthrough.
        public static Vector3[] TrackingPoints(CourseSetupRecord record, StudyTask task)
        {
            float y = (float)record.FloorY + LiftM;
            var field = FieldPoints(task);
            var points = new Vector3[field.Length];
            for (int i = 0; i < field.Length; i++)
            {
                Vector2 tracking = record.InverseApply(field[i]);
                points[i] = new Vector3(tracking.x, y, tracking.y);
            }
            return points;
        }

        // Flat band of the given width along a closed centreline.
        public static (Vector3[] vertices, int[] triangles) Ribbon(
            Vector3[] centreline,
            float width
        )
        {
            int count = centreline.Length;
            var vertices = new Vector3[count * 2];
            for (int i = 0; i < count; i++)
            {
                Vector3 tangent =
                    centreline[(i + 1) % count] - centreline[(i - 1 + count) % count];
                tangent.y = 0;
                tangent.Normalize();
                Vector3 normal = new Vector3(-tangent.z, 0, tangent.x) * (width / 2);
                vertices[i * 2] = centreline[i] - normal;
                vertices[i * 2 + 1] = centreline[i] + normal;
            }
            var triangles = new int[count * 6];
            for (int i = 0; i < count; i++)
            {
                int next = (i + 1) % count;
                int at = i * 6;
                triangles[at] = i * 2;
                triangles[at + 1] = next * 2;
                triangles[at + 2] = i * 2 + 1;
                triangles[at + 3] = i * 2 + 1;
                triangles[at + 4] = next * 2;
                triangles[at + 5] = next * 2 + 1;
            }
            return (vertices, triangles);
        }

        public static (Vector3[] vertices, int[] triangles) LineMesh(
            CourseSetupRecord record,
            StudyTask task
        ) => Ribbon(TrackingPoints(record, task), WidthM);

        // Short bar across the line at the start point, raised a little
        // above the band so the overlap does not z-fight.
        public static (Vector3[] vertices, int[] triangles) StartMesh(
            CourseSetupRecord record,
            StudyTask task
        )
        {
            var (point, direction) = StartPose(task);
            Vector2 centre = record.InverseApply(point);
            // Rotate the field direction into tracking space (inverse
            // rotation, no translation for a direction).
            var forward = new Vector2(
                (float)(record.cos * direction.x + record.sin * direction.y),
                (float)(-record.sin * direction.x + record.cos * direction.y)
            );
            var across = new Vector2(-forward.y, forward.x);
            float y = (float)record.FloorY + LiftM + .002f;
            Vector3 Corner(float along, float side)
            {
                Vector2 at = centre + forward * along + across * side;
                return new Vector3(at.x, y, at.y);
            }
            var vertices = new[]
            {
                Corner(-StartWidthM / 2, -StartLengthM / 2),
                Corner(StartWidthM / 2, -StartLengthM / 2),
                Corner(StartWidthM / 2, StartLengthM / 2),
                Corner(-StartWidthM / 2, StartLengthM / 2),
            };
            return (vertices, new[] { 0, 1, 2, 0, 2, 3 });
        }
    }
}
