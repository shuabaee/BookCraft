using BookCraft.Models;

namespace BookCraft.Services;

/// <summary>All app data calls: books, reviews, lists, history, profile, recommendations.</summary>
public class BookService(SupabaseClient db, AuthService auth)
{
    private static string Q(string s) => Uri.EscapeDataString(s);

    private Guid RequireUser() =>
        auth.UserId ?? throw new SupabaseException("Please log in first.");

    // ---------------- Books ----------------

    public async Task<List<string>> GetGenresAsync()
    {
        var rows = await db.GetAsync<Book>("books?select=genre");
        return rows.Select(b => b.Genre).Distinct().Order().ToList();
    }

    public async Task<List<string>> GetAuthorsAsync()
    {
        var rows = await db.GetAsync<Book>("books?select=author");
        return rows.Select(b => b.Author).Distinct().Order().ToList();
    }

    public Task<List<Book>> GetBooksAsync(string? genre = null, string? author = null, string sort = "top", int? limit = null)
    {
        var parts = new List<string> { "select=*" };
        if (!string.IsNullOrWhiteSpace(genre)) parts.Add($"genre=eq.{Q(genre)}");
        if (!string.IsNullOrWhiteSpace(author)) parts.Add($"author=eq.{Q(author)}");
        parts.Add("order=" + sort switch
        {
            "title" => "title.asc",
            "newest" => "created_at.desc",
            "popular" => "rating_count.desc,avg_rating.desc",
            "year" => "published_year.desc.nullslast",
            _ => "avg_rating.desc,rating_count.desc,title.asc",
        });
        if (limit != null) parts.Add($"limit={limit}");
        return db.GetAsync<Book>("book_stats?" + string.Join("&", parts));
    }

    public async Task<Book?> GetBookAsync(long id) =>
        (await db.GetAsync<Book>($"book_stats?select=*&id=eq.{id}")).FirstOrDefault();

    public async Task<List<Book>> GetBooksByIdsAsync(IEnumerable<long> ids)
    {
        var list = ids.Distinct().ToList();
        if (list.Count == 0) return [];
        return await db.GetAsync<Book>($"book_stats?select=*&id=in.({string.Join(",", list)})");
    }

    /// <param name="mode">all | title | author</param>
    public async Task<List<Book>> SearchAsync(string query, string mode = "all")
    {
        // Strip characters that have meaning in PostgREST filters.
        var clean = new string(query.Where(c => !",()*%:\"\\".Contains(c)).ToArray()).Trim();
        if (clean.Length == 0) return [];

        var filter = mode switch
        {
            "title" => $"title=ilike.{Q($"*{clean}*")}",
            "author" => $"author=ilike.{Q($"*{clean}*")}",
            _ => "or=" + Q($"(title.ilike.\"*{clean}*\",author.ilike.\"*{clean}*\")"),
        };
        return await db.GetAsync<Book>($"book_stats?select=*&{filter}&order=avg_rating.desc,title.asc&limit=60");
    }

    /// <summary>Finds a catalog book matching any of the ISBNs, or the same title + author (case-insensitive).</summary>
    public async Task<Book?> FindExistingAsync(string title, string author, IEnumerable<string>? isbns = null)
    {
        var isbnList = (isbns ?? []).Select(i => i.Replace("-", "").Trim())
            .Where(i => i.Length > 0 && i.All(char.IsLetterOrDigit)).Distinct().Take(40).ToList();
        if (isbnList.Count > 0)
        {
            var byIsbn = await db.GetAsync<Book>($"books?select=id,title,author&isbn=in.({string.Join(",", isbnList)})&limit=1");
            if (byIsbn.Count > 0) return byIsbn[0];
        }

        // Small catalog, so compare loosely in memory (ignores subtitles, punctuation, initials).
        var key = OpenLibraryService.NameKey(title, author);
        var all = await db.GetAsync<Book>("books?select=id,title,author");
        return all.FirstOrDefault(b => OpenLibraryService.NameKey(b.Title, b.Author) == key);
    }

    /// <summary>Copies an Open Library book into the catalog (with its description) and returns its id.
    /// If it's already there, returns the existing id instead of making a duplicate.</summary>
    public async Task<long> ImportFromOpenLibraryAsync(OpenLibraryBook ol, OpenLibraryService api)
    {
        RequireUser();
        var existing = await FindExistingAsync(ol.Title, ol.Author, ol.Isbns);
        if (existing != null) return existing.Id;

        string? description = null;
        try { description = await api.GetDescriptionAsync(ol.WorkKey); }
        catch { /* a missing description shouldn't block the import */ }

        return await AddBookAsync(ol.ToBook(description));
    }

    public async Task<long> AddBookAsync(Book book)
    {
        RequireUser();
        var created = await db.SendAsync<List<Book>>(HttpMethod.Post, "books", new
        {
            title = book.Title.Trim(),
            author = book.Author.Trim(),
            genre = book.Genre.Trim(),
            description = string.IsNullOrWhiteSpace(book.Description) ? null : book.Description.Trim(),
            cover_url = string.IsNullOrWhiteSpace(book.CoverUrl) ? null : book.CoverUrl.Trim(),
            isbn = string.IsNullOrWhiteSpace(book.Isbn) ? null : book.Isbn.Replace("-", "").Trim(),
            published_year = book.PublishedYear,
        }, "return=representation");
        return created?.FirstOrDefault()?.Id ?? 0;
    }

