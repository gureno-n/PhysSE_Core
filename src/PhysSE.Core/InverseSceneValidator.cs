using System;
using System.Collections.Generic;

namespace PhysSE.Core
{
    public static class InverseSceneValidator
    {
        public static void Validate(InverseSceneSpec spec)
        {
            RequireObject(spec, nameof(spec));
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            ValidateParts(spec, ids);
            InverseInteractionValidator.ValidateMechanisms(spec, ids);
            InverseInteractionValidator.ValidateContinuum(spec, ids);
            ValidateEnvironment(spec);
        }

        internal static void ValidateParts(InverseSceneSpec spec, HashSet<string> ids)
        {
            if (spec.Parts == null || spec.Parts.Count < 1 || spec.Parts.Count > 32)
                throw new ArgumentException("Parts must contain between 1 and 32 entries.", nameof(spec.Parts));
            foreach (var part in spec.Parts)
            {
                RequireObject(part, nameof(spec.Parts));
                if (string.IsNullOrWhiteSpace(part.Id) || !ids.Add(part.Id))
                    throw new ArgumentException("Part identifiers must be nonempty and unique.", nameof(spec.Parts));
                CheckEnum(part.Material, nameof(part.Material));
                CheckEnum(part.Shape, nameof(part.Shape));
                CheckVector(part.DimensionsM, nameof(part.DimensionsM), 0.001f, 5f);
                CheckVector(part.PositionM, nameof(part.PositionM), -float.MaxValue, float.MaxValue);
                CheckNonnegative(part.WallThicknessM, nameof(part.WallThicknessM));
                if (part.WallThicknessM > 0f)
                    CheckRange(part.WallThicknessM, 0.00001f, 0.5f, nameof(part.WallThicknessM));
                CheckNonnegative(part.BottomWallThicknessM, nameof(part.BottomWallThicknessM));
                if (part.BottomWallThicknessM > 0f)
                    CheckRange(part.BottomWallThicknessM, 0.00001f, 0.5f, nameof(part.BottomWallThicknessM));
                if (part.OpenFaces != MathEx.Clamp(part.OpenFaces, 0, 6))
                    throw new ArgumentException("OpenFaces must be between 0 and 6.", nameof(part.OpenFaces));
                CheckMaterialRatio(part.SurfaceRoughness, nameof(part.SurfaceRoughness));
                CheckMaterialRatio(part.MacroUnevenness, nameof(part.MacroUnevenness));
                CheckNonnegative(part.GeometricToleranceM, nameof(part.GeometricToleranceM));
                RequireObject(part.Support, nameof(part.Support));
                var support = part.Support;
                CheckEnum(support.Kind, nameof(support.Kind));
                CheckEnum(support.SupportMaterial, nameof(support.SupportMaterial));
                CheckFinite(support.SupportThicknessM, nameof(support.SupportThicknessM));
                CheckNonnegative(support.SupportSpanM, nameof(support.SupportSpanM));
                CheckNonnegative(support.JointPreloadN, nameof(support.JointPreloadN));
                CheckRange(support.ContactAreaRatio, 0.01f, 1f, nameof(support.ContactAreaRatio));
            }
            foreach (var part in spec.Parts)
                CheckReference(ids, part.Support.ParentPartId, true, nameof(InverseSupportSpec.ParentPartId));
        }

        internal static void ValidateEnvironment(InverseSceneSpec spec)
        {
            CheckFinite(spec.DurationSec, nameof(spec.DurationSec));
            RequireObject(spec.Microphone, nameof(spec.Microphone));
            CheckVector(spec.Microphone.Position, nameof(spec.Microphone.Position), -float.MaxValue, float.MaxValue);
            CheckFinite(spec.Microphone.YawDeg, nameof(spec.Microphone.YawDeg));
            CheckFinite(spec.Microphone.PitchDeg, nameof(spec.Microphone.PitchDeg));
            CheckRatio(spec.Microphone.StereoWidth, nameof(spec.Microphone.StereoWidth));
            RequireObject(spec.Room, nameof(spec.Room));
            CheckVector(spec.Room.Dimensions, nameof(spec.Room.Dimensions), float.Epsilon, float.MaxValue);
            CheckRatio(spec.Room.Absorption, nameof(spec.Room.Absorption));
            CheckEnum(spec.Room.FloorMaterial, nameof(spec.Room.FloorMaterial));
            CheckRatio(spec.Room.FloorHardness, nameof(spec.Room.FloorHardness));
            CheckRatio(spec.Room.FloorResonance, nameof(spec.Room.FloorResonance));
            CheckRatio(spec.Room.FloorRoughness, nameof(spec.Room.FloorRoughness));
            CheckRatio(spec.Room.FloorUnevenness, nameof(spec.Room.FloorUnevenness));
            RequireObject(spec.Export, nameof(spec.Export));
            if (spec.Export.SampleRate <= 0 || spec.Export.BatchVelocitySteps <= 0 || spec.Export.BatchVariationsPerStep <= 0)
                throw new ArgumentException("Export counts and sample rate must be positive.", nameof(spec.Export));
            CheckEnum(spec.Export.BitDepth, nameof(spec.Export.BitDepth));
            CheckEnum(spec.Export.UsagePreset, nameof(spec.Export.UsagePreset));
            CheckFinite(spec.Export.TargetPeakDb, nameof(spec.Export.TargetPeakDb));
            CheckFinite(spec.Export.OutputGainDb, nameof(spec.Export.OutputGainDb));
        }

        internal static void RequireObject(object value, string name)
        {
            if (value == null) throw new ArgumentException("A value is required.", name);
        }

        internal static void CheckReference(HashSet<string> ids, string id, bool optional, string name)
        {
            if (optional && string.IsNullOrEmpty(id)) return;
            if (string.IsNullOrWhiteSpace(id) || !ids.Contains(id))
                throw new ArgumentException("The part reference must identify an existing part.", name);
        }

        internal static void CheckEnum<T>(T value, string name) where T : struct, Enum
        {
            if (!Enum.IsDefined(typeof(T), value))
                throw new ArgumentException("The enum value is undefined.", name);
        }

        internal static void CheckFinite(float value, string name)
        {
            if (!MathEx.IsFinite(value)) throw new ArgumentException("The value must be finite.", name);
        }

        internal static void CheckRange(float value, float min, float max, string name)
        {
            CheckFinite(value, name);
            if (value != MathEx.Clamp(MathEx.Sanitize(value), min, max))
                throw new ArgumentException("The value is outside the permitted range.", name);
        }

        internal static void CheckNonnegative(float value, string name)
        {
            CheckRange(value, 0f, float.MaxValue, name);
        }

        internal static void CheckRatio(float value, string name)
        {
            CheckFinite(value, name);
            if (value != MathEx.Clamp01(value))
                throw new ArgumentException("The ratio must be between 0 and 1.", name);
        }

        internal static void CheckMaterialRatio(float value, string name)
        {
            CheckFinite(value, name);
            if (value >= 0f) CheckRatio(value, name);
        }

        internal static void CheckVector(Vec3 value, string name, float min, float max)
        {
            CheckRange(value.X, min, max, name);
            CheckRange(value.Y, min, max, name);
            CheckRange(value.Z, min, max, name);
        }
    }
}
