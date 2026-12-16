using System.Windows;
using BookSpeaker.App.Views;
using BookSpeaker.Core.Formats;
using BookSpeaker.Speech;
using Microsoft.Win32;

namespace BookSpeaker.App.Services;

public sealed class WpfDialogService : IDialogService
{
    private static Window? GetOwnerWindow()
    {
        if (Application.Current is null)
        {
            return null;
        }

        foreach (Window window in Application.Current.Windows)
        {
            if (window.IsActive)
            {
                return window;
            }
        }

        return Application.Current.MainWindow;
    }

    public string? PickBookFile()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Открыть электронную книгу",
            Filter = "Поддерживаемые книги (*.fb2;*.fb2.zip;*.txt;*.md)|*.fb2;*.fb2.zip;*.txt;*.md|FictionBook (*.fb2;*.fb2.zip)|*.fb2;*.fb2.zip|Markdown (*.md)|*.md|Текстовые файлы (*.txt)|*.txt|Все файлы (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };

        var owner = GetOwnerWindow();
        var result = owner is not null ? dialog.ShowDialog(owner) : dialog.ShowDialog();
        return result == true ? dialog.FileName : null;
    }

    public ArchiveBookEntry? PickArchiveEntry(string archivePath, IReadOnlyList<ArchiveBookEntry> entries)
    {
        var dialog = new ArchiveEntryPickerWindow(archivePath, entries)
        {
            Owner = GetOwnerWindow()
        };

        return dialog.ShowDialog() == true ? dialog.SelectedEntry : null;
    }

    public EncodingOption? PickEncoding(string filePath, IReadOnlyList<EncodingOption> encodings)
    {
        var dialog = new EncodingPickerWindow(filePath, encodings)
        {
            Owner = GetOwnerWindow()
        };

        return dialog.ShowDialog() == true ? dialog.SelectedEncoding : null;
    }

    public void ShowDiagnostics(DiagnosticsSnapshot snapshot)
    {
        var dialog = new DiagnosticsWindow(snapshot)
        {
            Owner = GetOwnerWindow()
        };

        dialog.ShowDialog();
    }

    public void ShowError(string title, string message)
    {
        var owner = GetOwnerWindow();
        if (owner is not null)
        {
            MessageBox.Show(owner, message, title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
        else
        {
            MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    public void ShowWarning(string title, string message)
    {
        var owner = GetOwnerWindow();
        if (owner is not null)
        {
            MessageBox.Show(owner, message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        else
        {
            MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