    /// <summary>Saves changes to a book. Only the person who added it can (enforced by the database).</summary>
    public async Task UpdateBookAsync(Book book)
    {
        var uid = RequireUser();
        // A dictionary so cleared fields are sent as null (the shared JSON options skip null properties).
        var changes = new Dictionary<string, object?>
        {
            ["title"] = book.Title.Trim(),
            ["author"] = book.Author.Trim(),
            ["genre"] = book.Genre.Trim(),
            ["description"] = string.IsNullOrWhiteSpace(book.Description) ? null : book.Description.Trim(),
            ["cover_url"] = string.IsNullOrWhiteSpace(book.CoverUrl) ? null : book.CoverUrl.Trim(),
            ["isbn"] = string.IsNullOrWhiteSpace(book.Isbn) ? null : book.Isbn.Replace("-", "").Trim(),
            ["published_year"] = book.PublishedYear,
        };
        var updated = await db.SendAsync<List<Book>>(HttpMethod.Patch, $"books?id=eq.{book.Id}&created_by=eq.{uid}", changes, "return=representation");
        if (updated == null || updated.Count == 0) throw new SupabaseException("Only the person who added this book can edit it.");
    }

    public async Task<List<Book>> GetRecommendationsAsync(int limit = 12) =>
        await db.RpcAsync<List<Book>>("recommend_books", new { p_limit = limit }) ?? [];

    // ---------------- Reviews ----------------

    public Task<List<Review>> GetReviewsAsync(long bookId) =>
        db.GetAsync<Review>($"reviews?select=*,reviewer:profiles(username)&book_id=eq.{bookId}&order=created_at.desc");

    public async Task SaveReviewAsync(long bookId, int rating, string? comment)
    {
        var uid = RequireUser();
        await db.SendAsync(HttpMethod.Post, "reviews?on_conflict=book_id,user_id", new
        {
            book_id = bookId,
            user_id = uid,
            rating,
            comment = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim(),
            updated_at = DateTimeOffset.UtcNow,
        }, "resolution=merge-duplicates,return=minimal");
    }

    public Task DeleteReviewAsync(long reviewId) =>
        db.SendAsync(HttpMethod.Delete, $"reviews?id=eq.{reviewId}&user_id=eq.{RequireUser()}");

    /// <summary>Your ratings (book + stars only), for personal picks.</summary>
    public async Task<List<Review>> GetMyRatingsAsync()
    {
        if (auth.UserId is not { } uid) return [];
        return await db.GetAsync<Review>($"reviews?select=book_id,rating,comment&user_id=eq.{uid}");
    }

    /// <summary>How many catalog books you added (by hand or from Open Library).</summary>
    public async Task<int> CountBooksAddedAsync()
    {
        if (auth.UserId is not { } uid) return 0;
        return (await db.GetAsync<Book>($"books?select=id&created_by=eq.{uid}")).Count;
    }

    public async Task<int> CountMyReviewsAsync()
    {
        if (auth.UserId is not { } uid) return 0;
        return (await db.GetAsync<Review>($"reviews?select=id&user_id=eq.{uid}")).Count;
    }

    // ---------------- Reading history (private) ----------------

    public async Task<List<HistoryEntry>> GetHistoryAsync()
    {
        if (auth.UserId is not { } uid) return [];
        var rows = await db.GetAsync<HistoryEntry>($"reading_history?select=*&user_id=eq.{uid}&order=read_at.desc");
        var books = (await GetBooksByIdsAsync(rows.Select(r => r.BookId))).ToDictionary(b => b.Id);
        foreach (var r in rows) r.Book = books.GetValueOrDefault(r.BookId);
        return rows;
    }

    /// <summary>Which shelf this book is on for you (want / reading / finished), or null.</summary>
    public async Task<string?> GetShelfAsync(long bookId)
    {
        if (auth.UserId is not { } uid) return null;
        var rows = await db.GetAsync<HistoryEntry>($"reading_history?select=*&user_id=eq.{uid}&book_id=eq.{bookId}");
        return rows.FirstOrDefault()?.Status;
    }

    /// <summary>Puts a book on a shelf (moving it if it's on another one).</summary>
    public async Task SetShelfAsync(long bookId, string status)
    {
        var uid = RequireUser();
        if (!Shelf.All.Contains(status)) throw new SupabaseException("Unknown shelf.");
        try
        {
            await db.SendAsync(HttpMethod.Post, "reading_history?on_conflict=user_id,book_id",
                new { user_id = uid, book_id = bookId, status, read_at = DateTimeOffset.UtcNow },
                "resolution=merge-duplicates,return=minimal");
        }
        catch (SupabaseException ex) when (ex.Message.Contains("status", StringComparison.OrdinalIgnoreCase))
        {
            throw new SupabaseException("Shelves need a quick database update: run supabase/migrations/2026-11-24-reading-shelves.sql in the Supabase SQL Editor.");
        }
    }

