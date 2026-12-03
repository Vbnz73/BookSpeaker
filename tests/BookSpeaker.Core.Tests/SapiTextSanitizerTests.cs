using BookSpeaker.Core.Text;
using Xunit;

namespace BookSpeaker.Core.Tests;

public sealed class SapiTextSanitizerTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \r\n\t  ")]
    public void PrepareForSapi_ReturnsEmpty_ForBlankInput(string? input)
    {
        Assert.Equal(string.Empty, SapiTextSanitizer.PrepareForSapi(input));
    }

    [Fact]
    public void PrepareForSapi_AppendsPeriodToLinesWithoutTerminalPunctuation()
    {
        var input = "Глава первая\r\nНачало истории!\nВопрос?\nМноготочие…\nУже с точкой.";

        var result = SapiTextSanitizer.PrepareForSapi(input);

        Assert.Equal("Глава первая. Начало истории! Вопрос? Многоточие… Уже с точкой.", result);
    }

    [Fact]
    public void PrepareForSapi_SplitsLongTextWithoutPeriods_ToPreventSileroCrash()
    {
        // Silero делит текст только по точке и падает при длинных фрагментах без точки (~900+).
        var words = Enumerable.Range(1, 200).Select(i => $"слово{i}");
        var longSentence = string.Join(", ", words);

        var result = SapiTextSanitizer.PrepareForSapi(longSentence, maxSentenceLength: 400);

        Assert.NotEmpty(result);
        var segments = result.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.True(segments.Length >= 4);
        Assert.All(segments, segment => Assert.True(segment.Length <= 405, $"Сегмент длиной {segment.Length} превышает допустимый предел."));
    }

    [Fact]
    public void PrepareForSapi_SplitsLongUnbrokenToken()
    {
        var unbroken = new string('а', 950);

        var result = SapiTextSanitizer.PrepareForSapi(unbroken, maxSentenceLength: 400);

        var segments = result.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.True(segments.Length >= 3);
        Assert.All(segments, segment => Assert.True(segment.Length <= 405));
    }

    [Fact]
    public void PrepareForSapi_PreservesAngleBrackets_ForSvsfIsNotXml()
    {
        var input = "<некорректный тег> текст книги";

        var result = SapiTextSanitizer.PrepareForSapi(input);

        Assert.Equal("<некорректный тег> текст книги.", result);
    }
}
