using Avalonia;
using Avalonia.Media;
using BookSpeaker.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BookSpeaker.App.Linux.ViewModels;

public sealed class BookBlockItemViewModel : ObservableObject
{
    private bool _isActive;
    private double _baseFontSize;
    private bool _isDarkTheme;

    public BookBlockItemViewModel(BookBlock block, double baseFontSize, bool isDarkTheme)
    {
        Block = block;
        _baseFontSize = baseFontSize;
        _isDarkTheme = isDarkTheme;
    }

    public BookBlock Block { get; }
    public int Index => Block.Id;
    public BookBlockKind Kind => Block.Kind;
    public string DisplayText => Block.Text;
    public string ParagraphLabel => $"Абзац {Block.Id + 1}";

    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (SetProperty(ref _isActive, value))
            {
                OnPropertyChanged(nameof(CardBackground));
                OnPropertyChanged(nameof(CardBorderBrush));
            }
        }
    }

    public void UpdateVisualStyle(double baseFontSize, bool isDarkTheme)
    {
        var fontChanged = Math.Abs(_baseFontSize - baseFontSize) > 0.01;
        var themeChanged = _isDarkTheme != isDarkTheme;
        _baseFontSize = baseFontSize;
        _isDarkTheme = isDarkTheme;

        if (fontChanged)
        {
            OnPropertyChanged(nameof(ComputedFontSize));
        }

        if (themeChanged)
        {
            OnPropertyChanged(nameof(CardBackground));
            OnPropertyChanged(nameof(CardBorderBrush));
            OnPropertyChanged(nameof(TextForeground));
        }
    }

    public double ComputedFontSize => Kind switch
    {
        BookBlockKind.Title => Math.Round(_baseFontSize * 1.45, 1),
        BookBlockKind.ChapterHeading or BookBlockKind.SectionHeading => Math.Round(_baseFontSize * 1.22, 1),
        BookBlockKind.Subtitle => Math.Round(_baseFontSize * 1.1, 1),
        _ => _baseFontSize
    };

    public FontWeight ComputedFontWeight => Kind switch
    {
        BookBlockKind.Title or BookBlockKind.ChapterHeading or BookBlockKind.SectionHeading or BookBlockKind.Subtitle => FontWeight.SemiBold,
        _ => FontWeight.Normal
    };

    public FontStyle ComputedFontStyle => Kind switch
    {
        BookBlockKind.Epigraph or BookBlockKind.Citation or BookBlockKind.PoemLine or BookBlockKind.Subtitle => FontStyle.Italic,
        _ => FontStyle.Normal
    };

    public Thickness ComputedPadding => Kind switch
    {
        BookBlockKind.Citation or BookBlockKind.Epigraph => new Thickness(24, 8, 12, 8),
        BookBlockKind.PoemLine => new Thickness(28, 6, 12, 6),
        BookBlockKind.Title or BookBlockKind.ChapterHeading or BookBlockKind.SectionHeading => new Thickness(12, 12, 12, 8),
        _ => new Thickness(12, 7, 12, 7)
    };

    public IBrush CardBackground
    {
        get
        {
            if (IsActive)
            {
                return _isDarkTheme
                    ? new SolidColorBrush(Color.Parse("#1F3A56"))
                    : new SolidColorBrush(Color.Parse("#DBEAFE"));
            }

            return Brushes.Transparent;
        }
    }

    public IBrush CardBorderBrush
    {
        get
        {
            if (IsActive)
            {
                return _isDarkTheme
                    ? new SolidColorBrush(Color.Parse("#60A5FA"))
                    : new SolidColorBrush(Color.Parse("#2563EB"));
            }

            return Brushes.Transparent;
        }
    }

    public IBrush TextForeground => _isDarkTheme
        ? new SolidColorBrush(Color.Parse("#E5E7EB"))
        : new SolidColorBrush(Color.Parse("#111827"));
}
