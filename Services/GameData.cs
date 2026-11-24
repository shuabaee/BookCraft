namespace BookCraft.Services;

/// <summary>Maps genres to ore blocks and colours.</summary>
public static class GenreStyle
{
    private record Style(string Texture, string Block, string Accent);

    private static readonly Dictionary<string, Style> Map = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Fantasy"] = new("ore-amethyst", "Amethyst Ore", "#a86cf0"),
        ["Sci-Fi"] = new("ore-diamond", "Diamond Ore", "#4aedd9"),
        ["Mystery"] = new("ore-lapis", "Lapis Ore", "#5b84e8"),
        ["Romance"] = new("ore-redstone", "Redstone Ore", "#e02020"),
        ["Horror"] = new("ore-nether", "Netherrack", "#9b4d4d"),
        ["Non-Fiction"] = new("ore-iron", "Iron Ore", "#d8af93"),
        ["Classic"] = new("ore-gold", "Gold Ore", "#fcdb05"),
        ["Dystopian"] = new("ore-coal", "Coal Ore", "#555555"),
        ["Programming"] = new("ore-emerald", "Emerald Ore", "#17dd62"),
        ["Self-Help"] = new("ore-copper", "Copper Ore", "#e07a4f"),
        ["Fiction"] = new("ore-quartz", "Quartz Ore", "#eeeae2"),
    };

    private static readonly Style[] Fallbacks = Map.Values.ToArray();

    /// <summary>The built-in genres, so genre pickers work even when the catalog is empty.</summary>
    public static IReadOnlyList<string> Known { get; } = Map.Keys.ToList();

    /// <summary>Built-in genres plus any extra ones users have typed in, sorted.</summary>
    public static List<string> WithKnown(IEnumerable<string> fromCatalog) =>
        Known.Concat(fromCatalog).Distinct(StringComparer.OrdinalIgnoreCase).Order().ToList();

    private static Style Get(string? genre)
    {
        if (string.IsNullOrWhiteSpace(genre)) return Fallbacks[0];
        if (Map.TryGetValue(genre, out var s)) return s;
        var hash = genre.ToLowerInvariant().Aggregate(0, (h, c) => h * 31 + c);
        return Fallbacks[Math.Abs(hash % Fallbacks.Length)];
    }

    public static string Texture(string? genre) => "tex-" + Get(genre).Texture;
    public static string Block(string? genre) => Get(genre).Block;
    public static string Accent(string? genre) => Get(genre).Accent;
}

public static class Splash
{
    private static readonly string[] Lines =
    [
        "Now with 100% more pages!", "Also try reading!", "Crafted in C#!", "Powered by Supabase!",
        "Emeralds for good books!", "Mine your next read!", "Certified page turner!", "Spoiler-free zone!",
        "Bookshelves not included!", "Read before bedtime!", "Tailwind-powered!", "Now in Blazor!",
        "Don't dig straight down your TBR!", "Plot twist ahead!", "Rated E for Everyone!",
    ];

    public static string Random() => Lines[System.Random.Shared.Next(Lines.Length)];
}

public record Store(string Name, string Url, string Note);

/// <summary>Real shipping needs payment + logistics contracts, so we redirect to stores instead.</summary>
public static class StoreLinks
{
    public static List<Store> For(string title, string author)
    {
        var q = Uri.EscapeDataString($"{title} {author}");
        return
        [
            new("National Book Store", $"https://nationalbookstore.com/search?q={q}", "PH • official"),
            new("Fully Booked", $"https://www.fullybookedonline.com/catalogsearch/result/?q={q}", "PH • official"),
            new("Shopee PH", $"https://shopee.ph/search?keyword={q}", "PH • marketplace"),
            new("Lazada PH", $"https://www.lazada.com.ph/catalog/?q={q}", "PH • marketplace"),
            new("Amazon", $"https://www.amazon.com/s?k={q}&i=stripbooks", "Ships worldwide"),
            new("Google Shopping", $"https://www.google.com/search?tbm=shop&q={q}", "Compare prices"),
            new("Open Library", $"https://openlibrary.org/search?q={q}", "Borrow free"),
        ];
    }
}

public static class Xp
{
    public const int BooksPerLevel = 3;
    public static int Level(int booksRead) => booksRead / BooksPerLevel;
    public static double Progress(int booksRead) => (booksRead % BooksPerLevel) / (double)BooksPerLevel;
}
