using BookSpeaker.Core.Models;

namespace BookSpeaker.Core.Storage;

public interface IBookmarkStore
{
    Task<IReadOnlyList<BookBookmark>> LoadForBookAsync(
        string bookStorageKey,
        CancellationToken cancellationToken = default);

    Task SaveForBookAsync(
        string bookStorageKey,
        IReadOnlyList<BookBookmark> bookmarks,
        CancellationToken cancellationToken = default);
}
