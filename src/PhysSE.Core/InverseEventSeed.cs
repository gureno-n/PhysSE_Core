using System;
using System.Collections.Generic;

namespace PhysSE.Core
{
    public static class InverseEventSeed
    {
        private const ulong Offset = 0xCBF29CE484222325UL;
        private const ulong Prime = 0x100000001B3UL;
        private const ulong Step = 0x9E3779B97F4A7C15UL;

        private static ulong SplitMix64(ulong value)
        {
            unchecked
            {
                value = (value ^ (value >> 30)) * 0xBF58476D1CE4E5B9UL;
                value = (value ^ (value >> 27)) * 0x94D049BB133111EBUL;
                return value ^ (value >> 31);
            }
        }

        public static int MixSeed(ulong baseKey, int occurrenceIndex)
        {
            return unchecked((int)SplitMix64(baseKey + Step * ((ulong)(uint)occurrenceIndex + 1UL)));
        }

        private struct Hasher
        {
            private ulong state;
            public Hasher(int sceneSeed, string domain)
            {
                state = Offset;
                AddInt(sceneSeed);
                AddString(domain);
            }
            // Explicit least-significant-byte-first encoding avoids native endianness.
            private void AddByte(byte value) { state = unchecked((state ^ value) * Prime); }
            public void AddInt(int value)
            {
                uint bits = unchecked((uint)value);
                for (int i = 0; i < 4; i++) { AddByte(unchecked((byte)bits)); bits >>= 8; }
            }
            public void AddBool(bool value) { AddByte(value ? (byte)1 : (byte)0); }
            public void AddFloat(float value)
            {
                if (!MathEx.IsFinite(value) || value == 0f) value = 0f;
                AddInt(BitConverter.SingleToInt32Bits(value));
            }
            public void AddVec3(Vec3 value) { AddFloat(value.X); AddFloat(value.Y); AddFloat(value.Z); }
            public void AddString(string value)
            {
                value = value ?? "";
                AddInt(value.Length);
                foreach (char c in value)
                {
                    char upper = char.ToUpperInvariant(c);
                    AddByte(unchecked((byte)upper));
                    AddByte((byte)(upper >> 8));
                }
            }
            public ulong FinalizeHash() { return SplitMix64(state); }
        }

        private static string PartId(DerivedPartPhysics p) => p != null && p.Spec != null ? p.Spec.Id : "";

