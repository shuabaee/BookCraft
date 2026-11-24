using System.Net.Http.Json;
using System.Text.Json;
using BookCraft.Models;
using Microsoft.AspNetCore.Components.Server.ProtectedBrowserStorage;

namespace BookCraft.Services;

/// <summary>Talks to Supabase Auth (GoTrue) and keeps the session in encrypted browser storage.</summary>
public class AuthService(IHttpClientFactory httpFactory, SupabaseOptions opt, ProtectedLocalStorage storage)
{
    private const string StorageKey = "bookcraft.session";
    private Task? _init;

    public AuthSession? Session { get; private set; }
    public AuthUser? User => Session?.User;
    public bool IsLoggedIn => User != null && !string.IsNullOrEmpty(Session?.AccessToken);
    public Guid? UserId => User?.Id;
    public string DisplayName =>
        User?.UserMetadata?.Username ?? User?.Email?.Split('@')[0] ?? "Player";

    public event Action? Changed;

    /// <summary>Restores the saved session once per browser tab. Safe to call many times.</summary>
    public Task EnsureInitializedAsync() => _init ??= RestoreAsync();

    private async Task RestoreAsync()
    {
        try
        {
            var saved = await storage.GetAsync<AuthSession>(StorageKey);
            if (saved.Success && saved.Value?.User != null)
            {
                Session = saved.Value;
                if (Session.IsExpired) await RefreshAsync();
            }
        }
        catch
        {
            Session = null; // corrupted or unreadable storage -> just start logged out
        }
        Changed?.Invoke();
    }

    /// <summary>Signs in with a username and password.</summary>
    public async Task<string?> SignInAsync(string username, string password)
    {
        const string wrong = "Wrong username or password.";

        // Supabase Auth signs in by email, so look up the account's email first. The database only
        // hands it back when the password is right, so usernames never leak anyone's email.
        var email = await LookUpLoginEmailAsync(username.Trim(), password);
        if (email == null) return wrong;

        var (body, error) = await SendAsync(HttpMethod.Post, "token?grant_type=password", new { email, password });
        if (error != null)
        {
            if (error.Contains("not confirmed", StringComparison.OrdinalIgnoreCase))
                return "Please confirm your email first (check your inbox), then log in.";
            return error.Contains("Invalid login", StringComparison.OrdinalIgnoreCase) ? wrong : error;
        }

        await SetSessionAsync(Deserialize(body!));
        return IsLoggedIn ? null : "Could not sign in.";
    }

    /// <returns>(error, needsEmailConfirmation)</returns>
    public async Task<(string? Error, bool NeedsConfirmation)> SignUpAsync(string username, string email, string password)
    {
        username = username.Trim();
        email = email.Trim().ToLowerInvariant();
        if (await IsUsernameTakenAsync(username)) return ("That username is taken.", false);

        var (body, error) = await SendAsync(HttpMethod.Post, "signup",
            new { email, password, data = new { username } });
        if (error != null)
            return (error.Contains("already registered", StringComparison.OrdinalIgnoreCase)
                ? "That email is already registered." : error, false);

        var session = Deserialize(body!);
        if (string.IsNullOrEmpty(session?.AccessToken))
            return (null, true); // "Confirm email" is turned on in Supabase

        await SetSessionAsync(session);
        return (null, false);
    }

    private async Task<string?> LookUpLoginEmailAsync(string username, string password)
    {
        var (body, error) = await RestAsync(HttpMethod.Post, "rpc/login_email", new { p_username = username, p_password = password });
        if (error != null || string.IsNullOrWhiteSpace(body)) return null;
        return JsonSerializer.Deserialize<string?>(body);
    }

    private async Task<bool> IsUsernameTakenAsync(string username)
    {
        var safe = new string(username.Where(c => c != '*' && c != '%').ToArray());
        var (body, _) = await RestAsync(HttpMethod.Get, $"profiles?select=id&username=ilike.{Uri.EscapeDataString(safe)}&limit=1", null);
        return body != null && body.Trim() != "[]";
    }

    public async Task<bool> RefreshAsync()
    {
        if (string.IsNullOrEmpty(Session?.RefreshToken)) return false;

        var (body, error) = await SendAsync(HttpMethod.Post, "token?grant_type=refresh_token",
            new { refresh_token = Session.RefreshToken });
        if (error != null)
        {
            await ClearAsync();
            return false;
        }
        await SetSessionAsync(Deserialize(body!));
        return true;
    }

    public async Task SignOutAsync()
    {
        if (IsLoggedIn)
        {
            try { await SendAsync(HttpMethod.Post, "logout", new { }, Session!.AccessToken); }
            catch { /* already logged out on the server is fine */ }
        }
        await ClearAsync();
    }

    /// <summary>Keeps the username in auth metadata in sync with the profile.</summary>
    public async Task UpdateUsernameAsync(string username)
    {
        if (!IsLoggedIn) return;
        var (body, error) = await SendAsync(HttpMethod.Put, "user", new { data = new { username } }, Session!.AccessToken);
        if (error != null) return;

        var user = JsonSerializer.Deserialize<AuthUser>(body!, Json.Options);
        if (user != null)
        {
            Session.User = user;
            await SaveAsync();
            Changed?.Invoke();
        }
    }

    // ---------- helpers ----------

    private async Task SetSessionAsync(AuthSession? session)
    {
        if (session == null || string.IsNullOrEmpty(session.AccessToken)) return;
        if (session.ExpiresAt == 0 && session.ExpiresIn > 0)
            session.ExpiresAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + session.ExpiresIn;

        Session = session;
        await SaveAsync();
        Changed?.Invoke();
    }

    private async Task SaveAsync()
    {
        try { if (Session != null) await storage.SetAsync(StorageKey, Session); }
        catch { /* storage not available; session still works for this tab */ }
    }

    private async Task ClearAsync()
    {
        Session = null;
        try { await storage.DeleteAsync(StorageKey); } catch { }
        Changed?.Invoke();
    }

    private static AuthSession? Deserialize(string body) =>
        JsonSerializer.Deserialize<AuthSession>(body, Json.Options);

    private Task<(string? Body, string? Error)> SendAsync(HttpMethod method, string path, object body, string? bearer = null) =>
        RawAsync(method, $"{opt.Url}/auth/v1/{path}", body, bearer);

    /// <summary>Anonymous call to the database API (used before anyone is logged in).</summary>
    private Task<(string? Body, string? Error)> RestAsync(HttpMethod method, string path, object? body) =>
        RawAsync(method, $"{opt.Url}/rest/v1/{path}", body, null);

    private async Task<(string? Body, string? Error)> RawAsync(HttpMethod method, string url, object? body, string? bearer)
    {
        var http = httpFactory.CreateClient();
        using var req = new HttpRequestMessage(method, url);
        if (body != null) req.Content = JsonContent.Create(body, options: Json.Options);
        opt.ApplyHeaders(req, bearer);

        try
        {
            using var res = await http.SendAsync(req);
            var text = await res.Content.ReadAsStringAsync();
            if (res.IsSuccessStatusCode) return (text, null);
            return (null, Json.ErrorMessage(text) ?? $"Auth error ({(int)res.StatusCode}).");
        }
        catch (HttpRequestException ex)
        {
            return (null, $"Could not reach Supabase: {ex.Message}");
        }
    }
}
