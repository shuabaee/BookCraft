using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using System.Text.RegularExpressions;
using BookCraft.Models;

namespace BookCraft.Services;

/// <summary>A book found on Open Library (not yet in the BookCraft catalog).</summary>
public class OpenLibraryBook
{
    public string WorkKey { get; set; } = "";       // e.g. "/works/OL893414W"
    public string Title { get; set; } = "";
    public string Author { get; set; } = "";
    public int? PublishedYear { get; set; }
    public string? Isbn { get; set; }
    public string? CoverUrl { get; set; }
    public string Genre { get; set; } = "Fiction";
    public List<string> Isbns { get; set; } = [];
    public List<string> Subjects { get; set; } = [];

    /// <summary>Why it was suggested (personal picks only).</summary>
    public string? Reason { get; set; }

    /// <summary>"OL893414W": the id used in our own /books/ol/{id} page.</summary>
    public string WorkId => WorkKey.Split('/').Last();

    public string Url => $"https://openlibrary.org{WorkKey}";

    /// <summary>Our in-app page for this book. Carries the genre it was shown with so it stays the same.</summary>
    public string AppUrl => $"books/ol/{WorkId}?genre={Uri.EscapeDataString(Genre)}";

    /// <summary>A separate copy, so a page can change its own (e.g. Genre) without touching cached data.</summary>
    public OpenLibraryBook Clone()
    {
        var copy = (OpenLibraryBook)MemberwiseClone();
        copy.Isbns = [.. Isbns];
        copy.Subjects = [.. Subjects];
        return copy;
    }

    /// <summary>Shape it like a catalog Book so existing components (covers) can show it.</summary>
    public Book ToBook(string? description = null) => new()
    {
        Title = Title,
        Author = Author,
        Genre = Genre,
        PublishedYear = PublishedYear,
        Isbn = Isbn,
        CoverUrl = CoverUrl,
        Description = description,
    };
}

/// <summary>Client for the public Open Library Search API (https://openlibrary.org/dev/docs/api/search). No key needed.</summary>
public class OpenLibraryService(HttpClient http, IMemoryCache cache)
{
    private const string Fields = "key,title,author_name,first_publish_year,isbn,cover_i,subject";

    /// <param name="mode">all | title | author (same as the local search)</param>
    /// <param name="offset">How many results to skip (for "Load more").</param>
    public Task<List<OpenLibraryBook>> SearchAsync(string query, string mode = "all", int limit = 18, int offset = 0)
    {
        var q = query.Trim();
        if (q.Length == 0) return Task.FromResult(new List<OpenLibraryBook>());

        var param = mode switch { "title" => "title", "author" => "author", _ => "q" };
        return FetchAsync($"search.json?{param}={Uri.EscapeDataString(q)}&fields={Fields}&limit={limit}&offset={offset}", "docs");
    }

    /// <summary>What Open Library readers are opening this week.</summary>
    public async Task<List<OpenLibraryBook>> GetTrendingAsync(int limit = 12, int offset = 0)
    {
        // The trending list has no reliable offset, so ask for more and skip (the response is cached).
        var all = await FetchAsync($"trending/weekly.json?fields={Fields}&limit={limit + offset}", "works");
        return all.Skip(offset).ToList();
    }

    /// <summary>The most-read English books for one of BookCraft's genres.</summary>
    public Task<List<OpenLibraryBook>> GetByGenreAsync(string genre, int limit = 12, int offset = 0)
    {
        var subject = GenreSubjects.GetValueOrDefault(genre, genre.ToLowerInvariant());
        return FetchAsync(
            $"search.json?subject={Uri.EscapeDataString(subject)}&language=eng&sort=readinglog&fields={Fields}&limit={limit}&offset={offset}",
            "docs", forcedGenre: genre);
    }

    /// <summary>One work by its id (e.g. "OL893414W"), or null if Open Library doesn't know it.</summary>
    public async Task<OpenLibraryBook?> GetWorkAsync(string workId)
    {
        if (!Regex.IsMatch(workId, "^OL[0-9]+W$")) return null;

        // Any card you clicked was in a list we already loaded, so its details are usually here:
        // the page opens instantly and doesn't depend on Open Library being fast.
        if (cache.TryGetValue<OpenLibraryBook>("olbook:" + workId, out var known) && known != null)
            return known.Clone();

        var q = Uri.EscapeDataString($"key:\"/works/{workId}\"");
        return (await FetchAsync($"search.json?q={q}&fields={Fields}&limit=1", "docs")).FirstOrDefault();
    }

