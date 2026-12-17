using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using BookSpeaker.App.ViewModels;

namespace BookSpeaker.App.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private bool _boundsRestored;
    private BookSpeaker.App.Controls.FormattedBookBlockText? _previousSearchHighlight;

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        DataContext = _viewModel;

        _viewModel.ScrollToBlockRequested += OnScrollToBlockRequested;
        _viewModel.SettingsLoaded += OnSettingsLoaded;
        _viewModel.SearchMatchSelected += OnSearchMatchSelected;
    }

    private void OnSettingsLoaded(object? sender, EventArgs e)
    {
        RestoreWindowBoundsOnce();
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        await _viewModel.InitializeAsync();

        if (!_viewModel.CurrentSettings.HasCompletedFirstRun)
        {
            var wizard = new FirstRunWizardWindow(_viewModel) { Owner = this };
            wizard.ShowDialog();
            // Закрытие крестиком и кнопка «Пропустить» тоже считаются завершением знакомства.
            _viewModel.MarkFirstRunCompleted();
        }
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        _viewModel.ScrollToBlockRequested -= OnScrollToBlockRequested;
        _viewModel.SettingsLoaded -= OnSettingsLoaded;
        _viewModel.SearchMatchSelected -= OnSearchMatchSelected;

        var isMaximized = WindowState == WindowState.Maximized;
        var bounds = isMaximized ? RestoreBounds : new Rect(Left, Top, Width, Height);

        _viewModel.SaveOnWindowClosing(
            width: bounds.Width,
            height: bounds.Height,
            left: bounds.Left,
            top: bounds.Top,
            isMaximized: isMaximized);
    }

    private void RestoreWindowBoundsOnce()
    {
        if (_boundsRestored)
        {
            return;
        }

        _boundsRestored = true;
        var settings = _viewModel.CurrentSettings;

        var virtualLeft = SystemParameters.VirtualScreenLeft;
        var virtualTop = SystemParameters.VirtualScreenTop;
        var virtualWidth = SystemParameters.VirtualScreenWidth;
        var virtualHeight = SystemParameters.VirtualScreenHeight;

        Width = Math.Clamp(settings.WindowWidth, MinWidth, Math.Max(MinWidth, virtualWidth));
        Height = Math.Clamp(settings.WindowHeight, MinHeight, Math.Max(MinHeight, virtualHeight));

        if (settings.WindowLeft.HasValue && settings.WindowTop.HasValue)
        {
            var maxLeft = virtualLeft + virtualWidth - 100;
            var maxTop = virtualTop + virtualHeight - 100;

            Left = Math.Clamp(settings.WindowLeft.Value, virtualLeft, Math.Max(virtualLeft, maxLeft));
            Top = Math.Clamp(settings.WindowTop.Value, virtualTop, Math.Max(virtualTop, maxTop));
        }

        if (settings.IsWindowMaximized)
        {
            WindowState = WindowState.Maximized;
        }
    }

    private void QuickReadButton_Click(object sender, RoutedEventArgs e)
    {
        var window = new QuickReadWindow(_viewModel.SpeakQuickText, _viewModel.ToggleQuickReadPause, _viewModel.StopQuickRead)
        {
            Owner = this
        };
        window.Show();
    }

    private void BookmarksButton_Click(object sender, RoutedEventArgs e)
    {
        var window = new BookmarkManagerWindow(_viewModel) { Owner = this };
        window.ShowDialog();
    }

    private void HelpButton_Click(object sender, RoutedEventArgs e)
    {
        var window = new HelpWindow { Owner = this };
        window.ShowDialog();
    }

    private void FirstRunHelp_Click(object sender, RoutedEventArgs e)
    {
        var wizard = new FirstRunWizardWindow(_viewModel) { Owner = this };
        wizard.ShowDialog();
        _viewModel.MarkFirstRunCompleted();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Навигация по книге не перехватывает клавиши в поиске и других полях ввода.
        var focused = Keyboard.FocusedElement as DependencyObject;
        var focusIsInReader = BookBlocksListBox.IsKeyboardFocusWithin
            || FindVisualAncestor<ListBoxItem>(focused) is not null;
        if (focusIsInReader && Keyboard.Modifiers == ModifierKeys.None && _viewModel.HasBook)
        {
            switch (e.Key)
            {
                case Key.PageUp:
                case Key.PageDown:
                    var scrollViewer = FindVisualChild<ScrollViewer>(BookBlocksListBox);
                    if (scrollViewer is not null)
                    {
                        if (e.Key == Key.PageUp) scrollViewer.PageUp();
                        else scrollViewer.PageDown();
                        e.Handled = true;
                    }
                    return;

                case Key.Up:
                case Key.Down:
                    var currentIndex = _viewModel.SelectedBlock?.Index ?? _viewModel.ActiveBlockIndex;
                    var targetIndex = Math.Clamp(currentIndex + (e.Key == Key.Up ? -1 : 1), 0, _viewModel.Blocks.Count - 1);
                    BookBlocksListBox.SelectedItem = _viewModel.Blocks[targetIndex];
                    BookBlocksListBox.ScrollIntoView(_viewModel.Blocks[targetIndex]);
                    e.Handled = true;
                    return;

                case Key.Left:
                    if (_viewModel.PreviousBlockCommand.CanExecute(null))
                        _viewModel.PreviousBlockCommand.Execute(null);
                    e.Handled = true;
                    return;

                case Key.Right:
                    if (_viewModel.NextBlockCommand.CanExecute(null))
                        _viewModel.NextBlockCommand.Execute(null);
                    e.Handled = true;
                    return;

                case Key.Home:
                    BookBlocksListBox.SelectedItem = _viewModel.Blocks[0];
                    BookBlocksListBox.ScrollIntoView(_viewModel.Blocks[0]);
                    e.Handled = true;
                    return;

                case Key.End:
                    var last = _viewModel.Blocks.Count - 1;
                    BookBlocksListBox.SelectedItem = _viewModel.Blocks[last];
                    BookBlocksListBox.ScrollIntoView(_viewModel.Blocks[last]);
                    e.Handled = true;
                    return;
            }
        }

        if (e.Key == Key.F1 && Keyboard.Modifiers == ModifierKeys.None)
        {
            HelpButton_Click(this, new RoutedEventArgs());
            e.Handled = true;
            return;
        }

        if (e.Key == Key.F && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
        }
    }

    private void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            var command = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift
                ? _viewModel.FindPreviousCommand
                : _viewModel.FindNextCommand;
            if (command.CanExecute(null))
                command.Execute(null);
            e.Handled = true;
        }
    }

    private void OnSearchMatchSelected(object? sender, BookSpeaker.Core.Text.BookTextSearchMatch match)
    {
        if (match.BlockIndex < 0 || match.BlockIndex >= _viewModel.Blocks.Count)
            return;

        var item = _viewModel.Blocks[match.BlockIndex];
        BookBlocksListBox.ScrollIntoView(item);

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            // После ScrollIntoView принудительно завершаем layout, чтобы виртуализированный
            // ListBox успел создать контейнер нужного абзаца до поиска TextBox внутри него.
            BookBlocksListBox.UpdateLayout();
            if (BookBlocksListBox.ItemContainerGenerator.ContainerFromItem(item) is not ListBoxItem container)
                return;

            container.ApplyTemplate();
            var formattedText = FindVisualChild<BookSpeaker.App.Controls.FormattedBookBlockText>(container);
            if (formattedText is null)
                return;

            if (_previousSearchHighlight is not null && !ReferenceEquals(_previousSearchHighlight, formattedText))
            {
                _previousSearchHighlight.SearchStart = -1;
                _previousSearchHighlight.SearchLength = 0;
            }

            // Подсветка совпадения сохраняется и при Markdown-разметке, без возврата к plain TextBox.
            formattedText.SearchStart = match.CharacterIndex;
            formattedText.SearchLength = match.Length;
            _previousSearchHighlight = formattedText;
            formattedText.Focus();
        }));
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T typed)
                return typed;

            var nested = FindVisualChild<T>(child);
            if (nested is not null)
                return nested;
        }
        return null;
    }

    private void OnScrollToBlockRequested(object? sender, int blockIndex)
    {
        if (blockIndex < 0 || blockIndex >= _viewModel.Blocks.Count)
        {
            return;
        }

        var item = _viewModel.Blocks[blockIndex];
        BookBlocksListBox.ScrollIntoView(item);
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        if (TryGetSupportedDroppedFile(e, out _))
        {
            e.Effects = DragDropEffects.Copy;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }

        e.Handled = true;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (TryGetSupportedDroppedFile(e, out var filePath) && !string.IsNullOrWhiteSpace(filePath))
        {
            await _viewModel.OpenDroppedFileAsync(filePath);
        }
    }

    private bool TryGetSupportedDroppedFile(DragEventArgs e, out string? supportedFilePath)
    {
        supportedFilePath = null;
        if (!e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            return false;
        }

        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0)
        {
            return false;
        }

        var firstSupported = files.FirstOrDefault(f => _viewModel.CanAcceptDroppedFile(f));
        if (string.IsNullOrWhiteSpace(firstSupported))
        {
            return false;
        }

        supportedFilePath = firstSupported;
        return true;
    }

    private void BookBlocksListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // Берём именно тот элемент, по которому пришёл двойной щелчок:
        // событие может прийти от вложенного TextBox раньше, чем обновится SelectedItem.
        var container = FindVisualAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        if (container?.DataContext is BookBlockViewModel clickedBlock)
            BookBlocksListBox.SelectedItem = clickedBlock;

        if (_viewModel.PlayFromSelectedCommand.CanExecute(null))
        {
            _viewModel.PlayFromSelectedCommand.Execute(null);
            e.Handled = true;
        }
    }

    private static T? FindVisualAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T match)
                return match;
            current = current switch
            {
                ContentElement contentElement => ContentOperations.GetParent(contentElement)
                    ?? (contentElement as FrameworkContentElement)?.Parent,
                _ => VisualTreeHelper.GetParent(current)
            };
        }
        return null;
    }

    private void Window_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            _viewModel.AdjustFontSize(e.Delta > 0 ? 1 : -1);
            e.Handled = true;
        }
    }

    private void BookBlocksListBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.None)
        {
            if (_viewModel.TogglePlayPauseShortcutCommand.CanExecute(null))
            {
                _viewModel.TogglePlayPauseShortcutCommand.Execute(null);
                e.Handled = true;
            }
        }
        else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None)
        {
            if (_viewModel.PlayFromSelectedCommand.CanExecute(null))
            {
                _viewModel.PlayFromSelectedCommand.Execute(null);
                e.Handled = true;
            }
        }
    }
}
