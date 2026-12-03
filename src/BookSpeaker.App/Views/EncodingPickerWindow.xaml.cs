using System.Windows;
using System.Windows.Input;
using BookSpeaker.Core.Formats;

namespace BookSpeaker.App.Views;

public partial class EncodingPickerWindow : Window
{
    public EncodingPickerWindow(string filePath, IReadOnlyList<EncodingOption> encodings)
    {
        InitializeComponent();

        FileDescriptionText.Text =
            $"Файл «{System.IO.Path.GetFileName(filePath)}» не содержит метку BOM и не прошёл строгую проверку UTF-8. " +
            "Для русских текстовых файлов чаще всего подходит Windows-1251.";

        EncodingsListBox.ItemsSource = encodings;
        if (encodings.Count > 0)
        {
            EncodingsListBox.SelectedIndex = 0;
        }
    }

    public EncodingOption? SelectedEncoding => EncodingsListBox.SelectedItem as EncodingOption;

    private void OkButton_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedEncoding is null)
        {
            return;
        }

        DialogResult = true;
    }

    private void EncodingsListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (SelectedEncoding is not null)
        {
            DialogResult = true;
        }
    }
}
