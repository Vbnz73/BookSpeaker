using System.Windows;
using System.Windows.Controls;
using BookSpeaker.App.ViewModels;

namespace BookSpeaker.App.Views;

/// <summary>
/// Простое окно управления закладками: список, название, примечание и переход к месту.
/// </summary>
public partial class BookmarkManagerWindow : Window
{
    private readonly MainViewModel _viewModel;

    public BookmarkManagerWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        DataContext = _viewModel;

        if (_viewModel.SelectedBookmark is not null)
        {
            BookmarksListBox.SelectedItem = _viewModel.SelectedBookmark;
            LoadSelectedBookmark();
        }
        UpdateButtons();
    }

    private void BookmarksListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        LoadSelectedBookmark();
        UpdateButtons();
    }

    private void LoadSelectedBookmark()
    {
        if (BookmarksListBox.SelectedItem is BookmarkViewModel item)
        {
            BookmarkTitleBox.Text = item.Title;
            BookmarkNoteBox.Text = item.Note;
        }
        else
        {
            BookmarkTitleBox.Clear();
            BookmarkNoteBox.Clear();
        }
    }

    private void Editor_LostFocus(object sender, RoutedEventArgs e)
    {
        SaveCurrentEdits();
    }

    private void SaveCurrentEdits()
    {
        if (BookmarksListBox.SelectedItem is BookmarkViewModel item)
        {
            _viewModel.UpdateBookmark(item, BookmarkTitleBox.Text, BookmarkNoteBox.Text);
        }
    }

    private void UpdateButtons()
    {
        var hasSelection = BookmarksListBox.SelectedItem is BookmarkViewModel;
        var canNavigate = BookmarksListBox.SelectedItem is BookmarkViewModel item && item.IsResolved;
        BookmarkTitleBox.IsEnabled = hasSelection;
        BookmarkNoteBox.IsEnabled = hasSelection;
        foreach (var button in FindButtons())
        {
            button.IsEnabled = button.Name switch
            {
                "SaveBookmarkButton" => hasSelection,
                "GoBookmarkButton" => canNavigate,
                "DeleteBookmarkButton" => hasSelection,
                _ => true
            };
        }
    }

    private IEnumerable<Button> FindButtons()
    {
        return new[]
        {
            SaveBookmarkButton,
            GoBookmarkButton,
            DeleteBookmarkButton
        };
    }

    private void AddButton_Click(object sender, RoutedEventArgs e)
    {
        SaveCurrentEdits();
        var item = _viewModel.CreateBookmark($"Закладка {_viewModel.Bookmarks.Count + 1}", null);
        if (item is not null)
        {
            BookmarksListBox.SelectedItem = item;
            BookmarkTitleBox.Focus();
            BookmarkTitleBox.SelectAll();
        }
        else
        {
            MessageBox.Show(
                this,
                "Сначала выберите абзац книги, к которому нужно привязать закладку.",
                "Добавление закладки",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        UpdateButtons();
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        SaveCurrentEdits();
        UpdateButtons();
    }

    private void GoButton_Click(object sender, RoutedEventArgs e)
    {
        SaveCurrentEdits();
        if (BookmarksListBox.SelectedItem is BookmarkViewModel item)
            _viewModel.NavigateToBookmark(item);
    }

    private void DeleteButton_Click(object sender, RoutedEventArgs e)
    {
        if (BookmarksListBox.SelectedItem is not BookmarkViewModel item)
            return;

        var result = MessageBox.Show(
            this,
            $"Удалить закладку «{item.Title}»?",
            "Удаление закладки",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (result != MessageBoxResult.Yes)
            return;

        _viewModel.DeleteBookmark(item);
        LoadSelectedBookmark();
        UpdateButtons();
    }

    private void BookmarksListBox_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        GoButton_Click(sender, e);
    }
}
