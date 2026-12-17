using BookSpeaker.Core.Models;
using BookSpeaker.Core.Speech;
using Xunit;

namespace BookSpeaker.Speech.Tests;

public sealed class SpeechPlaybackControllerTests
{
    private static BookDocument CreateBook(params string[] paragraphs) =>
        new()
        {
            Id = "book-1",
            SourcePath = @"C:\Books\test.fb2",
            Title = "Тест",
            Blocks = paragraphs
                .Select((text, index) => new BookBlock(index, null, BookBlockKind.Paragraph, text))
                .ToList()
        };

    [Fact]
    public void LoadDocument_RestoresSavedBlockWithoutAutoPlaying()
    {
        using var engine = new FakeSpeechEngine();
        using var controller = new SpeechPlaybackController(engine);

        controller.LoadDocument(CreateBook("Блок 0", "Блок 1", "Блок 2"), initialBlockIndex: 2);

        Assert.Equal(PlaybackState.Idle, controller.State);
        Assert.Equal(2, controller.CurrentBlockIndex);
        Assert.Empty(engine.SpokenCalls);
    }

    [Fact]
    public void PlayFrom_AdvancesOneBlockAtATimeAndStopsAtEnd()
    {
        using var engine = new FakeSpeechEngine();
        using var controller = new SpeechPlaybackController(engine);
        controller.LoadDocument(CreateBook("Первый абзац.", "Второй абзац.", "Третий абзац."));

        controller.PlayFrom(0);

        Assert.Equal(PlaybackState.Playing, controller.State);
        Assert.Single(engine.SpokenCalls);
        Assert.Equal("Первый абзац.", engine.SpokenCalls[0].Text);

        engine.CompleteLast();
        Assert.Equal(1, controller.CurrentBlockIndex);
        Assert.Equal(2, engine.SpokenCalls.Count);
        Assert.Equal("Второй абзац.", engine.SpokenCalls[1].Text);

        engine.CompleteLast();
        Assert.Equal(2, controller.CurrentBlockIndex);
        Assert.Equal(3, engine.SpokenCalls.Count);
        Assert.Equal("Третий абзац.", engine.SpokenCalls[2].Text);

        engine.CompleteLast();
        Assert.Equal(PlaybackState.Idle, controller.State);
        Assert.Equal(2, controller.CurrentBlockIndex);
        Assert.Equal(1, engine.MaxConcurrentUtterances);
    }

    [Fact]
    public void PlayFrom_LongBlock_SplitsIntoChunksAndKeepsSameBlockIndexUntilFinished()
    {
        using var engine = new FakeSpeechEngine();
        using var controller = new SpeechPlaybackController(engine, maxChunkLength: 50);

        var longParagraph = "Первое длинное предложение абзаца для разбиения. Второе длинное предложение того же абзаца.";
        controller.LoadDocument(CreateBook(longParagraph, "Следующий абзац."));

        controller.PlayFrom(0);

        Assert.Equal(0, controller.CurrentBlockIndex);
        Assert.Single(engine.SpokenCalls);
        Assert.True(engine.SpokenCalls[0].Text.Length <= 50);

        engine.CompleteLast();
        Assert.Equal(0, controller.CurrentBlockIndex);
        Assert.Equal(2, engine.SpokenCalls.Count);

        engine.CompleteLast();
        Assert.Equal(1, controller.CurrentBlockIndex);
        Assert.Equal("Следующий абзац.", engine.SpokenCalls[2].Text);
    }

    [Fact]
    public void PauseResumeAndStop_FollowExactStateTransitionsAndStopPreservesCurrentBlock()
    {
        using var engine = new FakeSpeechEngine();
        using var controller = new SpeechPlaybackController(engine, maxChunkLength: 40);
        var states = new List<PlaybackState>();
        controller.StateChanged += (_, e) => states.Add(e.Snapshot.State);

        controller.LoadDocument(CreateBook("Первое длинное предложение. Второе длинное предложение.", "Блок 2."));

        controller.PlayFrom(0);
        engine.CompleteLast(); // перешли ко 2-му фрагменту блока 0

        controller.Pause();
        Assert.Equal(PlaybackState.Paused, controller.State);

        controller.Resume();
        Assert.Equal(PlaybackState.Playing, controller.State);

        controller.Stop();
        Assert.Equal(PlaybackState.Idle, controller.State);
        Assert.Equal(0, controller.CurrentBlockIndex);
        Assert.Contains(PlaybackState.Stopping, states);

        // После «Стоп» повторное чтение начинается с начала сохранённого абзаца (chunk 0).
        controller.PlayFrom(controller.CurrentBlockIndex);
        Assert.Equal(0, engine.LastToken!.BlockIndex);
        Assert.Equal(0, engine.LastToken!.ChunkIndex);
    }

    [Fact]
    public void LateEventFromCancelledSession_IsCompletelyIgnored()
    {
        using var engine = new FakeSpeechEngine();
        using var controller = new SpeechPlaybackController(engine);
        controller.LoadDocument(CreateBook("Абзац 0", "Абзац 1", "Абзац 2", "Абзац 3"));

        controller.PlayFrom(0);
        var staleToken0 = engine.LastToken!;

        // Быстро переходим к абзацу 1 и 2.
        controller.NextBlock();
        var staleToken1 = engine.LastToken!;
        controller.NextBlock();
        var activeToken2 = engine.LastToken!;

        Assert.Equal(2, controller.CurrentBlockIndex);
        Assert.Equal(PlaybackState.Playing, controller.State);
        Assert.Equal(1, engine.MaxConcurrentUtterances);

        // Запоздалые события от отменённых заданий НЕ должны двигать позицию или менять состояние.
        engine.CompleteToken(staleToken0, cancelled: false);
        engine.CompleteToken(staleToken1, cancelled: true);
        engine.CompleteToken(staleToken1, cancelled: false, error: new InvalidOperationException("Запоздалая ошибка"));

        Assert.Equal(2, controller.CurrentBlockIndex);
        Assert.Equal(PlaybackState.Playing, controller.State);
        Assert.Equal(3, engine.SpokenCalls.Count);

        // Только актуальный токен переводит на абзац 3.
        engine.CompleteToken(activeToken2, cancelled: false);
        Assert.Equal(3, controller.CurrentBlockIndex);
        Assert.Equal("Абзац 3", engine.SpokenCalls[3].Text);
    }

