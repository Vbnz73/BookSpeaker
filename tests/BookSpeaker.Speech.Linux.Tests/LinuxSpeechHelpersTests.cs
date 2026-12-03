using System.Buffers.Binary;
using System.Reflection;
using System.Text;
using BookSpeaker.Core.Models;
using BookSpeaker.Speech.Linux;
using Xunit;

namespace BookSpeaker.Speech.Linux.Tests;

public sealed class LinuxSpeechHelpersTests
{
    [Fact]
    public void WavHeaderParser_ParsesStandardPcmWavHeader()
    {
        var wav = new byte[48];
        Encoding.ASCII.GetBytes("RIFF").CopyTo(wav, 0);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(4, 4), 40);
        Encoding.ASCII.GetBytes("WAVE").CopyTo(wav, 8);
        Encoding.ASCII.GetBytes("fmt ").CopyTo(wav, 12);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(16, 4), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(wav.AsSpan(20, 2), 1); // PCM
        BinaryPrimitives.WriteUInt16LittleEndian(wav.AsSpan(22, 2), 1); // Mono
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(24, 4), 24000);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(28, 4), 48000);
        BinaryPrimitives.WriteUInt16LittleEndian(wav.AsSpan(32, 2), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(wav.AsSpan(34, 2), 16);
        Encoding.ASCII.GetBytes("data").CopyTo(wav, 36);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(40, 4), 4);

        var ok = WavHeaderParser.TryParse(wav, out var format);

        Assert.True(ok);
        Assert.Equal(24000, format.SampleRate);
        Assert.Equal(1, format.Channels);
        Assert.Equal(16, format.BitsPerSample);
        Assert.Equal(44, format.DataOffset);
    }

    [Fact]
    public void ScalePcm16InPlace_ScalesSamplesAccurately()
    {
        var pcm = new byte[4];
        BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(0, 2), 10000);
        BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(2, 2), -10000);

        WavHeaderParser.ScalePcm16InPlace(pcm, 0.5f);

        Assert.Equal((short)5000, BinaryPrimitives.ReadInt16LittleEndian(pcm.AsSpan(0, 2)));
        Assert.Equal((short)-5000, BinaryPrimitives.ReadInt16LittleEndian(pcm.AsSpan(2, 2)));
    }

    [Fact]
    public void ScalePcm16InPlace_SilencesAtZeroVolume()
    {
        var pcm = new byte[4];
        BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(0, 2), 12345);
        BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(2, 2), -23456);

        WavHeaderParser.ScalePcm16InPlace(pcm, 0f);

        Assert.All(pcm, b => Assert.Equal(0, b));
    }

    [Fact]
    public void ParseRhVoiceInfo_ExtractsNameLanguageGender()
    {
        var infoText = """
            # RHVoice voice descriptor
            name=Aleksandr
            language=Russian
            gender=male
            """;

        var map = LinuxTtsDiscovery.ParseRhVoiceInfo(infoText);

        Assert.Equal("Aleksandr", map["name"]);
        Assert.Equal("Russian", map["language"]);
        Assert.Equal("male", map["gender"]);
        Assert.Equal("ru-RU", LinuxTtsDiscovery.MapLanguageNameToCulture(map["language"]));
    }

    [Theory]
    [InlineData(-10, 50, "1.50", 80)]
    [InlineData(0, 100, "1.00", 165)]
    [InlineData(10, 180, "0.50", 285)]
    public void RateMappings_StayWithinSafeEngineRanges(int rate, int expectedRh, string expectedPiper, int expectedEspeak)
    {
        Assert.Equal(expectedRh, LinuxTtsDiscovery.MapRateToRhVoicePercent(rate));
        Assert.Equal(expectedPiper, LinuxTtsDiscovery.MapRateToPiperLengthScale(rate));
        Assert.Equal(expectedEspeak, LinuxTtsDiscovery.MapRateToEspeakWpm(rate));
    }

    [Fact]
    public void LinuxDiagnosticsReport_IncludesAudioAndEngineSummary()
    {
        var voices = new[]
        {
            new VoiceDescriptor("rhvoice:aleksandr", "RHVoice: Aleksandr", "ru-RU", "male", "", "RHVoice", true, "RHVoice")
        };

        var report = LinuxSpeechDiagnostics.BuildReport(
            Assembly.GetExecutingAssembly(),
            "/home/user/.local/share/BookSpeaker/settings.json",
            "/home/user/.local/share/BookSpeaker/logs",
            voices,
            new LinuxAudioPlayerInfo("paplay", "/usr/bin/paplay"));

        Assert.Contains("Linux Native", report);
        Assert.Contains("paplay", report);
        Assert.Contains("RHVoice: 1", report);
        Assert.Contains("RHVoice: Aleksandr", report);
    }
}
