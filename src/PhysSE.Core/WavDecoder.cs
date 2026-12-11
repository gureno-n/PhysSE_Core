using System;
using System.IO;
using System.Text;

namespace PhysSE.Core
{
    public sealed class WavAudioData
    {
        public float[] Samples { get; }
        public int Channels { get; }
        public int SampleRate { get; }
        public WavBitDepth BitDepth { get; }
        public int FrameCount => Channels > 0 ? Samples.Length / Channels : 0;
        public float DurationSec => SampleRate > 0 ? (float)FrameCount / SampleRate : 0f;

        public WavAudioData(float[] samples, int channels, int sampleRate, WavBitDepth bitDepth)
        {
            Samples = samples ?? Array.Empty<float>();
            Channels = channels;
            SampleRate = sampleRate;
            BitDepth = bitDepth;
        }
    }

    public readonly struct WavHeaderInfo
    {
        public int SourceChannels { get; }
        public int OutputChannels { get; }
        public int SampleRate { get; }
        public ushort EffectiveFormat { get; }
        public ushort BitsPerSample { get; }
        public int BlockAlign { get; }
        public long DataOffset { get; }
        public long DataSizeBytes { get; }
        public long FrameCount { get; }
        public long DecodedPcmBytes { get; }
        public WavBitDepth BitDepth { get; }

        public WavHeaderInfo(
            int sourceChannels,
            int outputChannels,
            int sampleRate,
            ushort effectiveFormat,
            ushort bitsPerSample,
            int blockAlign,
            long dataOffset,
            long dataSizeBytes,
            long frameCount,
            long decodedPcmBytes,
            WavBitDepth bitDepth)
        {
            SourceChannels = sourceChannels;
            OutputChannels = outputChannels;
            SampleRate = sampleRate;
            EffectiveFormat = effectiveFormat;
            BitsPerSample = bitsPerSample;
            BlockAlign = blockAlign;
            DataOffset = dataOffset;
            DataSizeBytes = dataSizeBytes;
            FrameCount = frameCount;
            DecodedPcmBytes = decodedPcmBytes;
            BitDepth = bitDepth;
        }
    }

    /// <summary>
    /// UnityEngine 非依存の堅牢な RIFF/WAVE デコーダ (8/16/24/32-bit PCM, 32-bit Float, 拡張チャンクスキップ対応)。
    /// 全文丸読みを避け、ストリーム先読みで形式・整列・フレーム数・PCM 予算を事前検証してからデコードする。
    /// </summary>
    public static class WavDecoder
    {
        /// <summary>
        /// 単一 WAV デコードで既定許可するデコード済み PCM バイト上限（128 MiB）。
        /// </summary>
        public const long DefaultMaxDecodedPcmBytes = 128L * 1024L * 1024L;

        public static WavHeaderInfo InspectWavFileHeader(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("WAV ファイルパスが空です。", nameof(filePath));
            if (!File.Exists(filePath))
                throw new FileNotFoundException($"WAV ファイルが見つかりません: {filePath}", filePath);

            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                return InspectStreamHeader(fs);
            }
        }

