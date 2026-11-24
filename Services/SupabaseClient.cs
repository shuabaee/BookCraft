using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace BookCraft.Services;

/// <summary>Minimal client for the Supabase REST API (PostgREST). Sends the user's token so Row Level Security applies.</summary>
public class SupabaseClient(IHttpClientFactory httpFactory, SupabaseOptions opt, AuthService auth)
{
    public async Task<List<T>> GetAsync<T>(string pathAndQuery) =>
        await SendAsync<List<T>>(HttpMethod.Get, pathAndQuery) ?? [];

    public Task<T?> RpcAsync<T>(string function, object args) =>
        SendAsync<T>(HttpMethod.Post, $"rpc/{function}", args);

    public async Task<T?> SendAsync<T>(HttpMethod method, string path, object? body = null, string? prefer = null)
    {
        var text = await SendRawAsync(method, path, body, prefer);
        return string.IsNullOrWhiteSpace(text) ? default : JsonSerializer.Deserialize<T>(text, Json.Options);
    }

    public Task SendAsync(HttpMethod method, string path, object? body = null, string? prefer = null) =>
        SendRawAsync(method, path, body, prefer);

    private async Task<string> SendRawAsync(HttpMethod method, string path, object? body, string? prefer, bool canRetry = true)
    {
        await auth.EnsureInitializedAsync();
        if (auth.Session?.IsExpired == true) await auth.RefreshAsync();

        var http = httpFactory.CreateClient();
        using var req = new HttpRequestMessage(method, $"{opt.Url}/rest/v1/{path}");
        opt.ApplyHeaders(req, auth.IsLoggedIn ? auth.Session!.AccessToken : null);
        if (prefer != null) req.Headers.TryAddWithoutValidation("Prefer", prefer);
        if (body != null) req.Content = JsonContent.Create(body, options: Json.Options);

        HttpResponseMessage res;
        try { res = await http.SendAsync(req); }
        catch (HttpRequestException ex) { throw new SupabaseException($"Could not reach Supabase: {ex.Message}"); }

        using (res)
        {
            var text = await res.Content.ReadAsStringAsync();

            if (res.StatusCode == HttpStatusCode.Unauthorized && canRetry && auth.IsLoggedIn && await auth.RefreshAsync())
                return await SendRawAsync(method, path, body, prefer, canRetry: false);

            if (!res.IsSuccessStatusCode)
                throw new SupabaseException(Friendly(text, res.StatusCode));

            return text;
        }
    }

    private static string Friendly(string body, HttpStatusCode status)
    {
        var msg = Json.ErrorMessage(body) ?? $"Request failed ({(int)status}).";
        if (msg.Contains("duplicate key")) return "That already exists.";
        if (msg.Contains("row-level security")) return "You don't have permission to do that.";
        if (msg.Contains("Could not find the table") || msg.Contains("does not exist"))
            return "Database tables not found. Run supabase/schema.sql in the Supabase SQL editor first.";
        return msg;
    }
}
