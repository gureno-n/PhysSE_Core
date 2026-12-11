using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace PhysSE.Core
{
    /// <summary>
    /// UnityEngine 非依存の Pure C# RGB24 PNG エンコーダ＋簡易ビットマップフォント描画ユーティリティ。
    /// System.IO.Compression.DeflateStream のみを使用し外部ライブラリ依存ゼロ。
    /// </summary>
    public static class PngWriter
    {
        private static readonly uint[] CrcTable = BuildCrcTable();

        private static uint[] BuildCrcTable()
        {
            var table = new uint[256];
            for (uint n = 0; n < 256; n++)
            {
                uint c = n;
                for (int k = 0; k < 8; k++)
                {
                    c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : (c >> 1);
                }
                table[n] = c;
            }
            return table;
        }

        public static byte[] EncodeRgb24(int width, int height, byte[] rgbPixels)
        {
            if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
            if (rgbPixels == null || rgbPixels.Length < width * height * 3)
                throw new ArgumentException("RGB バッファサイズが不足しています。", nameof(rgbPixels));

            int stride = width * 3;
            byte[] rawScanlines = new byte[height * (1 + stride)];
            for (int y = 0; y < height; y++)
            {
                int rowStart = y * (1 + stride);
                rawScanlines[rowStart] = 0; // Filter type 0 (None)
                Buffer.BlockCopy(rgbPixels, y * stride, rawScanlines, rowStart + 1, stride);
            }

            byte[] zlibPayload = CompressZlib(rawScanlines);

            using (var ms = new MemoryStream())
            {
                // PNG Signature
                ms.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, 0, 8);

                // IHDR
                byte[] ihdr = new byte[13];
                WriteUInt32BE(ihdr, 0, (uint)width);
                WriteUInt32BE(ihdr, 4, (uint)height);
                ihdr[8] = 8; // Bit depth
                ihdr[9] = 2; // Color type: RGB
                ihdr[10] = 0;
                ihdr[11] = 0;
                ihdr[12] = 0;
                WriteChunk(ms, "IHDR", ihdr);

                // IDAT
                WriteChunk(ms, "IDAT", zlibPayload);

                // IEND
                WriteChunk(ms, "IEND", Array.Empty<byte>());
                return ms.ToArray();
            }
        }

        public static void WritePngFile(string filePath, int width, int height, byte[] rgbPixels)
        {
            string dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllBytes(filePath, EncodeRgb24(width, height, rgbPixels));
        }

        private static byte[] CompressZlib(byte[] raw)
        {
            uint adler = ComputeAdler32(raw);
            using (var ms = new MemoryStream())
            {
                ms.WriteByte(0x78);
                ms.WriteByte(0x9C);
                using (var ds = new DeflateStream(ms, CompressionLevel.Fastest, leaveOpen: true))
                {
                    ds.Write(raw, 0, raw.Length);
                }
                byte[] adlerBytes = new byte[4];
                WriteUInt32BE(adlerBytes, 0, adler);
                ms.Write(adlerBytes, 0, 4);
                return ms.ToArray();
            }
        }

        private static uint ComputeAdler32(byte[] data)
        {
            const uint mod = 65521;
            uint s1 = 1;
            uint s2 = 0;
            for (int i = 0; i < data.Length; i++)
            {
                s1 = (s1 + data[i]) % mod;
                s2 = (s2 + s1) % mod;
            }
            return (s2 << 16) | s1;
        }

        private static void WriteChunk(Stream stream, string type, byte[] data)
        {
            byte[] typeBytes = Encoding.ASCII.GetBytes(type);
            byte[] lenBytes = new byte[4];
            WriteUInt32BE(lenBytes, 0, (uint)data.Length);
            stream.Write(lenBytes, 0, 4);
            stream.Write(typeBytes, 0, 4);
            if (data.Length > 0) stream.Write(data, 0, data.Length);

            uint crc = 0xFFFFFFFFu;
            for (int i = 0; i < typeBytes.Length; i++)
                crc = CrcTable[(crc ^ typeBytes[i]) & 0xFF] ^ (crc >> 8);
            for (int i = 0; i < data.Length; i++)
                crc = CrcTable[(crc ^ data[i]) & 0xFF] ^ (crc >> 8);
            crc ^= 0xFFFFFFFFu;

            byte[] crcBytes = new byte[4];
            WriteUInt32BE(crcBytes, 0, crc);
            stream.Write(crcBytes, 0, 4);
        }

        private static void WriteUInt32BE(byte[] buf, int offset, uint val)
        {
            buf[offset] = (byte)((val >> 24) & 0xFF);
            buf[offset + 1] = (byte)((val >> 16) & 0xFF);
            buf[offset + 2] = (byte)((val >> 8) & 0xFF);
            buf[offset + 3] = (byte)(val & 0xFF);
        }

        // --- 簡易 2D ラスタ描画ヘルパー (スペクトログラム & 波形描画用) ---

        public static void SetPixel(byte[] rgb, int w, int h, int x, int y, byte r, byte g, byte b)
        {
            if (x < 0 || x >= w || y < 0 || y >= h) return;
            int idx = (y * w + x) * 3;
            rgb[idx] = r;
            rgb[idx + 1] = g;
            rgb[idx + 2] = b;
        }

        public static void BlendPixel(byte[] rgb, int w, int h, int x, int y, byte r, byte g, byte b, float alpha)
        {
            if (x < 0 || x >= w || y < 0 || y >= h) return;
            if (alpha <= 0f) return;
            if (alpha >= 1f) { SetPixel(rgb, w, h, x, y, r, g, b); return; }
            int idx = (y * w + x) * 3;
            float inv = 1f - alpha;
            rgb[idx] = (byte)Math.Min(255, Math.Max(0, (int)Math.Round(rgb[idx] * inv + r * alpha)));
            rgb[idx + 1] = (byte)Math.Min(255, Math.Max(0, (int)Math.Round(rgb[idx + 1] * inv + g * alpha)));
            rgb[idx + 2] = (byte)Math.Min(255, Math.Max(0, (int)Math.Round(rgb[idx + 2] * inv + b * alpha)));
        }

        public static void FillRect(byte[] rgb, int w, int h, int x0, int y0, int rw, int rh, byte r, byte g, byte b)
        {
            int x1 = Math.Min(w, x0 + rw);
            int y1 = Math.Min(h, y0 + rh);
            x0 = Math.Max(0, x0);
            y0 = Math.Max(0, y0);
            for (int y = y0; y < y1; y++)
            {
                int row = y * w * 3;
                for (int x = x0; x < x1; x++)
                {
                    int idx = row + x * 3;
                    rgb[idx] = r;
                    rgb[idx + 1] = g;
                    rgb[idx + 2] = b;
                }
            }
        }

        public static void DrawHLine(byte[] rgb, int w, int h, int x0, int x1, int y, byte r, byte g, byte b)
        {
            if (y < 0 || y >= h) return;
            int minX = Math.Max(0, Math.Min(x0, x1));
            int maxX = Math.Min(w - 1, Math.Max(x0, x1));
            for (int x = minX; x <= maxX; x++)
                SetPixel(rgb, w, h, x, y, r, g, b);
        }

        public static void DrawVLine(byte[] rgb, int w, int h, int x, int y0, int y1, byte r, byte g, byte b)
        {
            if (x < 0 || x >= w) return;
            int minY = Math.Max(0, Math.Min(y0, y1));
            int maxY = Math.Min(h - 1, Math.Max(y0, y1));
            for (int y = minY; y <= maxY; y++)
                SetPixel(rgb, w, h, x, y, r, g, b);
        }

        public static void DrawLine(byte[] rgb, int w, int h, int x0, int y0, int x1, int y1, byte r, byte g, byte b)
        {
            int dx = Math.Abs(x1 - x0);
            int sx = x0 < x1 ? 1 : -1;
            int dy = -Math.Abs(y1 - y0);
            int sy = y0 < y1 ? 1 : -1;
            int err = dx + dy;

            while (true)
            {
                SetPixel(rgb, w, h, x0, y0, r, g, b);
                if (x0 == x1 && y0 == y1) break;
                int e2 = 2 * err;
                if (e2 >= dy)
                {
                    err += dy;
                    x0 += sx;
                }
                if (e2 <= dx)
                {
                    err += dx;
                    y0 += sy;
                }
            }
        }

        public static void DrawText5x7(byte[] rgb, int w, int h, int x, int y, string text, byte r, byte g, byte b, int scale = 1)
        {
            if (string.IsNullOrEmpty(text)) return;
            int cursor = x;
            foreach (char ch in text)
            {
                if (Glyphs.TryGetValue(char.ToUpperInvariant(ch), out byte[] cols))
                {
                    for (int cx = 0; cx < 5; cx++)
                    {
                        byte col = cols[cx];
                        for (int cy = 0; cy < 7; cy++)
                        {
                            if ((col & (1 << cy)) != 0)
                                FillRect(rgb, w, h, cursor + cx * scale, y + cy * scale, scale, scale, r, g, b);
                        }
                    }
                }
                cursor += 6 * scale;
            }
        }

        private static readonly Dictionary<char, byte[]> Glyphs = new Dictionary<char, byte[]>
        {
            ['0'] = new byte[] { 0x3E, 0x51, 0x49, 0x45, 0x3E },
            ['1'] = new byte[] { 0x00, 0x42, 0x7F, 0x40, 0x00 },
            ['2'] = new byte[] { 0x42, 0x61, 0x51, 0x49, 0x46 },
            ['3'] = new byte[] { 0x21, 0x41, 0x45, 0x4B, 0x31 },
            ['4'] = new byte[] { 0x18, 0x14, 0x12, 0x7F, 0x10 },
            ['5'] = new byte[] { 0x27, 0x45, 0x45, 0x45, 0x39 },
            ['6'] = new byte[] { 0x3C, 0x4A, 0x49, 0x49, 0x30 },
            ['7'] = new byte[] { 0x01, 0x71, 0x09, 0x05, 0x03 },
            ['8'] = new byte[] { 0x36, 0x49, 0x49, 0x49, 0x36 },
            ['9'] = new byte[] { 0x06, 0x49, 0x49, 0x29, 0x1E },
            ['A'] = new byte[] { 0x7E, 0x11, 0x11, 0x11, 0x7E },
            ['B'] = new byte[] { 0x7F, 0x49, 0x49, 0x49, 0x36 },
            ['C'] = new byte[] { 0x3E, 0x41, 0x41, 0x41, 0x22 },
            ['D'] = new byte[] { 0x7F, 0x41, 0x41, 0x22, 0x1C },
            ['E'] = new byte[] { 0x7F, 0x49, 0x49, 0x49, 0x41 },
            ['F'] = new byte[] { 0x7F, 0x09, 0x09, 0x09, 0x01 },
            ['G'] = new byte[] { 0x3E, 0x41, 0x49, 0x49, 0x7A },
            ['H'] = new byte[] { 0x7F, 0x08, 0x08, 0x08, 0x7F },
            ['I'] = new byte[] { 0x00, 0x41, 0x7F, 0x41, 0x00 },
            ['J'] = new byte[] { 0x20, 0x40, 0x41, 0x3F, 0x01 },
            ['K'] = new byte[] { 0x7F, 0x08, 0x14, 0x22, 0x41 },
            ['L'] = new byte[] { 0x7F, 0x40, 0x40, 0x40, 0x40 },
            ['M'] = new byte[] { 0x7F, 0x02, 0x0C, 0x02, 0x7F },
            ['N'] = new byte[] { 0x7F, 0x04, 0x08, 0x10, 0x7F },
            ['O'] = new byte[] { 0x3E, 0x41, 0x41, 0x41, 0x3E },
            ['P'] = new byte[] { 0x7F, 0x09, 0x09, 0x09, 0x06 },
            ['Q'] = new byte[] { 0x3E, 0x41, 0x51, 0x21, 0x5E },
            ['R'] = new byte[] { 0x7F, 0x09, 0x19, 0x29, 0x46 },
            ['S'] = new byte[] { 0x46, 0x49, 0x49, 0x49, 0x31 },
            ['T'] = new byte[] { 0x01, 0x01, 0x7F, 0x01, 0x01 },
            ['U'] = new byte[] { 0x3F, 0x40, 0x40, 0x40, 0x3F },
            ['V'] = new byte[] { 0x1F, 0x20, 0x40, 0x20, 0x1F },
            ['W'] = new byte[] { 0x3F, 0x40, 0x38, 0x40, 0x3F },
            ['X'] = new byte[] { 0x63, 0x14, 0x08, 0x14, 0x63 },
            ['Y'] = new byte[] { 0x07, 0x08, 0x70, 0x08, 0x07 },
            ['Z'] = new byte[] { 0x61, 0x51, 0x49, 0x45, 0x43 },
            ['.'] = new byte[] { 0x00, 0x60, 0x60, 0x00, 0x00 },
            [','] = new byte[] { 0x00, 0x50, 0x30, 0x00, 0x00 },
            ['-'] = new byte[] { 0x08, 0x08, 0x08, 0x08, 0x08 },
            ['+'] = new byte[] { 0x08, 0x08, 0x3E, 0x08, 0x08 },
            [':'] = new byte[] { 0x00, 0x36, 0x36, 0x00, 0x00 },
            ['/'] = new byte[] { 0x20, 0x10, 0x08, 0x04, 0x02 },
            ['|'] = new byte[] { 0x00, 0x00, 0x7F, 0x00, 0x00 },
            ['('] = new byte[] { 0x00, 0x1C, 0x22, 0x41, 0x00 },
            [')'] = new byte[] { 0x00, 0x41, 0x22, 0x1C, 0x00 },
            ['%'] = new byte[] { 0x23, 0x13, 0x08, 0x64, 0x62 },
            ['='] = new byte[] { 0x14, 0x14, 0x14, 0x14, 0x14 },
            ['_'] = new byte[] { 0x40, 0x40, 0x40, 0x40, 0x40 },
            ['<'] = new byte[] { 0x08, 0x14, 0x22, 0x41, 0x00 },
            ['>'] = new byte[] { 0x00, 0x41, 0x22, 0x14, 0x08 },
            ['@'] = new byte[] { 0x3E, 0x41, 0x5D, 0x55, 0x1E },
            [' '] = new byte[] { 0x00, 0x00, 0x00, 0x00, 0x00 }
        };
    }
}
