using System;

namespace PhysSE.Core
{
    public static partial class PhysicsTrajectoryEvaluator
    {
        /// <summary>
        /// Strict opt-in: first contact only, based on the supplied constant velocities and dimensions.
        /// No automatic aiming, speed floors, gravity, floor, debris, sustained normal load, or rebound.
        /// Supports actual spheres and axis-aligned boxes and plates; throws for other shapes or initial penetration.
        /// </summary>
        public static SimulationTimeline Evaluate(PhysSESceneState state, bool strictContacts)
        {
            if (!strictContacts) return Evaluate(state);
            if (state == null) throw new ArgumentNullException(nameof(state));

            Vec3 ha = StrictHalfExtents(state.BodyA);
            Vec3 hb = StrictHalfExtents(state.BodyB);
            Vec3 a = state.BodyA.Position;
            Vec3 b = state.BodyB.Position;
            Vec3 va = state.BodyA.IsStatic ? Vec3.Zero : state.BodyA.Velocity;
            Vec3 vb = state.BodyB.IsStatic ? Vec3.Zero : state.BodyB.Velocity;
            if (!IsFiniteVector(a) || !IsFiniteVector(b) || !IsFiniteVector(va) || !IsFiniteVector(vb))
                throw new ArgumentException("Strict contact requires finite positions and velocities.", nameof(state));
            if (!MathEx.IsFinite(state.Simulation.DurationSec) || state.Simulation.DurationSec <= 0)
                throw new ArgumentException("Strict contact requires a positive finite duration.", nameof(state));

            float horizon = Math.Min(state.Simulation.DurationSec, 20f);
            Vec3 d = a - b;
            Vec3 v = va - vb;
            if (!IsFiniteVector(d) || !IsFiniteVector(v) || !MathEx.IsFinite(v.SqrLength)
                || !IsFiniteVector(a + va * horizon) || !IsFiniteVector(b + vb * horizon))
                throw new ArgumentException("Strict contact position or velocity exceeds the finite coordinate range.", nameof(state));

            bool sphereA = state.BodyA.Shape == ShapeKind.Sphere;
            bool sphereB = state.BodyB.Shape == ShapeKind.Sphere;
            double time;
            double sep;
            Vec3 normal;
            bool hit;
            if (sphereA || sphereB)
            {
                // A sphere swept against the rounded Minkowski sum of the other shape.
                Vec3 extents = sphereA && sphereB ? Vec3.Zero : (sphereA ? hb : ha);
                double radius = sphereA && sphereB ? (double)ha.X + hb.X : (sphereA ? ha.X : hb.X);
                hit = SweepRoundedBox(sphereA ? d : -d, sphereA ? v : -v, extents, radius,
                    horizon, out time, out sep, out normal);
                if (!sphereA) normal = -normal;
            }
            else
            {
                hit = SweepBoxes(d, v, ha + hb, horizon, out time, out sep, out normal);
            }

            var timeline = new SimulationTimeline
            {
                EffectiveVelocityA = va,
                EffectiveVelocityB = vb,
                WillCollideNaturally = hit,
                PredictedImpactTimeSec = hit ? (float)time : -1f,
                ClosestDistanceM = (float)Math.Max(0, sep)
            };
            timeline.TrajectorySamples.Add(new TrajectorySample(0, a, b));
            float end = hit ? (float)time : horizon;
            Vec3 centerA = a + va * end;
            Vec3 centerB = b + vb * end;
            if (end > 0f)
                timeline.TrajectorySamples.Add(new TrajectorySample(end, centerA, centerB));
            if (!hit) return timeline;

            float closingSpeed = -Vec3.Dot(v, normal);
            Vec3 tangent = v + normal * closingSpeed;
            Vec3 contact;
            if (sphereA)
            {
                contact = centerA - normal * ha.X;
            }
            else if (sphereB)
            {
                contact = centerB + normal * hb.X;
            }
            else
            {
                // Midpoint of the overlapping face, not the center of the moving box.
                contact = new Vec3(
                    MidOverlap(centerA.X, ha.X, centerB.X, hb.X),
                    MidOverlap(centerA.Y, ha.Y, centerB.Y, hb.Y),
                    MidOverlap(centerA.Z, ha.Z, centerB.Z, hb.Z));
            }

            timeline.PredictedImpactPoint = contact;
            bool emitImpact = state.Simulation.EnableImpact ||
                (!state.Simulation.EnableFriction && state.Simulation.Mode == InteractionMode.Auto);
            if (emitImpact)
            {
                timeline.Impacts.Add(new ImpactEvent(end, contact, normal, closingSpeed, tangent.Length,
                    1f, true, centerA, centerB));
                timeline.AudioActivityEndSec = end;
            }
            return timeline;
        }

