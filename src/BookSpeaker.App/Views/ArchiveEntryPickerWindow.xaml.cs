using System.Windows;
using System.Windows.Input;
using BookSpeaker.Core.Formats;

namespace BookSpeaker.App.Views;

public partial class ArchiveEntryPickerWindow : Window
{
    public ArchiveEntryPickerWindow(string archivePath, IReadOnlyList<ArchiveBookEntry> entries)
    {
        InitializeComponent();

        ArchiveDescriptionText.Text = $"Архив: {System.IO.Path.GetFileName(archivePath)}. Выберите книгу для открытия:";
        EntriesListBox.ItemsSource = entries;
        if (entries.Count > 0)
        {
            EntriesListBox.SelectedIndex = 0;
        }
    }

    public ArchiveBookEntry? SelectedEntry => EntriesListBox.SelectedItem as ArchiveBookEntry;

    private void OkButton_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedEntry is null)
        {
            return;
        }

        DialogResult = true;
    }

    private void EntriesListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (SelectedEntry is not null)
        {
            DialogResult = true;
        }
    }
}
