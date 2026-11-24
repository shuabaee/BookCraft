using BookCraft.Models;

namespace BookCraft.Services;

/// <summary>Everything the Advancements page needs to know about a player.</summary>
public record PlayerStats(
    int Shelved, int Finished, int Reading, int Want, int GenresFinished,
    int Reviews, int ReviewsWithComment, int BooksAdded, int Chests, int PublicChests,
    int Searches, bool HasFavorites);

/// <summary>One Minecraft-style advancement. Progress is (current, goal); earned when current reaches goal.</summary>
public record Advancement(string Title, string Description, string Icon, string Tab, Func<PlayerStats, int> Current, int Goal)
{
    public int Progress(PlayerStats s) => Math.Min(Current(s), Goal);
    public bool Earned(PlayerStats s) => Current(s) >= Goal;
}

/// <summary>The full list, grouped into tabs like the in-game advancements screen.</summary>
public static class Advancements
{
    public const string Reading = "Reading", Critic = "Critic", Crafting = "Crafting", Exploring = "Exploring";
    public static readonly string[] Tabs = [Reading, Critic, Crafting, Exploring];

    public static readonly IReadOnlyList<Advancement> All =
    [
        // Reading
        new("Stone Age", "Put a book on any shelf", "book", Reading, s => s.Shelved, 1),
        new("Getting an Upgrade", "Finish your first book", "check", Reading, s => s.Finished, 1),
        new("Acquire Hardware", "Finish 5 books", "pick", Reading, s => s.Finished, 5),
        new("Diamonds!", "Finish 15 books", "diamond", Reading, s => s.Finished, 15),
        new("Multitasker", "Have 3 books on your Reading shelf at once", "clock", Reading, s => s.Reading, 3),
        new("Wishful Thinking", "Put 5 books on Want to read", "star", Reading, s => s.Want, 5),

        // Critic
        new("Critic", "Rate your first book", "emerald", Critic, s => s.Reviews, 1),
        new("Wordsmith", "Write a review with a comment", "heart", Critic, s => s.ReviewsWithComment, 1),
        new("Voice of the Server", "Rate 10 books", "emerald", Critic, s => s.Reviews, 10),

        // Crafting
        new("Benchmarking", "Add a book to the BookCraft catalog", "plus", Crafting, s => s.BooksAdded, 1),
        new("Master Crafter", "Add 10 books to the catalog", "plus", Crafting, s => s.BooksAdded, 10),
        new("Treasure Hunter", "Make your first chest (reading list)", "chest", Crafting, s => s.Chests, 1),
        new("Sharing is Caring", "Make a public chest", "unlock", Crafting, s => s.PublicChests, 1),

        // Exploring
        new("Home Sweet Home", "Pick your favorite genres on your profile", "user", Exploring, s => s.HasFavorites ? 1 : 0, 1),
        new("Cartographer", "Search the library 10 times", "compass", Exploring, s => s.Searches, 10),
        new("Explorer", "Finish books in 3 different genres", "torch", Exploring, s => s.GenresFinished, 3),
        new("Adventuring Time", "Finish books in 6 different genres", "torch", Exploring, s => s.GenresFinished, 6),
    ];

    public static async Task<PlayerStats> LoadAsync(BookService books)
    {
        var history = books.GetHistoryAsync();
        var ratings = books.GetMyRatingsAsync();
        var added = books.CountBooksAddedAsync();
        var lists = books.GetMyListsAsync();
        var searches = books.GetSearchHistoryAsync(100);
        var profile = books.GetMyProfileAsync();
        await Task.WhenAll(history, ratings, added, lists, searches, profile);

        var h = history.Result;
        var finished = h.Where(x => x.Status == Shelf.Finished).ToList();
        return new PlayerStats(
            Shelved: h.Count,
            Finished: finished.Count,
            Reading: h.Count(x => x.Status == Shelf.Reading),
            Want: h.Count(x => x.Status == Shelf.Want),
            GenresFinished: finished.Where(x => x.Book != null).Select(x => x.Book!.Genre.ToLowerInvariant()).Distinct().Count(),
            Reviews: ratings.Result.Count,
            ReviewsWithComment: ratings.Result.Count(r => !string.IsNullOrWhiteSpace(r.Comment)),
            BooksAdded: added.Result,
            Chests: lists.Result.Count,
            PublicChests: lists.Result.Count(l => l.IsPublic),
            Searches: searches.Result.Count,
            HasFavorites: profile.Result?.FavoriteGenres.Count > 0);
    }
}