        private static float MidOverlap(float a, float ha, float b, float hb) =>
            0.5f * Math.Max(a - ha, b - hb) + 0.5f * Math.Min(a + ha, b + hb);

        private static bool IsFiniteVector(Vec3 value) =>
            MathEx.IsFinite(value.X) && MathEx.IsFinite(value.Y) && MathEx.IsFinite(value.Z);

        private static Vec3 StrictHalfExtents(BodyParams body)
        {
            if (body == null) throw new ArgumentNullException(nameof(body));
            Vec3 size = new Vec3(StrictAxisSize(body.SizeX, body.Size),
                                 StrictAxisSize(body.SizeY, body.Size),
                                 StrictAxisSize(body.SizeZ, body.Size));
            switch (body.Shape)
            {
                case ShapeKind.Box:
                case ShapeKind.Plate:
                    return size * 0.5f; // Requested full extents, without legacy plate magnification.
                case ShapeKind.Sphere:
                    if (Math.Abs(size.X - size.Y) > size.X * 1e-5f || Math.Abs(size.X - size.Z) > size.X * 1e-5f)
                        throw new NotSupportedException("Strict contact requires equal axis sizes for a sphere.");
                    return new Vec3(size.X, size.X, size.X) * 0.5f;
                default:
                    throw new NotSupportedException("Strict contact supports spheres, axis-aligned boxes, and plates only.");
            }
        }

        private static float StrictAxisSize(float explicitSize, float fallback)
        {
            if (!MathEx.IsFinite(explicitSize))
                throw new ArgumentException("Strict contact axis sizes must be finite.");
            float size = explicitSize > 0f ? explicitSize : fallback;
            if (!MathEx.IsFinite(size) || size < 0.001f || size > 3f)
                throw new ArgumentException("Strict contact axis sizes must be in [0.001,3] m.");
            return size;
        }

        private static bool SweepBoxes(Vec3 d, Vec3 v, Vec3 h, double horizon,
            out double time, out double separation, out Vec3 normal)
        {
            double enter = double.NegativeInfinity;
            double exit = double.PositiveInfinity;
            normal = Vec3.Zero;
            time = 0;
            separation = ClosestBoxGap(d, v, h, horizon);
            const double overlapTolerance = 1e-7;
            if (h.X - Math.Abs(d.X) > overlapTolerance && h.Y - Math.Abs(d.Y) > overlapTolerance
                && h.Z - Math.Abs(d.Z) > overlapTolerance)
                throw new ArgumentException("Strict contact does not infer an impact from initially overlapping bodies.");

            if (!IntersectSlab(d.X, v.X, h.X, Vec3.UnitX, ref enter, ref exit, ref normal)
                || !IntersectSlab(d.Y, v.Y, h.Y, Vec3.UnitY, ref enter, ref exit, ref normal)
                || !IntersectSlab(d.Z, v.Z, h.Z, Vec3.UnitZ, ref enter, ref exit, ref normal))
                return false;

            if (enter > horizon || exit <= Math.Max(0, enter) || -Vec3.Dot(v, normal) <= 0f)
                return false;
            if (enter < 0 && -enter * -Vec3.Dot(v, normal) > overlapTolerance)
                return false;

            time = Math.Max(0, enter);
            return true;
        }

