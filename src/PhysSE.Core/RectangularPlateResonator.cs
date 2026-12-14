using System;

namespace PhysSE.Core
{
    public enum PlateSupport
    {
        SimplySupported,
        ClampedFundamental
    }

    /// <summary>
    /// Separate structural support and damping from the material's elastic modulus and density.
    /// ClampedFundamental is a one-mode Rayleigh estimate, not a full clamped mode bank.
    /// </summary>
    [Serializable]
    public sealed class PlateResonanceSettings
    {
        public PlateSupport Support { get; }
        public float PoissonRatio { get; }
        public float DampingRatio { get; }

        public PlateResonanceSettings(PlateSupport support, float poissonRatio = 0.3f, float dampingRatio = 0.015f)
        {
            if (support != PlateSupport.SimplySupported && support != PlateSupport.ClampedFundamental)
                throw new ArgumentOutOfRangeException(nameof(support));
            if (!MathEx.IsFinite(poissonRatio) || poissonRatio <= -1f || poissonRatio >= 0.5f)
                throw new ArgumentOutOfRangeException(nameof(poissonRatio), "Poisson ratio must be greater than -1 and less than 0.5.");
            if (!MathEx.IsFinite(dampingRatio) || dampingRatio < 0.0001f || dampingRatio > 0.25f)
                throw new ArgumentOutOfRangeException(nameof(dampingRatio), "Damping ratio must be in [0.0001, 0.25].");

            Support = support;
            PoissonRatio = poissonRatio;
            DampingRatio = dampingRatio;
        }
    }

    public readonly struct PlateModeResponse
    {
        public int OrderX { get; }
        public int OrderZ { get; }
        public double NaturalFrequencyHz { get; }
        public double AmplitudeDecayPerSec { get; }
        public double ContactWeight { get; }

        internal PlateModeResponse(int orderX, int orderZ, double omega, double dampingRatio, double contactWeight)
        {
            OrderX = orderX;
            OrderZ = orderZ;
            NaturalFrequencyHz = omega / (2.0 * Math.PI);
            AmplitudeDecayPerSec = dampingRatio * omega;
            ContactWeight = contactWeight;
        }
    }

    /// <summary>
    /// Isotropic thin plate in the X/Z plane. Dimensions are full length X, thickness Y, width Z in meters.
    /// The response gives structural modes, not calibrated radiation or microphone sound pressure.
    /// </summary>
    public static class RectangularPlateResonator
    {
        private const int MaxModeOrder = 8;

        public static PlateModeResponse[] GetModes(BodyParams body, PlateResonanceSettings settings, Vec3 localContactPoint)
        {
            if (body == null) throw new ArgumentNullException(nameof(body));
            if (settings == null) throw new ArgumentNullException(nameof(settings));

            MaterialDefinition material = MaterialLibrary.Get(body.Material);
            Validate(body, material);
            if (!MathEx.IsFinite(localContactPoint.X) || !MathEx.IsFinite(localContactPoint.Z))
                throw new ArgumentException("Plate contact position must be finite.", nameof(localContactPoint));
            double a = body.SizeX;
            double h = body.SizeY;
            double b = body.SizeZ;
            const double edgeToleranceM = 1e-6;
            if (Math.Abs(localContactPoint.X) > 0.5 * a + edgeToleranceM || Math.Abs(localContactPoint.Z) > 0.5 * b + edgeToleranceM)
                return Array.Empty<PlateModeResponse>();
            double u = Clamp01(localContactPoint.X / a + 0.5);
            double w = Clamp01(localContactPoint.Z / b + 0.5);
            double nu = settings.PoissonRatio;
            double rigidity = material.YoungsModulusGpa * 1e9 * h * h * h / (12.0 * (1.0 - nu * nu));
            double flexural = Math.Sqrt(rigidity / (material.DensityKgM3 * h));

            if (settings.Support == PlateSupport.ClampedFundamental)
            {
                // Rayleigh quotient with sin²(pi*x/a) sin²(pi*z/b), whose value AND slope vanish on every edge.
                // Integrals of squared first/second derivatives divided by squared mode norm are
                // 4*pi²/(3*a²) and 16*pi⁴/(3*a⁴), respectively, for each axis.
                double kx = Math.PI / a;
                double kz = Math.PI / b;
                double kx2 = kx * kx;
                double kz2 = kz * kz;
                double omega = flexural * Math.Sqrt(16.0 / 3.0 * (kx2 * kx2 + kz2 * kz2) + 32.0 / 9.0 * kx2 * kz2);
                double sinX = Math.Sin(Math.PI * u);
                double sinZ = Math.Sin(Math.PI * w);
                return new[] { new PlateModeResponse(1, 1, omega, settings.DampingRatio, sinX * sinX * sinZ * sinZ) };
            }

            var modes = new PlateModeResponse[MaxModeOrder * MaxModeOrder];
            int index = 0;
            for (int m = 1; m <= MaxModeOrder; m++)
            {
                double kx = m * Math.PI / a;
                for (int n = 1; n <= MaxModeOrder; n++)
                {
                    double kz = n * Math.PI / b;
                    double omega = flexural * (kx * kx + kz * kz);
                    double weight = Math.Sin(m * Math.PI * u) * Math.Sin(n * Math.PI * w);
                    modes[index++] = new PlateModeResponse(m, n, omega, settings.DampingRatio, weight);
                }
            }
            return modes;
        }

