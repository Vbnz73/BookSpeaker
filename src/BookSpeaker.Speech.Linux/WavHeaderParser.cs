using System.Buffers.Binary;
using System.Text;

namespace BookSpeaker.Speech.Linux;

public sealed record WavFormatInfo(
    int SampleRate,
    int Channels,
    int BitsPerSample,
    int DataOffset);

/// <summary>
/// Разбор заголовка WAV (RIFF/WAVE) и масштабирование 16-битного PCM в реальном времени.
/// </summary>
public static class WavHeaderParser
{
    public static bool TryParse(ReadOnlySpan<byte> data, out WavFormatInfo format)
    {
        format = default!;

        if (data.Length < 44)
        {
            return false;
        }

        if (Encoding.ASCII.GetString(data[..4]) != "RIFF"
            || Encoding.ASCII.GetString(data.Slice(8, 4)) != "WAVE")
        {
            return false;
        }

        var sampleRate = 22050;
        var channels = 1;
        var bitsPerSample = 16;
        var foundFmt = false;

        var offset = 12;
        while (offset + 8 <= data.Length)
        {
            var chunkId = Encoding.ASCII.GetString(data.Slice(offset, 4));
            var chunkSize = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset + 4, 4));
            var chunkDataStart = offset + 8;

            if (chunkId == "fmt " && chunkDataStart + 16 <= data.Length)
            {
                channels = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(chunkDataStart + 2, 2));
                sampleRate = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(chunkDataStart + 4, 4));
                bitsPerSample = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(chunkDataStart + 14, 2));
                foundFmt = sampleRate > 0 && channels > 0 && bitsPerSample > 0;
            }
            else if (chunkId == "data")
            {
                if (!foundFmt)
                {
                    return false;
                }

                format = new WavFormatInfo(sampleRate, channels, bitsPerSample, chunkDataStart);
                return true;
            }

            if (chunkSize < 0)
            {
                break;
            }

            var paddedSize = chunkSize + (chunkSize & 1);
            var nextOffset = chunkDataStart + paddedSize;
            if (nextOffset <= offset || nextOffset > data.Length)
            {
                break;
            }

            offset = nextOffset;
        }

        return false;
    }

    /// <summary>
    /// Применяет громкость (0.0..1.0) к буферу 16-битных знаковых PCM-сэмплов (little-endian).
    /// </summary>
    public static void ScalePcm16InPlace(Span<byte> pcmBytes, float volumeScalar)
    {
        var clamped = Math.Clamp(volumeScalar, 0f, 1f);
        if (clamped >= 0.999f)
        {
            return;
        }

        if (clamped <= 0.001f)
        {
            pcmBytes.Clear();
            return;
        }

        var sampleCount = pcmBytes.Length / 2;
        for (var i = 0; i < sampleCount; i++)
        {
            var byteIndex = i * 2;
            var sample = BinaryPrimitives.ReadInt16LittleEndian(pcmBytes.Slice(byteIndex, 2));
            var scaled = (int)MathF.Round(sample * clamped);
            scaled = Math.Clamp(scaled, short.MinValue, short.MaxValue);
            BinaryPrimitives.WriteInt16LittleEndian(pcmBytes.Slice(byteIndex, 2), (short)scaled);
        }
    }
}