    /// <summary>How many books you've finished (this is what earns XP).</summary>
    public async Task<int> CountFinishedAsync() =>
        (await GetHistoryAsync()).Count(h => h.Status == Shelf.Finished);

    public Task UnmarkReadAsync(long bookId) =>
        db.SendAsync(HttpMethod.Delete, $"reading_history?user_id=eq.{RequireUser()}&book_id=eq.{bookId}");

    // ---------------- Search history (private) ----------------

    public async Task LogSearchAsync(string query)
    {
        if (auth.UserId is not { } uid || string.IsNullOrWhiteSpace(query)) return;
        try
        {
            await db.SendAsync(HttpMethod.Post, "search_history",
                new { user_id = uid, query = query.Trim() }, "return=minimal");
        }
        catch { /* logging a search should never break searching */ }
    }

    public async Task<List<SearchEntry>> GetSearchHistoryAsync(int limit = 20)
    {
        if (auth.UserId is not { } uid) return [];
        return await db.GetAsync<SearchEntry>($"search_history?select=*&user_id=eq.{uid}&order=created_at.desc&limit={limit}");
    }

    public Task ClearSearchHistoryAsync() =>
        db.SendAsync(HttpMethod.Delete, $"search_history?user_id=eq.{RequireUser()}");

    // ---------------- Reading lists ----------------

    public Task<List<ReadingList>> GetMyListsAsync() =>
        db.GetAsync<ReadingList>($"reading_lists?select=*,items:reading_list_items(count)&user_id=eq.{RequireUser()}&order=created_at.desc");

    public Task<List<ReadingList>> GetPublicListsAsync() =>
        db.GetAsync<ReadingList>("reading_lists?select=*,owner:profiles(username),items:reading_list_items(count)&is_public=eq.true&order=created_at.desc");

    public async Task<ReadingList?> GetListAsync(long id) =>
        (await db.GetAsync<ReadingList>($"reading_lists?select=*,owner:profiles(username)&id=eq.{id}")).FirstOrDefault();

    public async Task<List<Book>> GetListBooksAsync(long listId)
    {
        var items = await db.GetAsync<ListItem>($"reading_list_items?select=*&list_id=eq.{listId}&order=added_at.desc");
        var books = (await GetBooksByIdsAsync(items.Select(i => i.BookId))).ToDictionary(b => b.Id);
        return items.Where(i => books.ContainsKey(i.BookId)).Select(i => books[i.BookId]).ToList();
    }

    /// <summary>Which of my lists already contain this book.</summary>
    public async Task<HashSet<long>> GetMyListIdsWithBookAsync(long bookId, IEnumerable<long> myListIds)
    {
        var ids = myListIds.ToList();
        if (ids.Count == 0) return [];
        var rows = await db.GetAsync<ListItem>($"reading_list_items?select=list_id&book_id=eq.{bookId}&list_id=in.({string.Join(",", ids)})");
        return rows.Select(r => r.ListId).ToHashSet();
    }

    public async Task<ReadingList?> CreateListAsync(string name, string? description, bool isPublic)
    {
        var uid = RequireUser();
        var created = await db.SendAsync<List<ReadingList>>(HttpMethod.Post, "reading_lists", new
        {
            user_id = uid,
            name = name.Trim(),
            description = string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
            is_public = isPublic,
        }, "return=representation");
        return created?.FirstOrDefault();
    }

    public Task UpdateListAsync(ReadingList list) =>
        db.SendAsync(HttpMethod.Patch, $"reading_lists?id=eq.{list.Id}&user_id=eq.{RequireUser()}", new
        {
            name = list.Name.Trim(),
            description = list.Description,
            is_public = list.IsPublic,
        });

    public Task DeleteListAsync(long id) =>
        db.SendAsync(HttpMethod.Delete, $"reading_lists?id=eq.{id}&user_id=eq.{RequireUser()}");

    public Task AddToListAsync(long listId, long bookId) =>
        db.SendAsync(HttpMethod.Post, "reading_list_items",
            new { list_id = listId, book_id = bookId }, "resolution=ignore-duplicates,return=minimal");

    public Task RemoveFromListAsync(long listId, long bookId) =>
        db.SendAsync(HttpMethod.Delete, $"reading_list_items?list_id=eq.{listId}&book_id=eq.{bookId}");

    // ---------------- Profile ----------------

    public async Task<Profile?> GetMyProfileAsync()
    {
        if (auth.UserId is not { } uid) return null;
        return (await db.GetAsync<Profile>($"profiles?select=*&id=eq.{uid}")).FirstOrDefault();
    }

    public async Task UpdateProfileAsync(string username, List<string> favoriteGenres)
    {
        var uid = RequireUser();
        await db.SendAsync(HttpMethod.Patch, $"profiles?id=eq.{uid}",
            new { username = username.Trim(), favorite_genres = favoriteGenres });
        await auth.UpdateUsernameAsync(username.Trim());
    }
}
