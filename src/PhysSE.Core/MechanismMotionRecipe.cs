using System;
using System.Collections.Generic;

namespace PhysSE.Core
{
    /// <summary>Position along a slider guide at a specified time before TempoScale is applied.</summary>
    [Serializable]
    public struct SliderKeyframe
    {
        public float TimeSec;
        public float PositionM;

        public SliderKeyframe(float timeSec, float positionM)
        {
            TimeSec = timeSec;
            PositionM = positionM;
        }
    }

    /// <summary>
    /// Optional, prescribed 1D motion of a single bounded slider. The positions are linearly
    /// interpolated; segment slope drives friction, and arriving at a stop with sufficient
    /// incoming speed drives contact. This does not simulate forces or rebound motion.
    /// </summary>
    [Serializable]
    public sealed class MechanismMotionRecipe
    {
        public const int MaxKeyframes = 64;
        public const float MinStep = 0.001f;

        public float MinPositionM = 0f;
        public float MaxPositionM = 0.3f;
        public float MinImpactSpeedMs = 0.05f;
        public List<SliderKeyframe> Keyframes = new List<SliderKeyframe>();

        /// <summary>RailSlide template. Timing and speeds are taken from motion; its arbitrary timed detent is disabled.</summary>
        public AtomicLayer Friction = new AtomicLayer { Kind = AtomicPrimitiveKind.RailSlide, Gain = 0.8f };

        /// <summary>MaterialImpact or MechLatch template; timing and incoming speed are determined by motion.</summary>
        public AtomicLayer EndContact = new AtomicLayer { Kind = AtomicPrimitiveKind.MaterialImpact, DurationSec = 0.12f, Gain = 0.8f };

        public MechanismMotionRecipe Clone()
        {
            return new MechanismMotionRecipe
            {
                MinPositionM = MinPositionM,
                MaxPositionM = MaxPositionM,
                MinImpactSpeedMs = MinImpactSpeedMs,
                Keyframes = Keyframes == null ? null : new List<SliderKeyframe>(Keyframes),
                Friction = Friction?.Clone(),
                EndContact = EndContact?.Clone()
            };
        }

        internal SliderTimeline Compile()
        {
            if (!MathEx.IsFinite(MinPositionM) || !MathEx.IsFinite(MaxPositionM) ||
                MinPositionM < -10f || MaxPositionM > 10f || MaxPositionM - MinPositionM < MinStep)
                throw new ArgumentException("sliderMotion limits must be within [-10, 10] m with at least 0.001 m between stops.");
            if (!MathEx.IsFinite(MinImpactSpeedMs) || MinImpactSpeedMs < 0f || MinImpactSpeedMs > 80f)
                throw new ArgumentException("sliderMotion.minImpactSpeedMs must be in [0, 80].");
            if (Keyframes == null || Keyframes.Count < 2 || Keyframes.Count > MaxKeyframes)
                throw new ArgumentException("sliderMotion.keyframes must have 2–64 entries.");
            if (Friction != null && Friction.Kind != AtomicPrimitiveKind.RailSlide)
                throw new ArgumentException("sliderMotion.friction must be RailSlide.");
            if (EndContact != null && EndContact.Kind != AtomicPrimitiveKind.MaterialImpact && EndContact.Kind != AtomicPrimitiveKind.MechLatch)
                throw new ArgumentException("sliderMotion.endContact must be MaterialImpact or MechLatch.");

            for (int i = 0; i < Keyframes.Count; i++)
            {
                var k = Keyframes[i];
                if (!MathEx.IsFinite(k.TimeSec) || k.TimeSec < 0f || k.TimeSec > 30f ||
                    (i > 0 && k.TimeSec - Keyframes[i - 1].TimeSec < MinStep - 0.000002f))
                    throw new ArgumentException("sliderMotion keyframes must have increasing times in [0, 30] s and be at least 0.001 s apart.");
                if (!MathEx.IsFinite(k.PositionM) || k.PositionM < MinPositionM || k.PositionM > MaxPositionM)
                    throw new ArgumentException("sliderMotion keyframe position lies outside the stop limits.");
            }

            var segments = new SliderTimeline.Segment[Keyframes.Count - 1];
            int firstMoving = -1, lastMoving = -1;
            float width = MaxPositionM - MinPositionM;
            for (int i = 0; i < segments.Length; i++)
            {
                var a = Keyframes[i];
                var b = Keyframes[i + 1];
                float delta = b.PositionM - a.PositionM;
                bool moving = delta != 0f;
                segments[i] = new SliderTimeline.Segment
                {
                    Start = a.TimeSec,
                    End = b.TimeSec,
                    Position01 = (a.PositionM - MinPositionM) / width,
                    Delta01 = delta / width,
                    SpeedMs = Math.Abs(delta) / (b.TimeSec - a.TimeSec),
                    ArrivesAtStop = (delta > 0f && b.PositionM == MaxPositionM) || (delta < 0f && b.PositionM == MinPositionM)
                };
                if (moving)
                {
                    if (firstMoving < 0) firstMoving = i;
                    lastMoving = i;
                }
            }

            // A continuous motion through waypoints is one friction run. Only true pauses reset
            // the fade envelope; subdividing a constant-speed segment should not add attacks.
            for (int i = 0; i < segments.Length;)
            {
                if (segments[i].SpeedMs == 0f) { i++; continue; }
                int end = i;
                while (end + 1 < segments.Length && segments[end + 1].SpeedMs > 0f) end++;
                for (int j = i; j <= end; j++)
                {
                    segments[j].RunStart = segments[i].Start;
                    segments[j].RunEnd = segments[end].End;
                }
                i = end + 1;
            }
            return new SliderTimeline(segments, firstMoving, lastMoving);
        }
    }

    internal sealed class SliderTimeline
    {
        internal struct Segment
        {
            public float Start, End, Position01, Delta01, SpeedMs, RunStart, RunEnd;
            public bool ArrivesAtStop;

            public float GetPosition01(double t) =>
                MathEx.Clamp01(Position01 + Delta01 * (float)((t - Start) / (End - Start)));
        }

        public readonly Segment[] Segments;
        public readonly int FirstMoving, LastMoving;
        public bool HasMotion => FirstMoving >= 0;
        public float DurationSec => Segments[Segments.Length - 1].End;

        public SliderTimeline(Segment[] segments, int firstMoving, int lastMoving)
        {
            Segments = segments;
            FirstMoving = firstMoving;
            LastMoving = lastMoving;
        }
    }
}
