using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using BookSpeaker.Core.Formats;

namespace BookSpeaker.App.Linux.Views;

internal static class SimpleDialogs
{
    public static async Task ShowMessageAsync(Window owner, string title, string message)
    {
        var dialog = new Window
        {
            Title = title,
            Width = 480,
            MinWidth = 360,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            Icon = owner.Icon
        };

        var okButton = new Button
        {
            Content = "Понятно",
            HorizontalAlignment = HorizontalAlignment.Right,
            Padding = new Thickness(18, 6)
        };
        okButton.Click += (_, _) => dialog.Close();

        dialog.Content = new StackPanel
        {
            Margin = new Thickness(18),
            Spacing = 14,
            Children =
            {
                new TextBlock
                {
                    Text = message,
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 14
                },
                okButton
            }
        };

        await dialog.ShowDialog(owner);
    }

    public static async Task ShowDiagnosticsAsync(Window owner, string reportText)
    {
        var dialog = new Window
        {
            Title = "Диагностика BookSpeaker (Linux)",
            Width = 720,
            Height = 520,
            MinWidth = 520,
            MinHeight = 360,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Icon = owner.Icon
        };

        var textBox = new TextBox
        {
            Text = reportText,
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("DejaVu Sans Mono, monospace"),
            FontSize = 12.5
        };

        var copyButton = new Button { Content = "Копировать отчёт", Padding = new Thickness(14, 6) };
        copyButton.Click += async (_, _) =>
        {
            if (dialog.Clipboard is not null)
            {
                await dialog.Clipboard.SetTextAsync(reportText);
                copyButton.Content = "Скопировано ✓";
            }
        };

        var closeButton = new Button { Content = "Закрыть", Padding = new Thickness(14, 6) };
        closeButton.Click += (_, _) => dialog.Close();

        var grid = new Grid
        {
            Margin = new Thickness(16),
            RowDefinitions = new RowDefinitions("Auto,*,Auto")
        };

        var header = new TextBlock
        {
            Text = "Сведения о среде выполнения Linux и локальных голосах TTS:",
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(0, 0, 0, 10)
        };
        Grid.SetRow(header, 0);
        grid.Children.Add(header);

        Grid.SetRow(textBox, 1);
        grid.Children.Add(textBox);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 10,
            Margin = new Thickness(0, 12, 0, 0),
            Children = { copyButton, closeButton }
        };
        Grid.SetRow(buttons, 2);
        grid.Children.Add(buttons);

        dialog.Content = grid;
        await dialog.ShowDialog(owner);
    }

    public static async Task<ArchiveBookEntry?> ShowArchiveEntryPickerAsync(
        Window owner,
        string archivePath,
        IReadOnlyList<ArchiveBookEntry> entries)
    {
        ArchiveBookEntry? selected = null;

        var dialog = new Window
        {
            Title = "Выбор книги в архиве",
            Width = 520,
            Height = 380,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Icon = owner.Icon
        };

        var listBox = new ListBox
        {
            ItemsSource = entries,
            SelectedIndex = entries.Count > 0 ? 0 : -1
        };

        var openButton = new Button { Content = "Открыть", Padding = new Thickness(14, 6) };
        openButton.Click += (_, _) =>
        {
            selected = listBox.SelectedItem as ArchiveBookEntry;
            dialog.Close();
        };

        var cancelButton = new Button { Content = "Отмена", Padding = new Thickness(14, 6) };
        cancelButton.Click += (_, _) => dialog.Close();

        listBox.DoubleTapped += (_, _) =>
        {
            selected = listBox.SelectedItem as ArchiveBookEntry;
            if (selected is not null)
            {
                dialog.Close();
            }
        };

        var grid = new Grid
        {
            Margin = new Thickness(16),
            RowDefinitions = new RowDefinitions("Auto,*,Auto")
        };

        var desc = new TextBlock
        {
            Text = $"Архив: {Path.GetFileName(archivePath)}. Выберите книгу для открытия:",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10)
        };
        Grid.SetRow(desc, 0);
        grid.Children.Add(desc);

        Grid.SetRow(listBox, 1);
        grid.Children.Add(listBox);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 10,
            Margin = new Thickness(0, 12, 0, 0),
            Children = { cancelButton, openButton }
        };
        Grid.SetRow(buttons, 2);
        grid.Children.Add(buttons);

        dialog.Content = grid;
        await dialog.ShowDialog(owner);
        return selected;
    }

    public static async Task<EncodingOption?> ShowEncodingPickerAsync(
        Window owner,
        string filePath,
        IReadOnlyList<EncodingOption> encodings)
    {
        EncodingOption? selected = null;

        var dialog = new Window
        {
            Title = "Выбор кодировки текстового файла",
            Width = 500,
            Height = 360,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Icon = owner.Icon
        };

        var listBox = new ListBox
        {
            ItemsSource = encodings,
            SelectedIndex = encodings.Count > 0 ? 0 : -1
        };

        var openButton = new Button { Content = "Открыть", Padding = new Thickness(14, 6) };
        openButton.Click += (_, _) =>
        {
            selected = listBox.SelectedItem as EncodingOption;
            dialog.Close();
        };

        var cancelButton = new Button { Content = "Отмена", Padding = new Thickness(14, 6) };
        cancelButton.Click += (_, _) => dialog.Close();

        listBox.DoubleTapped += (_, _) =>
        {
            selected = listBox.SelectedItem as EncodingOption;
            if (selected is not null)
            {
                dialog.Close();
            }
        };

        var grid = new Grid
        {
            Margin = new Thickness(16),
            RowDefinitions = new RowDefinitions("Auto,*,Auto")
        };

        var desc = new TextBlock
        {
            Text = $"Файл «{Path.GetFileName(filePath)}» не прошёл строгую проверку UTF-8. Выберите кодировку (для русских текстов обычно Windows-1251):",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10)
        };
        Grid.SetRow(desc, 0);
        grid.Children.Add(desc);

        Grid.SetRow(listBox, 1);
        grid.Children.Add(listBox);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 10,
            Margin = new Thickness(0, 12, 0, 0),
            Children = { cancelButton, openButton }
        };
        Grid.SetRow(buttons, 2);
        grid.Children.Add(buttons);

        dialog.Content = grid;
        await dialog.ShowDialog(owner);
        return selected;
    }
}
