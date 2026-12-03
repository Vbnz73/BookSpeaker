using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using BookSpeaker.App.Linux.ViewModels;
using BookSpeaker.Core.Formats;

namespace BookSpeaker.App.Linux.Views;

public partial class MainWindow : Window, ILinuxDialogHost
{
    private readonly LinuxMainViewModel _viewModel;
    private bool _initialized;

    public MainWindow()
    {
        InitializeComponent();
        _viewModel = null!;
    }

    public MainWindow(LinuxMainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;

        _viewModel.AttachDialogHost(this);
        _viewModel.ScrollToBlockRequested += OnScrollToBlockRequested;

        Opened += OnWindowOpened;
        Closing += OnWindowClosing;

        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
        AddHandler(PointerWheelChangedEvent, OnWindowPointerWheelChanged, RoutingStrategies.Tunnel);
    }

    private async void OnWindowOpened(object? sender, EventArgs e)
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        await _viewModel.InitializeAsync();
        RestoreWindowBounds();
    }

    private void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        var isMax = WindowState == WindowState.Maximized;
        _viewModel.SaveOnWindowClosing(Width, Height, isMax);
        _viewModel.ScrollToBlockRequested -= OnScrollToBlockRequested;
    }

    private void RestoreWindowBounds()
    {
        var s = _viewModel.CurrentSettings;
        if (s.WindowWidth >= MinWidth && s.WindowHeight >= MinHeight)
        {
            Width = s.WindowWidth;
            Height = s.WindowHeight;
        }

        if (s.IsWindowMaximized)
        {
            WindowState = WindowState.Maximized;
        }
    }

    private void OnScrollToBlockRequested(object? sender, int blockIndex)
    {
        if (blockIndex >= 0 && blockIndex < _viewModel.Blocks.Count)
        {
            BookBlocksListBox.ScrollIntoView(_viewModel.Blocks[blockIndex]);
        }
    }

    private void BookBlocksListBox_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (BookBlocksListBox.SelectedItem is BookBlockItemViewModel block)
        {
            _viewModel.PlayFromBlock(block);
        }
    }

    private void OnWindowPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            var delta = e.Delta.Y > 0 ? 1.0 : -1.0;
            _viewModel.AdjustFontSize(delta);
            e.Handled = true;
        }
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.Data.Contains(DataFormats.Files)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        var files = e.Data.GetFiles();
        var first = files?.FirstOrDefault();
        var localPath = first?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(localPath))
        {
            await _viewModel.OpenFilePathAsync(localPath);
        }
    }

    public async Task<string?> ShowOpenBookDialogAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Открыть электронную книгу",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Электронные книги (*.fb2, *.fb2.zip, *.txt)")
                {
                    Patterns = ["*.fb2", "*.zip", "*.txt"]
                },
                new FilePickerFileType("Все файлы")
                {
                    Patterns = ["*"]
                }
            ]
        });

        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    public Task<ArchiveBookEntry?> ShowArchiveEntryPickerAsync(string archivePath, IReadOnlyList<ArchiveBookEntry> entries) =>
        SimpleDialogs.ShowArchiveEntryPickerAsync(this, archivePath, entries);

    public Task<EncodingOption?> ShowEncodingPickerAsync(string filePath, IReadOnlyList<EncodingOption> encodings) =>
        SimpleDialogs.ShowEncodingPickerAsync(this, filePath, encodings);

    public Task ShowDiagnosticsAsync(string reportText) =>
        SimpleDialogs.ShowDiagnosticsAsync(this, reportText);

    public Task ShowMessageAsync(string title, string message) =>
        SimpleDialogs.ShowMessageAsync(this, title, message);
}
