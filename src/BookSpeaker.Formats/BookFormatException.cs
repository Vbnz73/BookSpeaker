namespace BookSpeaker.Formats;

/// <summary>
/// Исключение при разборе неподдерживаемого, повреждённого или небезопасного файла книги.
/// </summary>
public sealed class BookFormatException : Exception
{
    public BookFormatException(string message)
        : base(message)
    {
    }

    public BookFormatException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
