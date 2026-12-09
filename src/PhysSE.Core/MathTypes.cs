using System;
using System.Runtime.CompilerServices;

namespace PhysSE.Core
{
    /// <summary>
    /// UnityEngine に依存しない 3次元ベクトル構造体。
    /// </summary>
    [Serializable]
    public struct Vec3 : IEquatable<Vec3>
    {
        public float X;
        public float Y;
        public float Z;

        public Vec3(float x, float y, float z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public static readonly Vec3 Zero = new Vec3(0f, 0f, 0f);
        public static readonly Vec3 UnitX = new Vec3(1f, 0f, 0f);
        public static readonly Vec3 UnitY = new Vec3(0f, 1f, 0f);
        public static readonly Vec3 UnitZ = new Vec3(0f, 0f, 1f);

        public float SqrLength => X * X + Y * Y + Z * Z;
        public float Length => (float)Math.Sqrt(SqrLength);

        public Vec3 Normalized
        {
            get
            {
                float len = Length;
                return len > 1e-6f ? new Vec3(X / len, Y / len, Z / len) : Zero;
            }
        }

        public static float Dot(Vec3 a, Vec3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

        public static Vec3 Cross(Vec3 a, Vec3 b) => new Vec3(
            a.Y * b.Z - a.Z * b.Y,
            a.Z * b.X - a.X * b.Z,
            a.X * b.Y - a.Y * b.X
        );

        public static float Distance(Vec3 a, Vec3 b) => (a - b).Length;

        public static Vec3 Lerp(Vec3 a, Vec3 b, float t) => new Vec3(
            a.X + (b.X - a.X) * t,
            a.Y + (b.Y - a.Y) * t,
            a.Z + (b.Z - a.Z) * t
        );

        public static Vec3 Clamp(Vec3 v, Vec3 min, Vec3 max) => new Vec3(
            Math.Max(min.X, Math.Min(max.X, v.X)),
            Math.Max(min.Y, Math.Min(max.Y, v.Y)),
            Math.Max(min.Z, Math.Min(max.Z, v.Z))
        );

        public static Vec3 operator +(Vec3 a, Vec3 b) => new Vec3(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static Vec3 operator -(Vec3 a, Vec3 b) => new Vec3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static Vec3 operator -(Vec3 a) => new Vec3(-a.X, -a.Y, -a.Z);
        public static Vec3 operator *(Vec3 a, float s) => new Vec3(a.X * s, a.Y * s, a.Z * s);
        public static Vec3 operator *(float s, Vec3 a) => new Vec3(a.X * s, a.Y * s, a.Z * s);
        public static Vec3 operator /(Vec3 a, float s) => Math.Abs(s) > 1e-8f ? new Vec3(a.X / s, a.Y / s, a.Z / s) : Zero;

        public bool Equals(Vec3 other) => X == other.X && Y == other.Y && Z == other.Z;
        public override bool Equals(object obj) => obj is Vec3 other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(X, Y, Z);
        public override string ToString() => $"({X:F2}, {Y:F2}, {Z:F2})";
    }

    /// <summary>
    /// 同一シードから完全に同一の乱数列を生成する xorshift64* 擬似乱数生成器。
    /// </summary>
    public sealed class DeterministicRng
    {
        private ulong _state;
        private bool _hasSpareGaussian;
        private float _spareGaussian;

        public DeterministicRng(int seed)
        {
            ulong s = (ulong)(uint)seed;
            _state = s == 0UL ? 0x9E3779B97F4A7C15UL : (s ^ 0xBF58476D1CE4E5B9UL);
            // ウォームアップ
            NextUInt64();
            NextUInt64();
        }

        public ulong NextUInt64()
        {
            ulong x = _state;
            x ^= x >> 12;
            x ^= x << 25;
            x ^= x >> 27;
            _state = x;
            return x * 0x2545F4914F6CDD1DUL;
        }

        /// <summary>0.0 以上 1.0 未満の一様乱数。</summary>
        public float NextFloat()
        {
            return (NextUInt64() >> 40) * (1.0f / 16777216.0f);
        }

        /// <summary>min 以上 max 以下の実数乱数。</summary>
        public float Range(float min, float max)
        {
            return min + (max - min) * NextFloat();
        }

        /// <summary>min 以上 max 未満の整数乱数。</summary>
        public int RangeInt(int min, int maxExclusive)
        {
            if (maxExclusive <= min) return min;
            uint span = (uint)(maxExclusive - min);
            return min + (int)((NextUInt64() >> 32) % span);
        }

        /// <summary>平均 0、標準偏差 1 の正規分布乱数（Box-Muller法）。</summary>
        public float NextGaussian()
        {
            if (_hasSpareGaussian)
            {
                _hasSpareGaussian = false;
                return _spareGaussian;
            }

            float u1 = Math.Max(1e-7f, NextFloat());
            float u2 = NextFloat();
            float r = (float)Math.Sqrt(-2.0 * Math.Log(u1));
            double theta = 2.0 * Math.PI * u2;
            _spareGaussian = r * (float)Math.Sin(theta);
            _hasSpareGaussian = true;
            return r * (float)Math.Cos(theta);
        }
    }

    /// <summary>
    /// ヒープ確保ゼロの値型 xorshift64* 擬似乱数生成器（<see cref="DeterministicRng"/> と完全同一列）。
    /// 関数間では必ず ref 渡しで引き回し、値コピーによる同一乱数再生成を防ぐこと。
    /// </summary>
    public struct FastDeterministicRng
    {
        private ulong _state;
        private bool _hasSpareGaussian;
        private float _spareGaussian;

        public FastDeterministicRng(int seed)
        {
            ulong s = (ulong)(uint)seed;
            _state = s == 0UL ? 0x9E3779B97F4A7C15UL : (s ^ 0xBF58476D1CE4E5B9UL);
            _hasSpareGaussian = false;
            _spareGaussian = 0f;
            NextUInt64();
            NextUInt64();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ulong NextUInt64()
        {
            ulong x = _state;
            x ^= x >> 12;
            x ^= x << 25;
            x ^= x >> 27;
            _state = x;
            return x * 0x2545F4914F6CDD1DUL;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float NextFloat()
        {
            return (NextUInt64() >> 40) * (1.0f / 16777216.0f);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float Range(float min, float max)
        {
            return min + (max - min) * NextFloat();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int RangeInt(int min, int maxExclusive)
        {
            if (maxExclusive <= min) return min;
            uint span = (uint)(maxExclusive - min);
            return min + (int)((NextUInt64() >> 32) % span);
        }

        public float NextGaussian()
        {
            if (_hasSpareGaussian)
            {
                _hasSpareGaussian = false;
                return _spareGaussian;
            }

            float u1 = Math.Max(1e-7f, NextFloat());
            float u2 = NextFloat();
            float r = (float)Math.Sqrt(-2.0 * Math.Log(u1));
            double theta = 2.0 * Math.PI * u2;
            _spareGaussian = r * (float)Math.Sin(theta);
            _hasSpareGaussian = true;
            return r * (float)Math.Cos(theta);
        }
    }

    public static class MathEx
    {
        public static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);
        public static bool IsFinite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);
        public static float Sanitize(float v, float fallback = 0f) => IsFinite(v) ? v : fallback;
        public static double Sanitize(double v, double fallback = 0.0) => IsFinite(v) ? v : fallback;

        public static float Clamp(float v, float min, float max)
        {
            float lo = min <= max ? min : max;
            float hi = min <= max ? max : min;
            if (float.IsNaN(v)) return (lo <= 0f && hi >= 0f) ? 0f : lo;
            return v < lo ? lo : (v > hi ? hi : v);
        }

        public static int Clamp(int v, int min, int max)
        {
            int lo = min <= max ? min : max;
            int hi = min <= max ? max : min;
            return v < lo ? lo : (v > hi ? hi : v);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static double Clamp(double v, double min, double max)
        {
            double lo = min <= max ? min : max;
            double hi = min <= max ? max : min;
            if (double.IsNaN(v)) return (lo <= 0.0 && hi >= 0.0) ? 0.0 : lo;
            return v < lo ? lo : (v > hi ? hi : v);
        }

        /// <summary>x^1.25 = x * sqrt(sqrt(x))（Math.Pow 回避用の高速厳密計算）。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static double FastPow125(double x)
        {
            if (x <= 0.0) return 0.0;
            return x * Math.Sqrt(Math.Sqrt(x));
        }

        public static float Clamp01(float v) => Clamp(v, 0f, 1f);
        public static float Lerp(float a, float b, float t) => a + (b - a) * Clamp01(t);

        public static float DbToLinear(float db)
        {
            if (float.IsNaN(db)) return 1f;
            if (db <= -160f) return 0f;
            if (db > 60f) db = 60f;
            return (float)Math.Pow(10.0, db / 20.0);
        }

        public static float LinearToDb(float linear)
        {
            float safe = IsFinite(linear) ? Math.Max(1e-7f, linear) : 1e-7f;
            return 20f * (float)Math.Log10(safe);
        }
    }
}
