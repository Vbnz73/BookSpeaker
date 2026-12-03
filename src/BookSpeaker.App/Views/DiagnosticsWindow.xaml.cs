using System.Windows;
using BookSpeaker.Speech;

namespace BookSpeaker.App.Views;

public partial class DiagnosticsWindow : Window
{
    private readonly string _reportText;

    public DiagnosticsWindow(DiagnosticsSnapshot snapshot)
    {
        InitializeComponent();
        _reportText = snapshot.ToFormattedReport();
        ReportTextBox.Text = _reportText;
    }

    private void CopyButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(_reportText);
            MessageBox.Show(this, "Диагностический отчёт скопирован в буфер обмена.", "Диагностика", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Не удалось скопировать отчёт: {ex.Message}", "Диагностика", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