        public static WavHeaderInfo InspectStreamHeader(Stream stream)
        {
            if (stream == null)
                throw new ArgumentNullException(nameof(stream));
            if (!stream.CanRead || !stream.CanSeek)
                throw new ArgumentException("シーク・読み取り可能なストリームが必要です。", nameof(stream));
            if (stream.Length < 44)
                throw new InvalidDataException("有効な WAV データではありません（ヘッダ長不足）。");

            stream.Position = 0;
            using (var br = new BinaryReader(stream, Encoding.ASCII, leaveOpen: true))
            {
                string riff = ReadAsciiTag(br);
                if (riff != "RIFF")
                    throw new InvalidDataException($"RIFF ヘッダが見つかりません: '{riff}'");

                br.ReadUInt32(); // file size - 8
                string wave = ReadAsciiTag(br);
                if (wave != "WAVE")
                    throw new InvalidDataException($"WAVE 識別子が見つかりません: '{wave}'");

                bool hasFmt = false;
                bool hasData = false;
                ushort audioFormat = 0;
                ushort channels = 0;
                int sampleRate = 0;
                ushort blockAlign = 0;
                ushort bitsPerSample = 0;
                ushort subFormatTag = 0;
                long dataOffset = 0;
                long dataSize = 0;

                while (stream.Position + 8 <= stream.Length)
                {
                    string chunkId = ReadAsciiTag(br);
                    uint rawChunkSize = br.ReadUInt32();
                    long chunkStart = stream.Position;
                    long remaining = stream.Length - chunkStart;
                    if (rawChunkSize > remaining)
                    {
                        if (hasFmt && hasData)
                            break;
                        throw new InvalidDataException($"WAV チャンク '{chunkId}' のサイズ ({rawChunkSize}) がファイル末尾を超えています。");
                    }

                    long chunkSize = rawChunkSize;
                    long pad = chunkSize & 1L;
                    long nextChunkPos = chunkStart + chunkSize + pad;

                    if (chunkId == "fmt ")
                    {
                        if (chunkSize < 16)
                            throw new InvalidDataException($"WAV fmt チャンクが不正な長さです: {chunkSize}");

                        audioFormat = br.ReadUInt16();
                        channels = br.ReadUInt16();
                        sampleRate = br.ReadInt32();
                        br.ReadUInt32(); // byteRate
                        blockAlign = br.ReadUInt16();
                        bitsPerSample = br.ReadUInt16();

                        if (audioFormat == 0xFFFE)
                        {
                            if (chunkSize < 40)
                                throw new InvalidDataException("WAVE_FORMAT_EXTENSIBLE の fmt チャンク長が不足しています。");
                            br.ReadUInt16(); // cbSize
                            br.ReadUInt16(); // validBitsPerSample
                            br.ReadUInt32(); // channelMask
                            subFormatTag = br.ReadUInt16(); // first 2 bytes of SubFormat GUID (1=PCM, 3=Float)
                        }
                        hasFmt = true;
                    }
                    else if (chunkId == "data" && !hasData)
                    {
                        dataOffset = chunkStart;
                        dataSize = chunkSize;
                        hasData = true;
                    }

                    stream.Position = Math.Min(stream.Length, nextChunkPos);
                }

                if (!hasFmt || !hasData)
                    throw new InvalidDataException("WAV に必須の fmt または data チャンクが見つかりません。");
                if (channels < 1 || channels > 8)
                    throw new InvalidDataException($"非対応のチャンネル数です: {channels}");
                if (sampleRate < 8000 || sampleRate > 192000)
                    throw new InvalidDataException($"非対応のサンプルレートです: {sampleRate}");

                ushort effectiveFormat = audioFormat == 0xFFFE ? subFormatTag : audioFormat;
                WavBitDepth bitDepth;
                if (effectiveFormat == 1 && bitsPerSample == 16)
                    bitDepth = WavBitDepth.Pcm16;
                else if (effectiveFormat == 1 && bitsPerSample == 24)
                    bitDepth = WavBitDepth.Pcm24;
                else if (effectiveFormat == 1 && bitsPerSample == 32)
                    bitDepth = WavBitDepth.Float32;
                else if (effectiveFormat == 3 && bitsPerSample == 32)
                    bitDepth = WavBitDepth.Float32;
                else if (effectiveFormat == 1 && bitsPerSample == 8)
                    bitDepth = WavBitDepth.Pcm16;
                else
                    throw new InvalidDataException($"非対応の WAV フォーマットです (format={effectiveFormat}, bits={bitsPerSample})。");

                int bytesPerSample = bitsPerSample / 8;
                int expectedBlockAlign = channels * bytesPerSample;
                if (blockAlign != expectedBlockAlign)
                    throw new InvalidDataException($"WAV blockAlign が不整合です (expected={expectedBlockAlign}, actual={blockAlign})。");
                if (dataSize % expectedBlockAlign != 0)
                    throw new InvalidDataException($"WAV data チャンク長 ({dataSize}) が blockAlign ({expectedBlockAlign}) の整数倍ではありません。");

                long frameCount = dataSize / expectedBlockAlign;
                int outChannels = channels <= 2 ? channels : 2;
                long decodedPcmBytes;
                try
                {
                    decodedPcmBytes = checked(frameCount * outChannels * sizeof(float));
                }
                catch (OverflowException ex)
                {
                    throw new InvalidDataException("WAV デコード後の PCM サイズが 64-bit 範囲を超過しました。", ex);
                }

                return new WavHeaderInfo(
                    channels,
                    outChannels,
                    sampleRate,
                    effectiveFormat,
                    bitsPerSample,
                    expectedBlockAlign,
                    dataOffset,
                    dataSize,
                    frameCount,
                    decodedPcmBytes,
                    bitDepth);
            }
        }