        internal static void Validate(BodyParams body, MaterialDefinition def)
        {
            if (body.Shape != ShapeKind.Plate || def.IsLiquid ||
                !MathEx.IsFinite(body.SizeX) || body.SizeX < 0.001f || body.SizeX > 3f ||
                !MathEx.IsFinite(body.SizeY) || body.SizeY < 0.001f || body.SizeY > 3f ||
                !MathEx.IsFinite(body.SizeZ) || body.SizeZ < 0.001f || body.SizeZ > 3f ||
                body.SizeY > 0.1f * Math.Min(body.SizeX, body.SizeZ))
                throw new ArgumentException("Plate resonance requires a solid Plate with explicit x/y/z sizes in [0.001,3] m and y (thickness) <= 0.1 * min(x,z).", nameof(body));
        }

        internal static float EstimateTailSec(BodyParams body, int sampleRate)
        {
            PlateResonanceSettings settings = body.PlateResonance;
            if (settings == null) return 0f;
            double minDamping = double.PositiveInfinity;
            double dampedRatio = Math.Sqrt(1.0 - settings.DampingRatio * settings.DampingRatio);
            foreach (PlateModeResponse mode in GetModes(body, settings, Vec3.Zero))
            {
                double f = mode.NaturalFrequencyHz * dampedRatio;
                if (f >= 20 && f <= sampleRate * 0.44)
                    minDamping = Math.Min(minDamping, mode.AmplitudeDecayPerSec);
            }
            if (double.IsPositiveInfinity(minDamping)) return 0f;
            // Worst case of the allowed coupling multiplier. The engine's audio duration cap still applies.
            return (float)Math.Min(20, 9.2 / Math.Max(0.01, minDamping * 0.2));
        }

        internal static void Render(float[] buffer, int sr, int start, BodyParams body, PlateResonanceSettings settings,
            Vec3 localContact, float contactSec, float excitation, float dampingMultiplier, float dampingAdd)
        {
            PlateModeResponse[] modes = GetModes(body, settings, localContact);
            if (excitation <= 0f) return;
            double dampedRatio = Math.Sqrt(1.0 - settings.DampingRatio * settings.DampingRatio);
            double apertureM = Math.Sqrt((double)body.SizeX * body.SizeZ);
            foreach (PlateModeResponse mode in modes)
            {
                double f = mode.NaturalFrequencyHz * dampedRatio;
                if (f < 20 || f > sr * 0.44 || Math.Abs(mode.ContactWeight) < 1e-8) continue;
                double damping = mode.AmplitudeDecayPerSec * Math.Max(0.2f, dampingMultiplier) + Math.Max(0f, dampingAdd);
                // Smooth finite-contact bandwidth and a relative radiation approximation, not SPL.
                double fc = 2.0 * Math.PI * f * contactSec;
                double ka = Math.PI * f * apertureM / 343.0;
                double amplitude = excitation * 0.14 * mode.ContactWeight / Math.Sqrt(mode.OrderX * mode.OrderZ)
                    * ka / Math.Sqrt(0.18 + ka * ka) / (1.0 + fc * fc);
                double w = 2 * Math.PI * f / sr;
                double step = Math.Exp(-damping / sr);
                double c = Math.Cos(w) * step;
                double s = Math.Sin(w) * step;
                int length = (int)Math.Min(buffer.Length - start, 9.2 * sr / Math.Max(damping, 0.01) + 1);
                double re = amplitude;
                double im = 0.0;
                for (int i = 0; i < length; i++)
                {
                    buffer[start + i] += (float)im;
                    double nextRe = re * c - im * s;
                    im = im * c + re * s;
                    re = nextRe;
                }
            }
        }

        private static double Clamp01(double x) => Math.Max(0, Math.Min(1, x));
    }
}
