namespace BookSpeaker.Core.Models;

/// <summary>
/// Сохраняемые пользовательские настройки и последняя открытая позиция.
/// </summary>
public sealed class AppSettings
{
    public string? SelectedVoiceId { get; set; }
    public string? SelectedVoiceName { get; set; }
    public bool HasCompletedFirstRun { get; set; }
    public int SpeechRate { get; set; } = 0;
    public int Volume { get; set; } = 100;
    public string? LastBookPath { get; set; }
    public string? LastArchiveEntryName { get; set; }
    public string? LastEncodingName { get; set; }
    public int LastBlockIndex { get; set; } = 0;
    public double WindowWidth { get; set; } = 1180;
    public double WindowHeight { get; set; } = 780;
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public bool IsWindowMaximized { get; set; }
    public double ReadingFontSize { get; set; } = 16.0;
    public string Theme { get; set; } = "Light";
    public Dictionary<string, ReadingPosition> BookPositions { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public AppSettings ClampValues()
    {
        SpeechRate = Math.Clamp(SpeechRate, -10, 10);
        Volume = Math.Clamp(Volume, 0, 100);
        LastBlockIndex = Math.Max(0, LastBlockIndex);

        if (double.IsNaN(ReadingFontSize) || double.IsInfinity(ReadingFontSize))
        {
            ReadingFontSize = 16.0;
        }
        else
        {
            ReadingFontSize = Math.Clamp(Math.Round(ReadingFontSize, 1), 11.0, 36.0);
        }

        if (!string.Equals(Theme, "Dark", StringComparison.OrdinalIgnoreCase))
        {
            Theme = "Light";
        }
        else
        {
            Theme = "Dark";
        }

        if (double.IsNaN(WindowWidth) || double.IsInfinity(WindowWidth) || WindowWidth < 640)
        {
            WindowWidth = 1180;
        }

        if (double.IsNaN(WindowHeight) || double.IsInfinity(WindowHeight) || WindowHeight < 480)
        {
            WindowHeight = 780;
        }

        if (WindowLeft is double left && (double.IsNaN(left) || double.IsInfinity(left)))
        {
            WindowLeft = null;
        }

        if (WindowTop is double top && (double.IsNaN(top) || double.IsInfinity(top)))
        {
            WindowTop = null;
        }

        BookPositions ??= new Dictionary<string, ReadingPosition>(StringComparer.OrdinalIgnoreCase);
        return this;
    }
}