        private static bool IntersectSlab(double x, double speed, double half, Vec3 axis,
            ref double enter, ref double exit, ref Vec3 normal)
        {
            if (speed == 0)
                return Math.Abs(x) < half; // Sliding tangentially along a boundary is not an impact.
            double t0 = (-half - x) / speed;
            double t1 = (half - x) / speed;
            double near = Math.Min(t0, t1);
            if (near > enter)
            {
                enter = near;
                normal = speed > 0 ? -axis : axis;
            }
            exit = Math.Min(exit, Math.Max(t0, t1));
            return enter < exit;
        }

        private static bool SweepRoundedBox(Vec3 d, Vec3 v, Vec3 h, double radius, double horizon,
            out double time, out double separation, out Vec3 normal)
        {
            const double overlapTolerance = 1e-7;
            double startGap = Math.Sqrt(BoxDistanceSquared(d, v, h, 0)) - radius;
            if (startGap < -overlapTolerance)
                throw new ArgumentException("Strict contact does not infer an impact from initially overlapping bodies.");
            time = 0;
            normal = Vec3.Zero;
            double minTime = ClosestBoxTime(d, v, h, horizon);
            separation = Math.Max(0, Math.Sqrt(BoxDistanceSquared(d, v, h, minTime)) - radius);

            if (startGap > 0)
            {
                double r2 = radius * radius;
                double minSquared = BoxDistanceSquared(d, v, h, minTime);
                // An interior zero without penetration is a grazing tangent, not a closing impact.
                if (minSquared > r2 || (minSquared == r2 && minTime < horizon))
                    return false;
                double lo = 0;
                double hi = minTime;
                for (int i = 0; i < 48; i++)
                {
                    double mid = (lo + hi) * 0.5;
                    if (BoxDistanceSquared(d, v, h, mid) > r2) lo = mid;
                    else hi = mid;
                }
                time = hi;
            }

            double x = d.X + v.X * time;
            double y = d.Y + v.Y * time;
            double z = d.Z + v.Z * time;
            var offset = new Vec3((float)(x - ClampDouble(x, -h.X, h.X)),
                                  (float)(y - ClampDouble(y, -h.Y, h.Y)),
                                  (float)(z - ClampDouble(z, -h.Z, h.Z)));
            normal = offset.Normalized;
            return -Vec3.Dot(v, normal) > 0f;
        }

        private static double ClampDouble(double x, double lo, double hi) => Math.Max(lo, Math.Min(hi, x));

        private static double ClosestBoxGap(Vec3 d, Vec3 v, Vec3 h, double horizon) =>
            Math.Sqrt(BoxDistanceSquared(d, v, h, ClosestBoxTime(d, v, h, horizon)));

        // Squared distance from a moving point to a convex AABB is convex in time.
        private static double ClosestBoxTime(Vec3 d, Vec3 v, Vec3 h, double horizon)
        {
            if (v.SqrLength == 0f) return 0;
            double lo = 0;
            double hi = horizon;
            for (int i = 0; i < 64; i++)
            {
                double left = lo + (hi - lo) / 3;
                double right = hi - (hi - lo) / 3;
                if (BoxDistanceSquared(d, v, h, left) <= BoxDistanceSquared(d, v, h, right)) hi = right;
                else lo = left;
            }
            double mid = (lo + hi) * 0.5;
            double atMid = BoxDistanceSquared(d, v, h, mid);
            if (BoxDistanceSquared(d, v, h, horizon) < atMid) return horizon;
            return BoxDistanceSquared(d, v, h, 0) <= atMid ? 0 : mid;
        }

        private static double BoxDistanceSquared(Vec3 d, Vec3 v, Vec3 h, double time)
        {
            double dx = Math.Max(0, Math.Abs(d.X + v.X * time) - h.X);
            double dy = Math.Max(0, Math.Abs(d.Y + v.Y * time) - h.Y);
            double dz = Math.Max(0, Math.Abs(d.Z + v.Z * time) - h.Z);
            return dx * dx + dy * dy + dz * dz;
        }
    }
}
