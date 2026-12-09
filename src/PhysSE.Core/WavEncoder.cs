using System;
using System.IO;
using System.Text;

namespace PhysSE.Core
{
    /// <summary>
    /// UnityEngine 非依存の RIFF/WAV エンコーダ (16-bit PCM / 24-bit PCM / 32-bit IEEE Float)。
    /// </summary>
    public static class WavEncoder
    {
        public static void WriteWavFile(string filePath, RenderResult result, WavBitDepth bitDepth)
        {
            if (string.IsNullOrWhiteSpace(filePath)) throw new ArgumentException("出力パスが空です。", nameof(filePath));
            if (result == null) throw new ArgumentNullException(nameof(result));

            string dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            byte[] bytes = EncodeToBytes(result.Samples, result.Channels, result.SampleRate, bitDepth);
            File.WriteAllBytes(filePath, bytes);
        }

        public static byte[] EncodeToBytes(float[] samples, int channels, int sampleRate, WavBitDepth bitDepth)
        {
            if (samples == null) throw new ArgumentNullException(nameof(samples));
            if (channels < 1 || channels > 2) throw new ArgumentOutOfRangeException(nameof(channels));
            if (sampleRate < 8000) throw new ArgumentOutOfRangeException(nameof(sampleRate));

            ushort bitsPerSample = (ushort)(int)bitDepth;
            ushort audioFormat = bitDepth == WavBitDepth.Float32 ? (ushort)3 : (ushort)1;
            int bytesPerSample = bitsPerSample / 8;
            int blockAlign = channels * bytesPerSample;
            int byteRate = sampleRate * blockAlign;
            int dataSize = samples.Length * bytesPerSample;
            int riffChunkSize = 36 + dataSize;

            using (var ms = new MemoryStream(44 + dataSize))
            using (var bw = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: false))
            {
                bw.Write(Encoding.ASCII.GetBytes("RIFF"));
                bw.Write(riffChunkSize);
                bw.Write(Encoding.ASCII.GetBytes("WAVE"));

                bw.Write(Encoding.ASCII.GetBytes("fmt "));
                bw.Write(16); // fmt chunk size
                bw.Write(audioFormat);
                bw.Write((ushort)channels);
                bw.Write(sampleRate);
                bw.Write(byteRate);
                bw.Write((ushort)blockAlign);
                bw.Write(bitsPerSample);

                bw.Write(Encoding.ASCII.GetBytes("data"));
                bw.Write(dataSize);

                if (bitDepth == WavBitDepth.Pcm16)
                {
                    for (int i = 0; i < samples.Length; i++)
                    {
                        float s = MathEx.Clamp(MathEx.Sanitize(samples[i], 0f), -1.0f, 1.0f);
                        short pcm = (short)Math.Round(s * 32767.0f);
                        bw.Write(pcm);
                    }
                }
                else if (bitDepth == WavBitDepth.Pcm24)
                {
                    for (int i = 0; i < samples.Length; i++)
                    {
                        float s = MathEx.Clamp(MathEx.Sanitize(samples[i], 0f), -1.0f, 1.0f);
                        int pcm24 = (int)Math.Round(s * 8388607.0);
                        bw.Write((byte)(pcm24 & 0xFF));
                        bw.Write((byte)((pcm24 >> 8) & 0xFF));
                        bw.Write((byte)((pcm24 >> 16) & 0xFF));
                    }
                }
                else
                {
                    for (int i = 0; i < samples.Length; i++)
                    {
                        bw.Write(MathEx.Clamp(MathEx.Sanitize(samples[i], 0f), -1.0f, 1.0f));
                    }
                }

                bw.Flush();
                return ms.ToArray();
            }
        }
    }
}