    /// <summary>Drops books that are already in the catalog (same ISBN, or same title + author).</summary>
    public static List<OpenLibraryBook> ExcludeCatalog(IEnumerable<OpenLibraryBook> found, IEnumerable<Book> catalog)
    {
        var names = new HashSet<string>(); var isbns = new HashSet<string>();
        foreach (var b in catalog)
        {
            names.Add(NameKey(b.Title, b.Author));
            if (!string.IsNullOrWhiteSpace(b.Isbn)) isbns.Add(b.Isbn);
        }
        return found.Where(o => !names.Contains(NameKey(o.Title, o.Author)) && !o.Isbns.Any(isbns.Contains)).ToList();
    }

    /// <summary>
    /// Loose title + author key so "Frankenstein; or, The Modern Prometheus" by "Mary W. Shelley"
    /// matches "Frankenstein" by "Mary Shelley": drops subtitles, punctuation and initials.
    /// </summary>
    public static string NameKey(string title, string author)
    {
        var t = title.ToLowerInvariant();
        var cut = t.IndexOfAny([':', ';', '(', '[']);
        if (cut > 0) t = t[..cut];
        t = new string(t.Where(char.IsLetterOrDigit).ToArray());
        if (t.StartsWith("the") && t.Length > 3) t = t[3..];

        // Author: keep the surname (last word), which survives "J.R.R." vs "J. R. R." spellings.
        var words = author.ToLowerInvariant().Split([' ', '.', ','], StringSplitOptions.RemoveEmptyEntries);
        var a = words.Length > 0 ? new string(words[^1].Where(char.IsLetterOrDigit).ToArray()) : "";
        return $"{t}|{a}";
    }

