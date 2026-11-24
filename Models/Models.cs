using System.Text.Json.Serialization;

namespace BookCraft.Models;

public class Book
{
    public long Id { get; set; }
    public string Title { get; set; } = "";
    public string Author { get; set; } = "";
    public string Genre { get; set; } = "";
    public string? Description { get; set; }
    public string? CoverUrl { get; set; }
    public string? Isbn { get; set; }
    public int? PublishedYear { get; set; }
    public Guid? CreatedBy { get; set; }
    public DateTimeOffset? CreatedAt { get; set; }

    // From the book_stats view / recommend_books function
    public decimal AvgRating { get; set; }
    public long RatingCount { get; set; }
    public decimal? Score { get; set; }
    public string? Reason { get; set; }
}

public class ProfileRef
{
    public string Username { get; set; } = "";
}

public class CountRow
{
    public long Count { get; set; }
}

public class Review
{
    public long Id { get; set; }
    public long BookId { get; set; }
    public Guid UserId { get; set; }
    public int Rating { get; set; }
    public string? Comment { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
    public ProfileRef? Reviewer { get; set; }
}

public class ReadingList
{
    public long Id { get; set; }
    public Guid UserId { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public bool IsPublic { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public ProfileRef? Owner { get; set; }
    public List<CountRow>? Items { get; set; }

    [JsonIgnore] public long ItemCount => Items?.FirstOrDefault()?.Count ?? 0;
}

public class ListItem
{
    public long ListId { get; set; }
    public long BookId { get; set; }
    public DateTimeOffset AddedAt { get; set; }
}

public class HistoryEntry
{
    public long Id { get; set; }
    public long BookId { get; set; }
    public DateTimeOffset ReadAt { get; set; }
    /// <summary>want | reading | finished. Rows from before shelves existed count as finished.</summary>
    public string Status { get; set; } = Shelf.Finished;
    [JsonIgnore] public Book? Book { get; set; }
}

public class SearchEntry
{
    public long Id { get; set; }
    public string Query { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

public class Profile
{
    public Guid Id { get; set; }
    public string Username { get; set; } = "";
    public List<string> FavoriteGenres { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; }
}

// ---- Auth ----
public class AuthSession
{
    public string AccessToken { get; set; } = "";
    public string RefreshToken { get; set; } = "";
    public long ExpiresAt { get; set; }
    public long ExpiresIn { get; set; }
    public AuthUser? User { get; set; }

    [JsonIgnore]
    public bool IsExpired => ExpiresAt > 0 && DateTimeOffset.UtcNow.ToUnixTimeSeconds() > ExpiresAt - 60;
}

public class AuthUser
{
    public Guid Id { get; set; }
    public string? Email { get; set; }
    public UserMeta? UserMetadata { get; set; }
}

public class UserMeta
{
    public string? Username { get; set; }
}

/// <summary>Reading shelves. Only "finished" books earn XP.</summary>
public static class Shelf
{
    public const string Want = "want", Reading = "reading", Finished = "finished";
    public static readonly string[] All = [Want, Reading, Finished];

    public static string Label(string status) => status switch
    {
        Want => "Want to read",
        Reading => "Reading",
        _ => "Finished",
    };

    public static string Icon(string status) => status switch
    {
        Want => "star",
        Reading => "book",
        _ => "check",
    };
}
