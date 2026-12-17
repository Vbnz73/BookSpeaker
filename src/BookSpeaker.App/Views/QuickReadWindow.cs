using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace BookSpeaker.App.Views;

/// <summary>
/// Небольшое окно для вставки произвольного текста и его немедленного озвучивания.
/// Ctrl+V работает штатно благодаря обычному многострочному TextBox.
/// </summary>
public sealed class QuickReadWindow : Window
{
    private readonly TextBox _textBox;
    private readonly Action<string> _speak;
    private readonly Action _togglePause;
    private readonly Action _stop;

    public QuickReadWindow(Action<string> speak, Action togglePause, Action stop)
    {
        _speak = speak ?? throw new ArgumentNullException(nameof(speak));
        _togglePause = togglePause ?? throw new ArgumentNullException(nameof(togglePause));
        _stop = stop ?? throw new ArgumentNullException(nameof(stop));

        Title = "Быстрое чтение";
        Width = 760;
        Height = 540;
        MinWidth = 480;
        MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        // Окно и все его элементы следуют активной теме приложения.
        SetResourceReference(Window.BackgroundProperty, "WindowBackgroundBrush");
        SetResourceReference(Window.ForegroundProperty, "TextPrimaryBrush");

        var root = new DockPanel { Margin = new Thickness(14) };
        var hint = new TextBlock
        {
            Text = "Вставьте текст сочетанием Ctrl+V, затем нажмите «Озвучить». Текущая книга и её позиция не заменяются.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10),
            Foreground = (Brush)(Application.Current.TryFindResource("TextSecondaryBrush") ?? SystemColors.ControlTextBrush)
        };
        DockPanel.SetDock(hint, Dock.Top);
        root.Children.Add(hint);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0)
        };
        DockPanel.SetDock(buttons, Dock.Bottom);

        var speakButton = new Button { Content = "Озвучить", MinWidth = 110, Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(5, 0, 0, 0) };
        speakButton.SetResourceReference(FrameworkElement.StyleProperty, "PrimaryButtonStyle");
        speakButton.Click += (_, _) => _speak(_textBox.Text);
        buttons.Children.Add(speakButton);

        var pauseButton = new Button { Content = "Пауза / продолжить", MinWidth = 145, Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(5, 0, 0, 0) };
        pauseButton.SetResourceReference(FrameworkElement.StyleProperty, "ToolbarButtonStyle");
        pauseButton.Click += (_, _) => _togglePause();
        buttons.Children.Add(pauseButton);

        var stopButton = new Button { Content = "Стоп", MinWidth = 70, Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(5, 0, 0, 0) };
        stopButton.SetResourceReference(FrameworkElement.StyleProperty, "ToolbarButtonStyle");
        stopButton.Click += (_, _) => _stop();
        buttons.Children.Add(stopButton);

        var clearButton = new Button { Content = "Очистить", MinWidth = 90, Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(5, 0, 0, 0) };
        clearButton.SetResourceReference(FrameworkElement.StyleProperty, "ToolbarButtonStyle");
        clearButton.Click += (_, _) => { _textBox.Clear(); _textBox.Focus(); };
        buttons.Children.Add(clearButton);

        root.Children.Add(buttons);

        _textBox = new TextBox
        {
            AcceptsReturn = true,
            AcceptsTab = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontFamily = new FontFamily("Georgia"),
            FontSize = 17,
            Padding = new Thickness(10),
            BorderThickness = new Thickness(1)
        };
        _textBox.SetResourceReference(Control.BackgroundProperty, "InputBackgroundBrush");
        _textBox.SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
        _textBox.SetResourceReference(Control.BorderBrushProperty, "BorderBrushLight");
        root.Children.Add(_textBox);

        Content = root;
        Loaded += (_, _) => _textBox.Focus();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
                Close();
        };
    }
}
