namespace BookSpeaker.Core.Models;

/// <summary>
/// Unified description of a voice exposed by SAPI5 or a bundled speech engine.
/// </summary>
public sealed record VoiceDescriptor(
    string Id,
    string Name,
    string CultureName,
    string Gender,
    string Age,
    string Description,
    bool Enabled,
    string Architecture = "x64",
    string Engine = "SAPI5")
{
    public string DisplayName
    {
        get
        {
            var engineTag = string.Equals(Engine, "Piper", StringComparison.OrdinalIgnoreCase)
                ? "Piper"
                : Architecture;
            var tag = string.IsNullOrWhiteSpace(engineTag) ? string.Empty : $" [{engineTag}]";
            return string.IsNullOrWhiteSpace(CultureName)
                ? $"{Name}{tag}"
                : $"{Name} ({CultureName}){tag}";
        }
    }
}
