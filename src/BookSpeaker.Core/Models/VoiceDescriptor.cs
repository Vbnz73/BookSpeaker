namespace BookSpeaker.Core.Models;

/// <summary>
/// Описание установленного голоса SAPI5 (x64 или x86 через процесс-посредник).
/// </summary>
public sealed record VoiceDescriptor(
    string Id,
    string Name,
    string CultureName,
    string Gender,
    string Age,
    string Description,
    bool Enabled,
    string Architecture = "x64")
{
    public string DisplayName
    {
        get
        {
            var archTag = string.IsNullOrWhiteSpace(Architecture) ? string.Empty : $" [{Architecture}]";
            return string.IsNullOrWhiteSpace(CultureName)
                ? $"{Name}{archTag}"
                : $"{Name} ({CultureName}){archTag}";
        }
    }
}
