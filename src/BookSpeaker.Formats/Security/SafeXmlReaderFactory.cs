using System.Xml;

namespace BookSpeaker.Formats.Security;

/// <summary>
/// Создаёт безопасный XmlReader с полным запретом DTD и внешних XML-сущностей.
/// </summary>
public static class SafeXmlReaderFactory
{
    public const long DefaultMaxCharactersInDocument = 100_000_000;

    public static XmlReaderSettings CreateSettings(long maxCharactersInDocument = DefaultMaxCharactersInDocument) =>
        new()
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            MaxCharactersFromEntities = 0,
            MaxCharactersInDocument = maxCharactersInDocument,
            Async = true,
            CloseInput = false
        };

    public static XmlReader Create(Stream stream, long maxCharactersInDocument = DefaultMaxCharactersInDocument)
    {
        ArgumentNullException.ThrowIfNull(stream);
        EncodingRegistration.EnsureRegistered();
        return XmlReader.Create(stream, CreateSettings(maxCharactersInDocument));
    }
}