        public static WavAudioData ReadWavFile(string filePath)
        {
            return ReadWavFile(filePath, DefaultMaxDecodedPcmBytes);
        }

        public static WavAudioData ReadWavFile(string filePath, long maxDecodedPcmBytes)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("WAV ファイルパスが空です。", nameof(filePath));
            if (!File.Exists(filePath))
                throw new FileNotFoundException($"WAV ファイルが見つかりません: {filePath}", filePath);

            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                return DecodeFromStream(fs, maxDecodedPcmBytes);
            }
        }

        public static WavAudioData DecodeFromBytes(byte[] bytes)
        {
            return DecodeFromBytes(bytes, DefaultMaxDecodedPcmBytes);
        }

        public static WavAudioData DecodeFromBytes(byte[] bytes, long maxDecodedPcmBytes)
        {
            if (bytes == null || bytes.Length < 44)
                throw new InvalidDataException("有効な WAV データではありません（ヘッダ長不足）。");

            using (var ms = new MemoryStream(bytes, writable: false))
            {
                return DecodeFromStream(ms, maxDecodedPcmBytes);
            }
        }

        public static WavAudioData DecodeFromStream(Stream stream, long maxDecodedPcmBytes = DefaultMaxDecodedPcmBytes)
        {
            WavHeaderInfo header = InspectStreamHeader(stream);
            if (maxDecodedPcmBytes <= 0)
                throw new ArgumentOutOfRangeException(nameof(maxDecodedPcmBytes), "PCM メモリ予算は正の値である必要があります。");

            long outSamples64;
            try
            {
                outSamples64 = checked(header.FrameCount * header.OutputChannels);
            }
            catch (OverflowException ex)
            {
                throw new InvalidDataException("WAV サンプル数が 64-bit 範囲を超過しました。", ex);
            }

            if (outSamples64 > int.MaxValue || header.DecodedPcmBytes > maxDecodedPcmBytes)
            {
                throw new InvalidOperationException(
                    $"WAV デコード済み PCM サイズ {header.DecodedPcmBytes / (1024.0 * 1024.0):F2} MiB が上限 {maxDecodedPcmBytes / (1024.0 * 1024.0):F2} MiB を超過するため読み込みを拒否しました (frames={header.FrameCount}, ch={header.OutputChannels})。");
            }

            float[] samples = new float[(int)outSamples64];
            if (header.FrameCount == 0)
                return new WavAudioData(samples, header.OutputChannels, header.SampleRate, header.BitDepth);

            stream.Position = header.DataOffset;
            int blockAlign = header.BlockAlign;
            int bytesPerSample = header.BitsPerSample / 8;
            int framesPerChunk = Math.Max(1, 65536 / blockAlign);
            byte[] chunkBuf = new byte[framesPerChunk * blockAlign];

            long remainingFrames = header.FrameCount;
            int outIndex = 0;

            while (remainingFrames > 0)
            {
                int batchFrames = (int)Math.Min(remainingFrames, framesPerChunk);
                int bytesToRead = batchFrames * blockAlign;
                int totalRead = 0;
                while (totalRead < bytesToRead)
                {
                    int n = stream.Read(chunkBuf, totalRead, bytesToRead - totalRead);
                    if (n <= 0)
                        throw new EndOfStreamException("WAV data チャンクの途中でストリーム末尾に到達しました。");
                    totalRead += n;
                }

                DecodeChunkFrames(
                    chunkBuf,
                    batchFrames,
                    header.SourceChannels,
                    header.OutputChannels,
                    header.EffectiveFormat,
                    header.BitsPerSample,
                    bytesPerSample,
                    blockAlign,
                    samples,
                    ref outIndex);

                remainingFrames -= batchFrames;
            }

            return new WavAudioData(samples, header.OutputChannels, header.SampleRate, header.BitDepth);
        }

        private static void DecodeChunkFrames(
            byte[] raw,
            int frameCount,
            int srcChannels,
            int outChannels,
            ushort effectiveFormat,
            ushort bitsPerSample,
            int bytesPerSample,
            int blockAlign,
            float[] dst,
            ref int outIndex)
        {
            if (effectiveFormat == 1 && bitsPerSample == 16)
            {
                const float inv = 1.0f / 32768.0f;
                for (int f = 0; f < frameCount; f++)
                {
                    int frameOff = f * blockAlign;
                    for (int c = 0; c < outChannels; c++)
                    {
                        int off = frameOff + c * 2;
                        short v = (short)(raw[off] | (raw[off + 1] << 8));
                        dst[outIndex++] = v * inv;
                    }
                }
                return;
            }

            if (effectiveFormat == 1 && bitsPerSample == 24)
            {
                const float inv = 1.0f / 8388608.0f;
                for (int f = 0; f < frameCount; f++)
                {
                    int frameOff = f * blockAlign;
                    for (int c = 0; c < outChannels; c++)
                    {
                        int off = frameOff + c * 3;
                        int v = raw[off] | (raw[off + 1] << 8) | (raw[off + 2] << 16);
                        if ((v & 0x800000) != 0) v |= unchecked((int)0xFF000000);
                        dst[outIndex++] = v * inv;
                    }
                }
                return;
            }

            if (effectiveFormat == 1 && bitsPerSample == 32)
            {
                const double inv = 1.0 / 2147483648.0;
                for (int f = 0; f < frameCount; f++)
                {
                    int frameOff = f * blockAlign;
                    for (int c = 0; c < outChannels; c++)
                    {
                        int v = BitConverter.ToInt32(raw, frameOff + c * 4);
                        dst[outIndex++] = (float)(v * inv);
                    }
                }
                return;
            }

            if (effectiveFormat == 3 && bitsPerSample == 32)
            {
                for (int f = 0; f < frameCount; f++)
                {
                    int frameOff = f * blockAlign;
                    for (int c = 0; c < outChannels; c++)
                    {
                        float v = BitConverter.ToSingle(raw, frameOff + c * 4);
                        dst[outIndex++] = (float.IsNaN(v) || float.IsInfinity(v)) ? 0f : v;
                    }
                }
                return;
            }

            if (effectiveFormat == 1 && bitsPerSample == 8)
            {
                for (int f = 0; f < frameCount; f++)
                {
                    int frameOff = f * blockAlign;
                    for (int c = 0; c < outChannels; c++)
                    {
                        dst[outIndex++] = (raw[frameOff + c] - 128) / 128.0f;
                    }
                }
                return;
            }

            throw new InvalidDataException($"非対応の WAV フォーマットです (format={effectiveFormat}, bits={bitsPerSample})。");
        }

        private static string ReadAsciiTag(BinaryReader br)
        {
            byte[] tag = br.ReadBytes(4);
            if (tag.Length < 4)
                throw new EndOfStreamException("WAV チャンクタグの読み取り途中で EOF に到達しました。");
            return Encoding.ASCII.GetString(tag);
        }
    }
}
