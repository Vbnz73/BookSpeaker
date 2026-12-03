using System.Globalization;
using System.Windows;
using System.Windows.Data;
using BookSpeaker.Core.Models;

namespace BookSpeaker.App.Converters;

public sealed class InverseBooleanToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var flag = value is bool b && b;
        return flag ? Visibility.Collapsed : Visibility.Visible;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public sealed class NonEmptyStringToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        return value is string s && !string.IsNullOrWhiteSpace(s)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public sealed class BlockKindToFontSizeConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not BookBlockKind kind)
        {
            return 16.0;
        }

        return kind switch
        {
            BookBlockKind.Title => 23.0,
            BookBlockKind.ChapterHeading => 20.0,
            BookBlockKind.SectionHeading => 18.0,
            BookBlockKind.Subtitle => 17.0,
            BookBlockKind.Epigraph => 15.0,
            BookBlockKind.PoemLine => 15.5,
            BookBlockKind.Citation => 15.5,
            BookBlockKind.Note => 14.5,
            _ => 16.0
        };
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public sealed class BlockKindAndBaseSizeToFontSizeConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        var baseSize = values.Length > 1 && values[1] is double d && d > 0 ? d : 16.0;
        var kind = values.Length > 0 && values[0] is BookBlockKind k ? k : BookBlockKind.Paragraph;

        return ComputeScaledFontSize(kind, baseSize);
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    internal static double ComputeScaledFontSize(BookBlockKind kind, double baseSize)
    {
        var factor = kind switch
        {
            BookBlockKind.Title => 1.44,
            BookBlockKind.ChapterHeading => 1.25,
            BookBlockKind.SectionHeading => 1.13,
            BookBlockKind.Subtitle => 1.06,
            BookBlockKind.Epigraph => 0.94,
            BookBlockKind.PoemLine => 0.97,
            BookBlockKind.Citation => 0.97,
            BookBlockKind.Note => 0.90,
            _ => 1.0
        };

        return Math.Round(baseSize * factor, 1);
    }
}

public sealed class BlockKindAndBaseSizeToLineHeightConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        var baseSize = values.Length > 1 && values[1] is double d && d > 0 ? d : 16.0;
        var kind = values.Length > 0 && values[0] is BookBlockKind k ? k : BookBlockKind.Paragraph;

        var fontSize = BlockKindAndBaseSizeToFontSizeConverter.ComputeScaledFontSize(kind, baseSize);
        return Math.Round(fontSize * 1.62, 1);
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class BlockKindToFontWeightConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not BookBlockKind kind)
        {
            return FontWeights.Normal;
        }

        return kind switch
        {
            BookBlockKind.Title => FontWeights.Bold,
            BookBlockKind.ChapterHeading => FontWeights.SemiBold,
            BookBlockKind.SectionHeading => FontWeights.SemiBold,
            BookBlockKind.Subtitle => FontWeights.Medium,
            _ => FontWeights.Normal
        };
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public sealed class BlockKindToFontStyleConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not BookBlockKind kind)
        {
            return FontStyles.Normal;
        }

        return kind switch
        {
            BookBlockKind.Epigraph or BookBlockKind.PoemLine or BookBlockKind.Citation => FontStyles.Italic,
            _ => FontStyles.Normal
        };
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public sealed class BlockKindToPaddingConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not BookBlockKind kind)
        {
            return new Thickness(12, 6, 12, 6);
        }

        return kind switch
        {
            BookBlockKind.Title => new Thickness(12, 16, 12, 10),
            BookBlockKind.ChapterHeading => new Thickness(12, 14, 12, 8),
            BookBlockKind.SectionHeading => new Thickness(12, 12, 12, 6),
            BookBlockKind.Epigraph => new Thickness(40, 5, 16, 5),
            BookBlockKind.PoemLine => new Thickness(32, 3, 12, 3),
            BookBlockKind.Citation => new Thickness(28, 5, 16, 5),
            _ => new Thickness(12, 6, 12, 6)
        };
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public sealed class PlaybackStateToRussianTextConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not PlaybackState state)
        {
            return "Готово";
        }

        return state switch
        {
            PlaybackState.Idle => "Ожидание",
            PlaybackState.Playing => "Чтение",
            PlaybackState.Paused => "Пауза",
            PlaybackState.Stopping => "Остановка...",
            PlaybackState.Error => "Ошибка речи",
            _ => state.ToString()
        };
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
