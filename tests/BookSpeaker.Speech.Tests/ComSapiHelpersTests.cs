using System.Reflection;
using BookSpeaker.Core.Models;
using BookSpeaker.Speech;
using Xunit;

namespace BookSpeaker.Speech.Tests;

public sealed class ComSapiHelpersTests
{
    [Theory]
    [InlineData("419", "ru-RU")]
    [InlineData("409", "en-US")]
    [InlineData("419;409", "ru-RU")]
    [InlineData(" 419 ", "ru-RU")]
    [InlineData("", "")]
    [InlineData(null, "")]
    [InlineData("not-hex", "")]
    public void ParseSapiLanguageToCulture_ParsesHexLcids(string? raw, string expected)
    {
        var actual = ComSapiSpeechEngine.ParseSapiLanguageToCulture(raw);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(-10, 0f)]
    [InlineData(0, 0f)]
    [InlineData(50, 0.5f)]
    [InlineData(100, 1f)]
    [InlineData(150, 1f)]
    public void VolumePercentToScalar_ClampsAndConvertsToUnitInterval(int percent, float expected)
    {
        var actual = ProcessAudioVolumeController.VolumePercentToScalar(percent);
        Assert.Equal(expected, actual, precision: 4);
    }

    [Fact]
    public void DiagnosticsReport_IncludesSileroAndComSapiSummary()
    {
        var voices = new[]
        {
            new VoiceDescriptor(
                @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Speech\Voices\TokenEnums\SileroTTS\aidar",
                "Aidar (Russian)",
                "ru-RU",
                "Male",
                "Adult",
                "Silero TTS SAPI5",
                true,
                "x64"),
            new VoiceDescriptor(
                "ms-irina",
                "Microsoft Irina Desktop",
                "ru-RU",
                "Female",
                "Adult",
                "Microsoft",
                true,
                "x64")
        };

        var snapshot = SapiDiagnostics.Collect(
            Assembly.GetExecutingAssembly(),
            @"C:\Users\Test\AppData\Local\BookSpeaker\settings.json",
            @"C:\Users\Test\AppData\Local\BookSpeaker\logs",
            voices,
            speechInitError: null,
            x86BridgeStatus: "Активен");

        var report = snapshot.ToFormattedReport();

        Assert.Contains("COM SAPI.SpVoice", report);
        Assert.Contains("Silero: 1", report);
        Assert.Contains("Aidar (Russian) [x64]", report);
        Assert.Contains("Microsoft Irina Desktop [x64]", report);
    }
}
