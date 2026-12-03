using BookSpeaker.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BookSpeaker.App.ViewModels;

/// <summary>
/// Элемент отображения одного текстового блока книги в виртуализированном списке.
/// </summary>
public sealed class BookBlockViewModel : ObservableObject
{
    private bool _isActive;

    public BookBlockViewModel(BookBlock block)
    {
        Block = block ?? throw new ArgumentNullException(nameof(block));
    }

    public BookBlock Block { get; }
    public int Index => Block.Id;
    public int DisplayNumber => Block.Id + 1;
    public BookBlockKind Kind => Block.Kind;
    public string Text => Block.Text;

    public bool IsActive
    {
        get => _isActive;
        set => SetProperty(ref _isActive, value);
    }

    public string AccessibilityLabel => $"Абзац {DisplayNumber}: {Text}";
}