        public static ulong ForLinearSlideSpec(int sceneSeed, InverseLinearSlideSpec s)
        {
            var h = new Hasher(sceneSeed, "Compile.LinearSlide");
            h.AddString(s.MovingPartId); h.AddString(s.GuidePartId); h.AddString(s.StopTargetPartId);
            h.AddFloat(s.StartTimeSec); h.AddFloat(s.StrokeLengthM); h.AddFloat(s.TravelDistanceM); h.AddFloat(s.SlideDurationSec);
            return h.FinalizeHash();
        }
        public static ulong ForFreeImpactSpec(int sceneSeed, InverseFreeImpactSpec fi)
        {
            var h = new Hasher(sceneSeed, "Compile.FreeImpact");
            h.AddString(fi.MovingPartId); h.AddString(fi.TargetPartId); h.AddFloat(fi.StartTimeSec);
            h.AddFloat(fi.DropHeightM); h.AddVec3(fi.InitialVelocityMs); h.AddFloat(fi.AngularSpeedRadSec); h.AddInt(fi.MaxBounces);
            return h.FinalizeHash();
        }
        public static ulong ForRotaryRatchetSpec(int sceneSeed, InverseRotaryRatchetSpec rr)
        {
            var h = new Hasher(sceneSeed, "Compile.RotaryRatchet");
            h.AddString(rr.RotorPartId); h.AddString(rr.PawlOrStatorPartId); h.AddString(rr.HostEnclosurePartId);
            h.AddFloat(rr.StartTimeSec); h.AddInt(rr.DetentCountPerRev); h.AddFloat(rr.TotalRotationRad);
            return h.FinalizeHash();
        }
        public static ulong ForThreadedRotationSpec(int sceneSeed, InverseThreadedRotationSpec tr)
        {
            var h = new Hasher(sceneSeed, "Compile.ThreadedRotation");
            h.AddString(tr.RotatingPartId); h.AddString(tr.MatingPartId); h.AddString(tr.HostEnclosurePartId);
            h.AddFloat(tr.StartTimeSec); h.AddInt(tr.TurnStrokes); h.AddFloat(tr.TotalRotationRad);
            return h.FinalizeHash();
        }
        public static ulong ForSheetDeformationSpec(int sceneSeed, InverseSheetDeformationSpec s)
        {
            var h = new Hasher(sceneSeed, "Compile.SheetDeformation");
            h.AddString(s.SheetPartId); h.AddString(s.ContactPartId); h.AddFloat(s.StartTimeSec);
            h.AddFloat(s.DurationSec); h.AddInt(s.BucklingSnapCount); h.AddInt(s.CycleCount);
            return h.FinalizeHash();
        }
        public static ulong ForImpactEvent(int sceneSeed, InverseImpactContactEvent ev)
        {
            var h = new Hasher(sceneSeed, "Synth.Impact");
            h.AddString(PartId(ev.Striker)); h.AddString(PartId(ev.Receiver)); h.AddString(PartId(ev.HostEnclosure));
            h.AddFloat(ev.TimeSec); h.AddVec3(ev.ContactPositionM); h.AddBool(ev.IsFreeImpact); h.AddBool(ev.IsElasticSnapRelease);
            return h.FinalizeHash();
        }
        public static ulong ForFractureEvent(int sceneSeed, InverseFractureEvent ev)
        {
            var h = new Hasher(sceneSeed, "Synth.Fracture");
            h.AddString(PartId(ev.Striker)); h.AddString(PartId(ev.Receiver)); h.AddString(PartId(ev.HostEnclosure));
            h.AddFloat(ev.TimeSec); h.AddVec3(ev.ContactPositionM); h.AddBool(ev.FracturedIsStriker);
            return h.FinalizeHash();
        }
        public static ulong ForRollingEvent(int sceneSeed, InverseRollingEvent ev)
        {
            var h = new Hasher(sceneSeed, "Synth.Roll");
            h.AddString(PartId(ev.MovingPart)); h.AddString(PartId(ev.SurfacePart));
            h.AddFloat(ev.StartTimeSec); h.AddFloat(ev.DurationSec); h.AddVec3(ev.StartPositionM); h.AddVec3(ev.EndPositionM);
            return h.FinalizeHash();
        }
        public static ulong ForRotaryRatchetEvent(int sceneSeed, InverseRotaryRatchetEvent ev)
        {
            var h = new Hasher(sceneSeed, "Synth.RotaryRatchet");
            h.AddString(PartId(ev.RotorPart)); h.AddString(PartId(ev.StatorPart)); h.AddString(PartId(ev.HostEnclosure));
            h.AddFloat(ev.StartTimeSec); h.AddFloat(ev.DurationSec); h.AddVec3(ev.ContactPositionM);
            return h.FinalizeHash();
        }
        public static ulong ForElasticRingEvent(int sceneSeed, InverseElasticRingEvent ev)
        {
            var h = new Hasher(sceneSeed, "Synth.ElasticRing");
            h.AddString(PartId(ev.ElasticPart)); h.AddString(PartId(ev.HostEnclosure));
            h.AddFloat(ev.TimeSec); h.AddVec3(ev.PositionM); return h.FinalizeHash();
        }
        public static ulong ForSlideEvent(int sceneSeed, InverseContinuousSlideEvent ev)
        {
            var h = new Hasher(sceneSeed, "Synth.Slide");
            h.AddString(PartId(ev.MovingPart)); h.AddString(PartId(ev.GuidePart)); h.AddString(PartId(ev.HostEnclosure));
            h.AddFloat(ev.StartTimeSec); h.AddFloat(ev.DurationSec); h.AddVec3(ev.StartPositionM); h.AddVec3(ev.EndPositionM);
            return h.FinalizeHash();
        }
        public static ulong ForAirEvent(int sceneSeed, InverseAirDisplacementEvent ev)
        {
            var h = new Hasher(sceneSeed, "Synth.AirEvent");
            h.AddFloat(ev.PeakTimeSec); h.AddFloat(ev.DurationSec); h.AddVec3(ev.PositionM); return h.FinalizeHash();
        }
        public static ulong ForSheetDeformationEvent(int sceneSeed, InverseSheetDeformationEvent ev)
        {
            var h = new Hasher(sceneSeed, "Synth.SheetDeformation");
            h.AddString(PartId(ev.SheetPart)); h.AddString(PartId(ev.ContactPart));
            h.AddFloat(ev.StartTimeSec); h.AddFloat(ev.DurationSec); h.AddVec3(ev.StartPositionM); h.AddVec3(ev.EndPositionM);
            return h.FinalizeHash();
        }
        public static ulong ForFluidPourEvent(int sceneSeed, InverseFluidPourEvent ev)
        {
            var h = new Hasher(sceneSeed, "Synth.FluidPour");
            h.AddString(PartId(ev.FluidPart)); h.AddString(PartId(ev.ContainerPart));
            h.AddFloat(ev.StartTimeSec); h.AddFloat(ev.DurationSec); h.AddVec3(ev.EntryPositionM); return h.FinalizeHash();
        }
        public static ulong ForFluidImpactEvent(int sceneSeed, InverseFluidImpactEvent ev)
        {
            var h = new Hasher(sceneSeed, "Synth.FluidImpact");
            h.AddString(PartId(ev.ImpactorPart)); h.AddString(PartId(ev.FluidPart)); h.AddString(PartId(ev.ContainerPart));
            h.AddFloat(ev.TimeSec); h.AddVec3(ev.EntryPositionM); return h.FinalizeHash();
        }
        public static ulong ForAirflowEvent(int sceneSeed, InverseAirflowEvent ev)
        {
            var h = new Hasher(sceneSeed, "Synth.Airflow");
            h.AddString(PartId(ev.ObstaclePart)); h.AddString(PartId(ev.CavityPart));
            h.AddFloat(ev.StartTimeSec); h.AddFloat(ev.DurationSec); h.AddVec3(ev.StartPositionM); h.AddVec3(ev.EndPositionM);
            return h.FinalizeHash();
        }
        public static ulong ForCombustionEvent(int sceneSeed, InverseCombustionEvent ev)
        {
            var h = new Hasher(sceneSeed, "Synth.Combustion");
            h.AddString(PartId(ev.SourcePart)); h.AddString(PartId(ev.EnclosurePart)); h.AddFloat(ev.StartTimeSec);
            h.AddFloat(ev.DurationSec); h.AddVec3(ev.PositionM); h.AddBool(ev.IsPressureBurst); h.AddBool(ev.IsSingleShot);
            return h.FinalizeHash();
        }
    }

    public sealed class InverseEventSeedTracker
    {
        private readonly Dictionary<ulong, int> occurrences = new Dictionary<ulong, int>();
        public int NextSeed(ulong baseKey)
        {
            occurrences.TryGetValue(baseKey, out int occurrence);
            occurrences[baseKey] = checked(occurrence + 1);
            return InverseEventSeed.MixSeed(baseKey, occurrence);
        }
    }
}
