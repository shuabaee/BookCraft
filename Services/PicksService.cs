using BookCraft.Models;

namespace BookCraft.Services;

/// <summary>
/// Personal picks from Open Library, for when the catalog has nothing left to recommend
/// (the SQL recommender only suggests catalog books you haven't read or rated yet).
/// Uses the same signals: books you rated highly, books you read, and your favorite genres.
/// </summary>
public class PicksService(BookService books, OpenLibraryService openLibrary, AuthService auth)
{
    public async Task<List<OpenLibraryBook>> GetOnlinePicksAsync(int limit, IReadOnlyCollection<Book> catalog)
    {
        if (!auth.IsLoggedIn || limit <= 0) return [];

        var ratingsTask = books.GetMyRatingsAsync();
        var historyTask = books.GetHistoryAsync();
        var profileTask = books.GetMyProfileAsync();
        await Task.WhenAll(ratingsTask, historyTask, profileTask);

        var byId = catalog.ToDictionary(b => b.Id);
        var liked = ratingsTask.Result.Where(r => r.Rating >= 4)
            .Select(r => byId.GetValueOrDefault(r.BookId)).OfType<Book>().ToList();
        var disliked = ratingsTask.Result.Where(r => r.Rating <= 2)
            .Select(r => byId.GetValueOrDefault(r.BookId)).OfType<Book>().ToList();
        var read = historyTask.Result.Select(h => h.Book).OfType<Book>().ToList();
        var favorites = profileTask.Result?.FavoriteGenres ?? [];

        // Authors you liked, most-liked first.
        var authors = liked.GroupBy(b => b.Author).OrderByDescending(g => g.Count())
            .Select(g => (Author: g.Key, Because: g.First().Title)).Take(2).ToList();

        // Genres: favorites first, then genres of books you liked or read; skip genres you rated down.
        var down = disliked.Select(b => b.Genre).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var genres = favorites.Select(g => (Genre: g, Reason: $"Your favorite genre: {g}"))
            .Concat(liked.Concat(read).GroupBy(b => b.Genre, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(g => g.Count())
                .Select(g => (Genre: g.Key, Reason: $"Because you liked {g.First().Title}")))
            .Where(g => !down.Contains(g.Genre))
            .DistinctBy(g => g.Genre.ToLowerInvariant())
            .Take(2).ToList();

        if (authors.Count == 0 && genres.Count == 0) return [];

        var authorTasks = authors.Select(a => SafeAsync(openLibrary.SearchAsync(a.Author, "author", 12), $"More from {a.Author}")).ToList();
        var genreTasks = genres.Select(g => SafeAsync(openLibrary.GetByGenreAsync(g.Genre, 12), g.Reason)).ToList();
        var lists = await Task.WhenAll(authorTasks.Concat(genreTasks));

        // Interleave the lists so picks mix authors and genres.
        var picks = new List<OpenLibraryBook>();
        var seen = new HashSet<string>();
        var pool = lists.Select(l => OpenLibraryService.ExcludeCatalog(l, catalog)).ToList();
        for (var i = 0; picks.Count < limit && pool.Any(l => i < l.Count); i++)
            foreach (var list in pool)
                if (i < list.Count && picks.Count < limit && seen.Add(list[i].WorkKey))
                    picks.Add(list[i]);
        return picks;
    }

    private static async Task<List<OpenLibraryBook>> SafeAsync(Task<List<OpenLibraryBook>> task, string reason)
    {
        try
        {
            var list = await task;
            foreach (var b in list) b.Reason = reason;
            return list;
        }
        catch { return []; } // one slow or failed lookup shouldn't empty the whole section
    }
}
