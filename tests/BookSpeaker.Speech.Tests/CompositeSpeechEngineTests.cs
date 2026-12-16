using BookSpeaker.Core.Models;
using BookSpeaker.Core.Speech;
using Xunit;

namespace BookSpeaker.Speech.Tests;

public sealed class CompositeSpeechEngineTests
{
    [Fact]
    public void GetInstalledVoices_CombinesSapiAndPiperWithoutDeduplicatingSameName()
    {
        using var sapi = new FakeSpeechEngine(
        [
            new VoiceDescriptor("sapi:irina", "Irina", "ru-RU", "Female", "Adult", "SAPI5 voice", true, "x64", "SAPI5")
        ]);
        using var piper = new FakeSpeechEngine(
        [
            new VoiceDescriptor("piper:irina", "Irina", "ru-RU", "Female", "Adult", "Piper voice", true, "x64", "Piper"),
            new VoiceDescriptor("piper:mari", "Mari", "ru-RU", "Female", "Adult", "Mari", true, "x64", "Piper"),
            new VoiceDescriptor("piper:dedok", "Дедок", "ru-RU", "Male", "Adult", "Sushkov V4", true, "x64", "Piper")
        ]);

        using var composite = new CompositeSpeechEngine(new ISpeechEngine[] { sapi, piper });
        var voices = composite.GetInstalledVoices();

        Assert.Equal(4, voices.Count);
        Assert.Equal(2, voices.Count(v => v.Name == "Irina"));
        Assert.Contains(voices, v => v.Id == "sapi:irina" && v.Engine == "SAPI5");
        Assert.Contains(voices, v => v.Id == "piper:irina" && v.Engine == "Piper");
        Assert.Contains(voices, v => v.Name == "Mari" && v.Engine == "Piper");
        Assert.Contains(voices, v => v.Name == "Дедок" && v.Engine == "Piper");
    }

    [Fact]
    public void SwitchingFromSapiToPiperDuringPlayback_CancelsSapiAndContinuesOnPiper()
    {
        using var sapi = new FakeSpeechEngine(
        [
            new VoiceDescriptor("sapi:irina", "Irina", "ru-RU", "Female", "Adult", "SAPI5", true, "x64", "SAPI5")
        ]);
        using var piper = new FakeSpeechEngine(
        [
            new VoiceDescriptor("piper:mari", "Mari", "ru-RU", "Female", "Adult", "Piper", true, "x64", "Piper")
        ]);

        using var composite = new CompositeSpeechEngine(new ISpeechEngine[] { sapi, piper });
        using var controller = new SpeechPlaybackController(composite);

        controller.SetRate(2);
        controller.SetVolume(80);
        controller.SetVoice("sapi:irina");

        var document = new BookDocument
        {
            Id = "doc-mixed-engines",
            SourcePath = @"C:\Books\book.fb2",
            Title = "Книга",
            Blocks =
            [
                new BookBlock(0, null, BookBlockKind.Paragraph, "Первый абзац."),
                new BookBlock(1, null, BookBlockKind.Paragraph, "Второй абзац.")
            ]
        };

        controller.LoadDocument(document);
        controller.PlayFrom(0);

        Assert.Single(sapi.SpokenCalls);
        Assert.Empty(piper.SpokenCalls);

        controller.SetVoice("piper:mari");

        Assert.True(sapi.CancelAllCallCount > 0);
        Assert.Equal(100, sapi.Volume);
        Assert.Equal(80, piper.Volume);
        Assert.Single(piper.SpokenCalls);
        Assert.Equal("Mari", piper.SpokenCalls[0].VoiceName);
        Assert.Equal("Первый абзац.", piper.SpokenCalls[0].Text);
        Assert.Equal(2, piper.Rate);
        Assert.Equal(80, piper.Volume);

        controller.SetVolume(65);
        Assert.Equal(100, sapi.Volume);
        Assert.Equal(65, piper.Volume);

        piper.CompleteLast();
        Assert.Equal(1, controller.CurrentBlockIndex);
        Assert.Equal("Второй абзац.", piper.SpokenCalls[1].Text);

        controller.SetVoice("sapi:irina");
        Assert.Equal(100, piper.Volume);
        Assert.Equal(65, sapi.Volume);
    }

    [Fact]
    public void Dispose_DisposesAllEngines()
    {
        var sapi = new FakeSpeechEngine();
        var piper = new FakeSpeechEngine();
        var composite = new CompositeSpeechEngine(new ISpeechEngine[] { sapi, piper });

        composite.Dispose();

        Assert.True(sapi.IsDisposed);
        Assert.True(piper.IsDisposed);
    }
}
