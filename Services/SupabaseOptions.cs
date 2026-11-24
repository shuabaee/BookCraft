using System.Net.Http.Headers;

namespace BookCraft.Services;

public record SupabaseOptions(string Url, string AnonKey)
{
    // New-style keys (sb_publishable_...) are not JWTs, so they only go in the apikey header.
    private bool IsNewStyleKey => AnonKey.StartsWith("sb_");

    public void ApplyHeaders(HttpRequestMessage req, string? accessToken)
    {
        req.Headers.Add("apikey", AnonKey);
        var bearer = accessToken ?? (IsNewStyleKey ? null : AnonKey);
        if (bearer != null)
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
    }
}
