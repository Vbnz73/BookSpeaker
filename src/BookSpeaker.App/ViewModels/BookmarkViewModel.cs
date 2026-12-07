using BookSpeaker.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BookSpeaker.App.ViewModels;

/// <summary>
/// Представление закладки в окне управления. Разрешённая позиция вычисляется при открытии книги.
/// </summary>
public sealed class BookmarkViewModel : ObservableObject
{
    private BookBookmark _bookmark;
    private int? _resolvedBlockIndex;
    private string? _resolutionMessage;
    private string _title;
    private string _note;

    public BookmarkViewModel(BookBookmark bookmark, int? resolvedBlockIndex, string? resolutionMessage)
    {
        _bookmark = bookmark;
        _resolvedBlockIndex = resolvedBlockIndex;
        _resolutionMessage = resolutionMessage;
        _title = bookmark.Title;
        _note = bookmark.Note ?? string.Empty;
    }

    public BookBookmark Bookmark => _bookmark;
    public Guid Id => _bookmark.Id;

    public string Title
    {
        get => _title;
        set
        {
            if (SetProperty(ref _title, value))
                OnPropertyChanged(nameof(DisplayText));
        }
    }

    public string Note
    {
        get => _note;
        set => SetProperty(ref _note, value);
    }

    public int? ResolvedBlockIndex
    {
        get => _resolvedBlockIndex;
        private set
        {
            if (SetProperty(ref _resolvedBlockIndex, value))
                OnPropertyChanged(nameof(DisplayText));
        }
    }

    public string? ResolutionMessage
    {
        get => _resolutionMessage;
        private set => SetProperty(ref _resolutionMessage, value);
    }

    public bool IsResolved => ResolvedBlockIndex.HasValue;

    public string DisplayText
    {
        get
        {
            var location = IsResolved ? $"абзац {ResolvedBlockIndex + 1}" : "место не найдено";
            return $"{Title} — {location}";
        }
    }

    public void UpdateBookmark(BookBookmark bookmark, int? resolvedBlockIndex, string? resolutionMessage)
    {
        _bookmark = bookmark;
        Title = bookmark.Title;
        Note = bookmark.Note ?? string.Empty;
        ResolvedBlockIndex = resolvedBlockIndex;
        ResolutionMessage = resolutionMessage;
        OnPropertyChanged(nameof(Bookmark));
        OnPropertyChanged(nameof(Id));
        OnPropertyChanged(nameof(IsResolved));
    }
}
