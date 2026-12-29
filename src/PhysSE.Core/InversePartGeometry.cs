using System;

namespace PhysSE.Core
{
    public enum InverseThicknessRegime { Solid = 0, ThinFilm = 1, Shell = 2 }

    public struct InversePartGeometryResult
    {
        public bool IsHollow;
        public InverseThicknessRegime Regime;
        public bool WasThicknessClamped;
        public float SolidVolumeM3;
        public float MaterialVolumeM3;
        public float CavityVolumeM3;
        public float EffectiveWallM;
        public float EffectiveBottomWallM;
        public float ClosedWallAreaM2;
        public float OpenApertureAreaM2;
        public float CavityCharacteristicLengthM;
        public float MassKg;
        public float SurfaceMassDensityKgM2;
    }

    public static class InversePartGeometry
    {
        public const float MinThinFilmM = 0.00001f;

        public static InversePartGeometryResult Compute(InversePartSpec spec, MaterialDefinition mat)
        {
            float x = spec.DimensionsM.X, y = spec.DimensionsM.Y, z = spec.DimensionsM.Z;
            float minDim = Math.Min(x, Math.Min(y, z)), maxDim = Math.Max(x, Math.Max(y, z));
            float limit = 0.45f * minDim;
            float pi = (float)Math.PI;
            var r = new InversePartGeometryResult();
            float w = spec.WallThicknessM > 0f ? MathEx.Clamp(spec.WallThicknessM, MinThinFilmM, limit) : 0f;
            float wb = spec.BottomWallThicknessM > 0f
                ? MathEx.Clamp(spec.BottomWallThicknessM, MinThinFilmM, limit) : w;
            r.EffectiveWallM = w;
            r.EffectiveBottomWallM = wb;
            r.WasThicknessClamped = (spec.WallThicknessM > 0f
                && (spec.WallThicknessM < MinThinFilmM || spec.WallThicknessM > limit))
                || (spec.BottomWallThicknessM > 0f
                && (spec.BottomWallThicknessM < MinThinFilmM || spec.BottomWallThicknessM > limit));
            bool shell = spec.WallThicknessM > 0f && !mat.IsLiquid;
            r.Regime = !shell ? InverseThicknessRegime.Solid
                : w < 0.0005f ? InverseThicknessRegime.ThinFilm : InverseThicknessRegime.Shell;
            float rx = x * 0.5f, ry = y * 0.5f, rz = z * 0.5f;
            float cap = pi * rx * rz, lateral = pi * (rx + rz) * y;
            float area = 2f * (x * z + x * y + y * z);
            r.SolidVolumeM3 = x * y * z;
            if (spec.Shape == ShapeKind.Cylinder)
            {
                r.SolidVolumeM3 = (pi / 4f) * x * y * z;
                area = 2f * cap + lateral;
            }
            else if (spec.Shape == ShapeKind.Sphere)
            {
                r.SolidVolumeM3 = (pi / 6f) * x * y * z;
                // Ellipsoid area approximation; exact for equal radii.
                const double p = 1.6075;
                area = (float)(4.0 * Math.PI * Math.Pow((Math.Pow(rx * ry, p)
                    + Math.Pow(rx * rz, p) + Math.Pow(ry * rz, p)) / 3.0, 1.0 / p));
            }
            int opened = MathEx.Clamp(spec.OpenFaces, 0, 6);
            if (!shell)
            {
                r.MaterialVolumeM3 = r.SolidVolumeM3;
                r.ClosedWallAreaM2 = area;
            }
            else if (opened == 6)
            {
                r.OpenApertureAreaM2 = area;
            }
            else
            {
                r.IsHollow = true;
                if (spec.Shape == ShapeKind.Cylinder)
                {
                    float inRx = Math.Max(0f, rx - w), inRz = Math.Max(0f, rz - w);
                    float topWall = opened >= 1 ? 0f : w;
                    float botWall = opened >= 2 ? 0f : wb;
                    float inY = Math.Max(0f, y - topWall - botWall);
                    int openSides = Math.Max(0, opened - 2);
                    r.CavityVolumeM3 = pi * inRx * inRz * inY;
                    float sideSlice = pi * (rx * rz - inRx * inRz) * inY;
                    r.MaterialVolumeM3 = r.SolidVolumeM3 - r.CavityVolumeM3 - openSides * 0.25f * sideSlice;
                    r.OpenApertureAreaM2 = Math.Min(opened, 2) * cap + openSides * 0.25f * lateral;
                    r.ClosedWallAreaM2 = area - r.OpenApertureAreaM2;
                }
                else if (spec.Shape == ShapeKind.Sphere)
                {
                    r.CavityVolumeM3 = (4f / 3f) * pi * Math.Max(0f, rx - w)
                        * Math.Max(0f, ry - w) * Math.Max(0f, rz - w);
                    float closedFrac = (6 - opened) / 6f;
                    r.MaterialVolumeM3 = (r.SolidVolumeM3 - r.CavityVolumeM3) * closedFrac;
                    r.ClosedWallAreaM2 = area * closedFrac;
                    r.OpenApertureAreaM2 = area * (opened / 6f);
                }
                else
                {
                    float[] areas = { x * z, x * z, y * z, y * z, x * y, x * y };
                    int[] faces = { 0, 1, 2, 3, 4, 5 };
                    bool[] closed = { true, true, true, true, true, true };
                    Array.Sort(faces, (a, b) => areas[a] == areas[b]
                        ? a.CompareTo(b) : areas[b].CompareTo(areas[a]));
                    for (int i = 0; i < 6; i++)
                    {
                        int face = faces[i];
                        if (i < opened)
                        {
                            closed[face] = false;
                            r.OpenApertureAreaM2 += areas[face];
                        }
                        else r.ClosedWallAreaM2 += areas[face];
                    }
                    float inX = Math.Max(0f, x - (closed[2] ? w : 0f) - (closed[3] ? w : 0f));
                    float inY = Math.Max(0f, y - (closed[0] ? w : 0f) - (closed[1] ? wb : 0f));
                    float inZ = Math.Max(0f, z - (closed[4] ? w : 0f) - (closed[5] ? w : 0f));
                    r.CavityVolumeM3 = inX * inY * inZ;
                    r.MaterialVolumeM3 = Math.Max(0f, r.SolidVolumeM3 - r.CavityVolumeM3);
                }
                r.MaterialVolumeM3 = MathEx.Clamp(r.MaterialVolumeM3, 0f, r.SolidVolumeM3);
                r.CavityCharacteristicLengthM = r.CavityVolumeM3 > 1e-7f
                    ? MathEx.Clamp(maxDim - 2f * w, 0.01f, 4f) : 0f;
            }
            r.MassKg = Math.Max(1e-5f, mat.DensityKgM3 * r.MaterialVolumeM3);
            r.SurfaceMassDensityKgM2 = r.MassKg / Math.Max(1e-4f, r.ClosedWallAreaM2);
            return r;
        }
    }
}
