using System.Windows;
using Microsoft.Win32;
using BookSpeaker.App.ViewModels;

namespace BookSpeaker.App.Views;

public partial class FirstRunWizardWindow : Window
{
    private readonly MainViewModel _viewModel;

    public FirstRunWizardWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        DataContext = _viewModel;
    }

    private async void OpenBook_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Открыть электронную книгу",
            Filter = "Книги FB2, TXT и Markdown|*.fb2;*.fb2.zip;*.txt;*.md|Все файлы|*.*",
            CheckFileExists = true
        };

        if (dialog.ShowDialog(this) == true)
            await _viewModel.OpenDroppedFileAsync(dialog.FileName);
    }

    private void WizardTabs_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, WizardTabs))
            return;

        if (!IsInitialized || WizardTabs is null)
            return;

        var step = WizardTabs.SelectedIndex;
        var lastStep = WizardTabs.Items.Count - 1;
        StepProgressText.Text = $"Шаг {step + 1} из {WizardTabs.Items.Count}";
        BackButton.IsEnabled = step > 0;
        NextButton.Visibility = step < lastStep ? Visibility.Visible : Visibility.Collapsed;
        FinishButton.Visibility = step == lastStep ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (WizardTabs.SelectedIndex > 0)
            WizardTabs.SelectedIndex--;
    }

    private void Next_Click(object sender, RoutedEventArgs e)
    {
        if (WizardTabs.SelectedIndex < WizardTabs.Items.Count - 1)
            WizardTabs.SelectedIndex++;
        else
            DialogResult = true;
    }

    private void Finish_Click(object sender, RoutedEventArgs e) => DialogResult = true;
    private void Skip_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}