    private async Task<List<OpenLibraryBook>> FetchAsync(string url, string listProperty, string? forcedGenre = null)
    {
        using var doc = await GetJsonAsync(url);
        if (doc == null || !doc.RootElement.TryGetProperty(listProperty, out var docs)) return [];

        var results = new List<OpenLibraryBook>();
        var seen = new HashSet<string>();
        foreach (var d in docs.EnumerateArray())
        {
            var title = Str(d, "title");
            var key = Str(d, "key");
            if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(key) || !seen.Add(key)) continue;

            var isbns = StrArray(d, "isbn");
            var isbn13 = isbns.FirstOrDefault(i => i.Length == 13 && i.StartsWith("97"));
            var cover = d.TryGetProperty("cover_i", out var c) && c.TryGetInt64(out var coverId)
                ? $"https://covers.openlibrary.org/b/id/{coverId}-L.jpg" : null;

            var book = new OpenLibraryBook
            {
                WorkKey = key,
                Title = title,
                Author = StrArray(d, "author_name").FirstOrDefault() ?? "Unknown author",
                PublishedYear = d.TryGetProperty("first_publish_year", out var y) && y.TryGetInt32(out var yr) && yr > 0 ? yr : null,
                Isbn = isbn13 ?? isbns.FirstOrDefault(),
                Isbns = isbns.Take(40).ToList(),
                CoverUrl = cover,
                Genre = forcedGenre ?? GuessGenre(StrArray(d, "subject")),
                Subjects = CleanSubjects(StrArray(d, "subject")),
            };
            results.Add(book);
            cache.Set("olbook:" + book.WorkId, book.Clone(),
                new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(6), Size = 2_000 });
        }
        return results;
    }

    /// <summary>A few readable subject tags (skips machine tags like "nyt:..." and duplicates).</summary>
    private static List<string> CleanSubjects(List<string> subjects) =>
        subjects.Where(s => !s.Contains(':') && !s.Contains('=') && s.Length <= 40)
            .Select(s => s.Trim())
            .DistinctBy(s => s.ToLowerInvariant())
            .Take(10).ToList();

    /// <summary>The Open Library subject used to find books for each BookCraft genre.</summary>
    private static readonly Dictionary<string, string> GenreSubjects = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Fantasy"] = "fantasy",
        ["Sci-Fi"] = "science fiction",
        ["Mystery"] = "detective and mystery stories",
        ["Romance"] = "romance",
        ["Horror"] = "horror stories",
        ["Non-Fiction"] = "nonfiction",
        ["Classic"] = "classic literature",
        ["Dystopian"] = "dystopias",
        ["Programming"] = "computer programming",
        ["Self-Help"] = "self-help",
        ["Fiction"] = "fiction",
    };

    /// <summary>Fetches the work's description (follows one redirect). Returns null if there isn't one.</summary>
    public async Task<string?> GetDescriptionAsync(string workKey)
    {
        for (var hop = 0; hop < 2; hop++)
        {
            using var doc = await GetJsonAsync($"{workKey.TrimStart('/')}.json");
            if (doc == null) return null;
            var root = doc.RootElement;

            if (root.TryGetProperty("type", out var t) && Str(t, "key") == "/type/redirect" && Str(root, "location") is { } next)
            {
                workKey = next;
                continue;
            }

            if (!root.TryGetProperty("description", out var desc)) return null;
            var text = desc.ValueKind == JsonValueKind.String ? desc.GetString() : Str(desc, "value");
            return string.IsNullOrWhiteSpace(text) ? null : Clean(text);
        }
        return null;
    }

    // ---------------- helpers ----------------

    /// <summary>
    /// Fetches a JSON document, remembering the raw response for a while so repeat visits are instant.
    /// The text is cached (not parsed objects), so callers can't accidentally change each other's results.
    /// </summary>
    private async Task<JsonDocument?> GetJsonAsync(string url)
    {
        if (cache.TryGetValue<string>("ol:" + url, out var cached) && cached != null)
            return JsonDocument.Parse(cached);

        const string busy = "Open Library is slow or busy right now. Please try again in a moment.";
        // Open Library sometimes answers with a 5xx or stalls when it's overloaded; one retry fixes most of those.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var res = await http.GetAsync(url);
                var status = (int)res.StatusCode;
                if (status >= 500 || status == 429)
                {
                    if (attempt < 2) { await Task.Delay(500); continue; }
                    throw new SupabaseException(busy);
                }
                if (!res.IsSuccessStatusCode) throw new SupabaseException($"Open Library returned {status}.");
                var text = await res.Content.ReadAsStringAsync();

                // Book details rarely change; lists (trending, searches) refresh more often.
                var ttl = url.StartsWith("works/") ? TimeSpan.FromHours(6) : TimeSpan.FromMinutes(20);
                cache.Set("ol:" + url, text, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = ttl, Size = text.Length });
                return JsonDocument.Parse(text);
            }
            catch (TaskCanceledException) when (attempt < 2) { /* timed out: try once more */ }
            catch (TaskCanceledException) { throw new SupabaseException(busy); }
            catch (HttpRequestException) when (attempt < 2) { await Task.Delay(500); }
            catch (HttpRequestException ex) { throw new SupabaseException($"Could not reach Open Library: {ex.Message}"); }
        }
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() : null;

    private static List<string> StrArray(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList()
            : [];

    /// <summary>Drops Open Library's trailing source/link notes and keeps descriptions a sensible length.</summary>
    private static string Clean(string text)
    {
        var cut = text.IndexOf("\n----------", StringComparison.Ordinal);
        if (cut > 0) text = text[..cut];
        text = text.Replace("\r", "");
        // Markdown leftovers: "[text][1]" / "[text](url)" -> "text", drop "[1]: url" lines and lone "Source" lines.
        text = Regex.Replace(text, @"\[([^\]]+)\]\[\d+\]", "$1");
        text = Regex.Replace(text, @"\[([^\]]+)\]\([^)]*\)", "$1");
        text = Regex.Replace(text, @"(?m)^\s*\[\d+\]:.*$", "");
        text = Regex.Replace(text, @"(?mi)^\s*\(?\s*source\s*\)?\s*$", "");
        text = Regex.Replace(text, @"\n{3,}", "\n\n").Trim();
        return text.Length > 1500 ? text[..1500].TrimEnd() + "…" : text;
    }

    // Order matters: the first rule that matches any subject wins.
    private static readonly (string Genre, string[] Keywords)[] GenreRules =
    [
        ("Programming", ["programming", "computer software", "software engineering", "computer science"]),
        ("Dystopian", ["dystopia"]),
        ("Sci-Fi", ["science fiction", "science-fiction"]),
        ("Horror", ["horror", "ghost stories", "vampires", "zombies"]),
        ("Mystery", ["mystery", "detective", "crime", "thriller", "suspense"]),
        ("Fantasy", ["fantasy", "magic", "wizards", "dragons"]),
        ("Romance", ["romance", "love stories"]),
        ("Self-Help", ["self-help", "self-actualization", "personal development", "success", "habits"]),
        ("Classic", ["classic literature", "classics"]),
        ("Non-Fiction", ["biography", "history", "science", "philosophy", "psychology", "economics", "nonfiction", "non-fiction"]),
    ];

    /// <summary>Maps Open Library subjects to one of BookCraft's genres; defaults to Fiction.</summary>
    public static string GuessGenre(IEnumerable<string> subjects)
    {
        var lower = subjects.Take(60).Select(s => s.ToLowerInvariant()).ToList();
        var isFiction = lower.Any(s => s.Contains("fiction") && !s.Contains("non-fiction") && !s.Contains("nonfiction"));
        foreach (var (genre, keywords) in GenreRules)
        {
            if (genre == "Non-Fiction" && isFiction) continue;
            if (lower.Any(s => keywords.Any(s.Contains)))
                return genre;
        }
        return "Fiction";
    }
}
