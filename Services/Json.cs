using System.Text.Json;
using System.Text.Json.Serialization;

namespace BookCraft.Services;

public static class Json
{
    // Supabase/Postgres uses snake_case column names.
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    /// <summary>Pulls a readable message out of a Supabase error body.</summary>
    public static string? ErrorMessage(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            foreach (var key in new[] { "msg", "error_description", "message", "error" })
                if (doc.RootElement.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String)
                    return v.GetString();
        }
        catch (JsonException) { }
        return null;
    }
}

public class SupabaseException(string message) : Exception(message);
