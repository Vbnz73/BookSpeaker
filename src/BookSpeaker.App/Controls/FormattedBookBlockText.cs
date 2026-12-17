using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using BookSpeaker.Core.Models;
using BookSpeaker.App.ViewModels;

namespace BookSpeaker.App.Controls;

/// <summary>Нативное WPF-отображение Markdown-блока с сохранением чистого текста для поиска и TTS.</summary>
public sealed class FormattedBookBlockText : TextBlock
{
    public static readonly DependencyProperty BlockProperty = DependencyProperty.Register(
        nameof(Block), typeof(BookBlockViewModel), typeof(FormattedBookBlockText),
        new FrameworkPropertyMetadata(null, OnPresentationChanged));

    public static readonly DependencyProperty BaseFontSizeProperty = DependencyProperty.Register(
        nameof(BaseFontSize), typeof(double), typeof(FormattedBookBlockText),
        new FrameworkPropertyMetadata(16d, OnPresentationChanged));

    public static readonly DependencyProperty SearchStartProperty = DependencyProperty.Register(
        nameof(SearchStart), typeof(int), typeof(FormattedBookBlockText),
        new FrameworkPropertyMetadata(-1, OnPresentationChanged));

    public static readonly DependencyProperty SearchLengthProperty = DependencyProperty.Register(
        nameof(SearchLength), typeof(int), typeof(FormattedBookBlockText),
        new FrameworkPropertyMetadata(0, OnPresentationChanged));

    public BookBlockViewModel? Block
    {
        get => (BookBlockViewModel?)GetValue(BlockProperty);
        set => SetValue(BlockProperty, value);
    }

    public double BaseFontSize
    {
        get => (double)GetValue(BaseFontSizeProperty);
        set => SetValue(BaseFontSizeProperty, value);
    }

    public int SearchStart
    {
        get => (int)GetValue(SearchStartProperty);
        set => SetValue(SearchStartProperty, value);
    }

    public int SearchLength
    {
        get => (int)GetValue(SearchLengthProperty);
        set => SetValue(SearchLengthProperty, value);
    }

    public FormattedBookBlockText()
    {
        TextWrapping = TextWrapping.Wrap;
        Focusable = true;
        FontFamily = new FontFamily("Georgia, Cambria, Segoe UI");
        Cursor = Cursors.IBeam;
        Loaded += (_, _) => Rebuild();
    }

    private static void OnPresentationChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((FormattedBookBlockText)d).Rebuild();

    private void Rebuild()
    {
        Inlines.Clear();
        var item = Block;
        if (item is null)
            return;

        var presentation = item.Block.Presentation;
        var style = presentation?.Style ?? MarkdownBlockStyle.Paragraph;
        FontSize = style == MarkdownBlockStyle.Heading
            ? BaseFontSize * (presentation?.HeadingLevel switch { 1 => 1.65, 2 => 1.45, 3 => 1.28, 4 => 1.16, _ => 1.08 })
            : item.Kind switch
            {
                BookBlockKind.Title => BaseFontSize * 1.7,
                BookBlockKind.ChapterHeading => BaseFontSize * 1.45,
                BookBlockKind.SectionHeading => BaseFontSize * 1.2,
                _ => BaseFontSize
            };
        FontWeight = style == MarkdownBlockStyle.Heading || item.Kind is BookBlockKind.Title or BookBlockKind.ChapterHeading or BookBlockKind.SectionHeading
            ? FontWeights.Bold : FontWeights.Normal;
        FontStyle = style == MarkdownBlockStyle.Quote || item.Kind == BookBlockKind.Epigraph
            ? FontStyles.Italic : FontStyles.Normal;
        // Кодовый блок использует поверхность текущей темы, а не постоянный светлый цвет.
        Background = style == MarkdownBlockStyle.Code
            ? (TryFindResource("SurfaceBrush") as Brush ?? Brushes.Transparent)
            : Brushes.Transparent;
        Margin = style switch
        {
            MarkdownBlockStyle.Heading => new Thickness(0, 14, 0, 7),
            MarkdownBlockStyle.Quote => new Thickness(18, 5, 8, 8),
            MarkdownBlockStyle.Code => new Thickness(8, 6, 8, 8),
            MarkdownBlockStyle.UnorderedListItem or MarkdownBlockStyle.OrderedListItem => new Thickness(18, 2, 0, 4),
            _ => new Thickness(0, 2, 0, 8)
        };

        if (style == MarkdownBlockStyle.UnorderedListItem)
            Inlines.Add(new Run("•  ") { FontWeight = FontWeights.Bold });
        else if (style == MarkdownBlockStyle.OrderedListItem)
            Inlines.Add(new Run($"{(presentation is { ListNumber: > 0 } ? presentation.ListNumber : 1)}.  ") { FontWeight = FontWeights.Bold });
        else if (style == MarkdownBlockStyle.Quote)
            Inlines.Add(new Run("❝ ") { Foreground = Brushes.Gray });

        var spans = presentation?.Spans ?? new[] { new MarkdownInlineSpan(item.Text) };
        var offset = 0;
        foreach (var span in spans)
        {
            AddHighlightedSpan(span, offset);
            offset += span.Text.Length;
        }
    }

    private void AddHighlightedSpan(MarkdownInlineSpan span, int absoluteStart)
    {
        var start = Math.Max(SearchStart, absoluteStart);
        var end = Math.Min(SearchStart + SearchLength, absoluteStart + span.Text.Length);
        if (SearchStart < 0 || SearchLength <= 0 || start >= end)
        {
            AddRun(span, span.Text, false);
            return;
        }

        var localStart = start - absoluteStart;
        var localEnd = end - absoluteStart;
        if (localStart > 0)
            AddRun(span, span.Text[..localStart], false);
        AddRun(span, span.Text[localStart..localEnd], true);
        if (localEnd < span.Text.Length)
            AddRun(span, span.Text[localEnd..], false);
    }

    private void AddRun(MarkdownInlineSpan span, string text, bool highlighted)
    {
        if (text.Length == 0)
            return;

        Run run = new(text)
        {
            FontWeight = span.IsBold ? FontWeights.Bold : FontWeights.Normal,
            FontStyle = span.IsItalic ? FontStyles.Italic : FontStyles.Normal,
            FontFamily = span.IsCode ? new FontFamily("Consolas") : FontFamily,
            Background = highlighted ? new SolidColorBrush(Color.FromRgb(255, 224, 128)) : null,
            Background = highlighted ? new SolidColorBrush(Color.FromRgb(255, 224, 128)) : null
        };

        // Для обычного текста используем динамический ресурс напрямую на Run.
        // Так цвет не зависит от наследования Foreground через виртуализированный ListBoxItem
        // и автоматически меняется вместе с темой. Подсветка поиска остаётся чёрной.
        if (highlighted)
            run.Foreground = Brushes.Black;
        else
            run.SetResourceReference(TextElement.ForegroundProperty, "TextPrimaryBrush");

        if (!string.IsNullOrWhiteSpace(span.LinkUrl)
            && Uri.TryCreate(span.LinkUrl, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            var link = new Hyperlink(run) { NavigateUri = uri, ToolTip = uri.ToString() };
            link.RequestNavigate += (_, e) =>
            {
                try { Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); }
                catch { /* Не прерываем чтение из-за ошибки открытия внешней ссылки. */ }
                e.Handled = true;
            };
            Inlines.Add(link);
        }
        else
        {
            Inlines.Add(run);
        }
    }
}