    [Fact]
    public void EngineErrorDuringSpeakCompleted_TransitionsToErrorAndDoesNotAdvance()
    {
        using var engine = new FakeSpeechEngine();
        using var controller = new SpeechPlaybackController(engine);
        controller.LoadDocument(CreateBook("Абзац 0", "Абзац 1"));

        controller.PlayFrom(0);
        engine.CompleteLast(cancelled: false, error: new InvalidOperationException("Сбой аудиоустройства"));

        Assert.Equal(PlaybackState.Error, controller.State);
        Assert.Equal(0, controller.CurrentBlockIndex);
        Assert.Contains("Сбой аудиоустройства", controller.LastErrorMessage);
        Assert.Single(engine.SpokenCalls);
    }

    [Fact]
    public void SetVoiceDuringPlayback_SafelyRestartsCurrentBlockFromBeginningWithNewVoice()
    {
        using var engine = new FakeSpeechEngine();
        using var controller = new SpeechPlaybackController(engine, maxChunkLength: 40);
        controller.LoadDocument(CreateBook("Первое длинное предложение. Второе длинное предложение.", "Блок 2."));

        controller.PlayFrom(0);
        engine.CompleteLast(); // сейчас читается 2-й фрагмент блока 0 голосом Voice One
        Assert.Equal("Voice One", engine.SpokenCalls[^1].VoiceName);
        Assert.Equal(1, engine.LastToken!.ChunkIndex);

        controller.SetVoice("Voice Two");

        Assert.Equal(PlaybackState.Playing, controller.State);
        Assert.Equal(0, controller.CurrentBlockIndex);
        Assert.Equal("Voice Two", engine.SpokenCalls[^1].VoiceName);
        Assert.Equal(0, engine.LastToken!.ChunkIndex);
        Assert.Equal(1, engine.MaxConcurrentUtterances);
    }

    [Fact]
    public void SetVoiceWhilePaused_RestartsCurrentBlockWithNewVoiceOnResume()
    {
        using var engine = new FakeSpeechEngine();
        using var controller = new SpeechPlaybackController(engine);
        controller.LoadDocument(CreateBook("Абзац 0", "Абзац 1"));

        controller.PlayFrom(0);
        controller.Pause();
        controller.SetVoice("Voice Two");

        Assert.Equal(PlaybackState.Paused, controller.State);
        Assert.Single(engine.SpokenCalls); // не начал говорить самопроизвольно во время паузы

        controller.Resume();
        Assert.Equal(PlaybackState.Playing, controller.State);
        Assert.Equal(2, engine.SpokenCalls.Count);
        Assert.Equal("Voice Two", engine.SpokenCalls[1].VoiceName);
        Assert.Equal(0, engine.LastToken!.BlockIndex);
    }

    [Fact]
    public void SpeakTestPhrase_SpeaksAndReturnsToIdleOnCompletion()
    {
        using var engine = new FakeSpeechEngine();
        using var controller = new SpeechPlaybackController(engine);

        controller.SpeakTestPhrase("Тестовая фраза.");

        Assert.Equal(PlaybackState.Playing, controller.State);
        Assert.Single(engine.SpokenCalls);
        Assert.Equal("Тестовая фраза.", engine.SpokenCalls[0].Text);

        engine.CompleteLast();
        Assert.Equal(PlaybackState.Idle, controller.State);
    }

    [Fact]
    public void SpeakTestPhrase_LongTextIsChunkedAndDoesNotChangeBookPosition()
    {
        using var engine = new FakeSpeechEngine();
        using var controller = new SpeechPlaybackController(engine, maxChunkLength: 40);
        controller.LoadDocument(CreateBook("Первый абзац.", "Второй абзац."), initialBlockIndex: 1);
        var longText = "Это длинный вставленный текст для быстрой озвучки. " +
                       "Он должен разбиваться на несколько коротких фрагментов без потери продолжения.";

        controller.SpeakTestPhrase(longText);

        Assert.Equal(1, controller.CurrentBlockIndex);
        Assert.Single(engine.SpokenCalls);
        Assert.True(engine.SpokenCalls[0].Text.Length <= 40);

        while (controller.State == PlaybackState.Playing)
            engine.CompleteLast();

        Assert.True(engine.SpokenCalls.Count > 1);
        Assert.Equal(1, controller.CurrentBlockIndex);
        Assert.Equal(PlaybackState.Idle, controller.State);
    }

    [Fact]
    public void Dispose_CancelsSpeechAndDisposesEngine()
    {
        var engine = new FakeSpeechEngine();
        var controller = new SpeechPlaybackController(engine);
        controller.LoadDocument(CreateBook("Абзац 0"));
        controller.PlayFrom(0);

        controller.Dispose();

        Assert.True(engine.IsDisposed);
        Assert.True(engine.CancelAllCallCount > 0);
    }
}
