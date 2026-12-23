using System;
using UnityEngine;
using WheelchairSonification.Core;

namespace WheelchairSonification.Runtime
{
    // Headset-side start cue and goal detection for evaluation sets.
    // The operator still starts the recording; this only schedules the
    // cue shown and sounded in the headset and watches the chassis
    // tracker cross the start line in field coordinates. A set is two
    // laps for both tasks. Crossing is armed only after the chair has
    // left the start area, so the initial position never counts, and
    // the crossing time is interpolated between samples.
    public sealed class TrialTiming
    {
        public enum State
        {
            Idle,
            Countdown,
            Running,
            Finished,
        }

        public State Current { get; private set; } = State.Idle;
        public StudyTask Task { get; private set; } = StudyTask.None;
        public int LapsRequired { get; private set; } = 2;
        public int LapsCompleted { get; private set; }
        public double CueAt { get; private set; }
        public double FinishedAt { get; private set; }
        public double Seconds =>
            Current == State.Finished ? FinishedAt - CueAt : 0;
        public double StartDistanceM { get; private set; } = -1;

        Vector2 startPoint;
        Vector2 startDirection;
        bool armed;
        bool hasPrevious;
        double previousTime;
        float previousAlong;
        Vector2 previousPosition;

        public void Reset()
        {
            Current = State.Idle;
            Task = StudyTask.None;
            LapsCompleted = 0;
            StartDistanceM = -1;
            armed = false;
            hasPrevious = false;
        }

        // Returns seconds remaining in the countdown, or -1 when not
        // counting down.
        public double CountdownRemaining(double now) =>
            Current == State.Countdown ? Math.Max(0, CueAt - now) : -1;

        public void StartCountdown(
            double now,
            StudyTask task,
            Vector2 fieldPosition,
            int laps = 2,
            double countdownSeconds = 3
        )
        {
            if (task != StudyTask.Straight && task != StudyTask.FigureEight)
                throw new ArgumentException("コースのある課題を選んでください。");
            if (Current == State.Countdown || Current == State.Running)
                throw new InvalidOperationException("既に計時中です。");
            Task = task;
            LapsRequired = laps;
            LapsCompleted = 0;
            (startPoint, startDirection) = CourseLineGeometry.StartPose(task);
            StartDistanceM = Vector2.Distance(fieldPosition, startPoint);
            CueAt = now + countdownSeconds;
            armed = false;
            hasPrevious = false;
            Current = State.Countdown;
        }

        // Feed chassis field positions. Returns "cue", "lap", or
        // "goal" on the sample where that happens, otherwise null.
        public string Update(double now, Vector2 fieldPosition, bool valid)
        {
            if (Current == State.Countdown)
            {
                if (now < CueAt)
                    return null;
                Current = State.Running;
                hasPrevious = false;
                return "cue";
            }
            if (Current != State.Running || !valid)
            {
                hasPrevious = false;
                return null;
            }
            float along = Vector2.Dot(fieldPosition - startPoint, startDirection);
            var across = new Vector2(-startDirection.y, startDirection.x);
            float lateral = Vector2.Dot(fieldPosition - startPoint, across);
            if (Vector2.Distance(fieldPosition, startPoint) > 1.0f)
                armed = true;
            string result = null;
            if (
                armed
                && hasPrevious
                && previousAlong < 0
                && along >= 0
                && Math.Abs(lateral) < .75f
            )
            {
                float span = along - previousAlong;
                double fraction = span > 0 ? -previousAlong / span : 0;
                double crossingAt = previousTime + (now - previousTime) * fraction;
                LapsCompleted++;
                armed = false;
                if (LapsCompleted >= LapsRequired)
                {
                    FinishedAt = crossingAt;
                    Current = State.Finished;
                    result = "goal";
                }
                else
                    result = "lap";
            }
            previousTime = now;
            previousAlong = along;
            previousPosition = fieldPosition;
            hasPrevious = true;
            return result;
        }
    }
}
