using BookSpeaker.Core.Models;
using Xunit;

namespace BookSpeaker.Speech.Tests;

public sealed class CompositeSpeechEngineTests
{
    [Fact]
    public void GetInstalledVoices_CombinesX64AndX86AndDeduplicatesPreferringX64()
    {
        using var x64 = new FakeSpeechEngine(
        [
            new VoiceDescriptor("irina", "Microsoft Irina Desktop", "ru-RU", "Female", "Adult", "x64", true, "x64"),
            new VoiceDescriptor("zira", "Microsoft Zira Desktop", "en-US", "Female", "Adult", "x64", true, "x64")
        ]);

        using var x86 = new FakeSpeechEngine(
        [
            new VoiceDescriptor("irina-32", "Microsoft Irina Desktop", "ru-RU", "Female", "Adult", "x86 dup", true, "x86"),
            new VoiceDescriptor("aidar", "Aidar", "ru-RU", "Male", "Adult", "x86", true, "x86"),
            new VoiceDescriptor("baya", "Baya", "ru-RU", "Female", "Adult", "x86", true, "x86"),
            new VoiceDescriptor("kseniya", "Kseniya", "ru-RU", "Female", "Adult", "x86", true, "x86"),
            new VoiceDescriptor("eugene", "Eugene", "ru-RU", "Male", "Adult", "x86", true, "x86"),
            new VoiceDescriptor("xenia", "Xenia", "ru-RU", "Female", "Adult", "x86", true, "x86")
        ]);

        using var composite = new CompositeSpeechEngine(x64, x86);
        var voices = composite.GetInstalledVoices();

        Assert.Equal(7, voices.Count);
        Assert.Equal("x64", voices.Single(v => v.Name == "Microsoft Irina Desktop").Architecture);
        Assert.Equal("x64", voices.Single(v => v.Name == "Microsoft Zira Desktop").Architecture);
        Assert.Equal("x86", voices.Single(v => v.Name == "Aidar").Architecture);
        Assert.Equal("x86", voices.Single(v => v.Name == "Baya").Architecture);
        Assert.Equal("x86", voices.Single(v => v.Name == "Kseniya").Architecture);
        Assert.Equal("x86", voices.Single(v => v.Name == "Eugene").Architecture);
        Assert.Equal("x86", voices.Single(v => v.Name == "Xenia").Architecture);
    }

    [Fact]
    public void SwitchingFromX64ToX86DuringPlayback_CancelsX64AndRestartsBlockOnX86()
    {
        using var x64 = new FakeSpeechEngine(
        [
            new VoiceDescriptor("irina", "Microsoft Irina Desktop", "ru-RU", "Female", "Adult", "x64", true, "x64")
        ]);

        using var x86 = new FakeSpeechEngine(
        [
            new VoiceDescriptor("aidar", "Aidar", "ru-RU", "Male", "Adult", "x86", true, "x86")
        ]);

        using var composite = new CompositeSpeechEngine(x64, x86);
        using var controller = new SpeechPlaybackController(composite);

        _ = composite.GetInstalledVoices();
        controller.SetRate(2);
        controller.SetVolume(80);
        controller.SetVoice("Microsoft Irina Desktop");

        var doc = new BookDocument
        {
            Id = "doc-x86",
            SourcePath = @"C:\Books\book.fb2",
            Title = "Книга",
            Blocks =
            [
                new BookBlock(0, null, BookBlockKind.Paragraph, "Первый абзац."),
                new BookBlock(1, null, BookBlockKind.Paragraph, "Второй абзац.")
            ]
        };

        controller.LoadDocument(doc);
        controller.PlayFrom(0);

        Assert.Single(x64.SpokenCalls);
        Assert.Empty(x86.SpokenCalls);

        // Переключаемся на 32-разрядный голос Aidar во время чтения.
        controller.SetVoice("Aidar");

        Assert.True(x64.CancelAllCallCount > 0);
        Assert.Single(x86.SpokenCalls);
        Assert.Equal("Aidar", x86.SpokenCalls[0].VoiceName);
        Assert.Equal("Первый абзац.", x86.SpokenCalls[0].Text);
        Assert.Equal(2, x86.Rate);
        Assert.Equal(80, x86.Volume);

        // После завершения на x86 контроллер переходит ко второму абзацу также на x86.
        x86.CompleteLast();
        Assert.Equal(1, controller.CurrentBlockIndex);
        Assert.Equal(2, x86.SpokenCalls.Count);
        Assert.Equal("Второй абзац.", x86.SpokenCalls[1].Text);
    }

    [Fact]
    public void Dispose_DisposesBothEngines()
    {
        var x64 = new FakeSpeechEngine();
        var x86 = new FakeSpeechEngine();
        var composite = new CompositeSpeechEngine(x64, x86);

        composite.Dispose();

        Assert.True(x64.IsDisposed);
        Assert.True(x86.IsDisposed);
    }
}
