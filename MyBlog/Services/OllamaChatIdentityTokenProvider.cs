using System.Text.Json;

namespace MyBlog.Services;

/// <summary>
/// Abstraction over OIDC identity-token acquisition so the streaming service can be tested
/// without Application Default Credentials.
/// </summary>
public interface IOllamaChatIdentityTokenProvider
{
    Task<string> GetTokenAsync(CancellationToken cancellationToken);

    void InvalidateCachedToken();
}

/// <summary>
/// Fetches and caches audience-specific OIDC ID tokens used to authenticate requests to the
/// privately hosted Ollama endpoint on Cloud Run. The audience is the Cloud Run service URL,
/// which is what Cloud Run services expect when verifying identity tokens.
/// </summary>
/// <remarks>
/// <see cref="Google.Apis.Auth.OAuth2.OidcToken"/> does not publicly expose its expiry, so the
/// cache expiry is derived from the token's own JWT "exp" claim. Tokens are refreshed lazily
/// shortly before expiry, and <see cref="InvalidateCachedToken"/> supports refresh-after-401.
/// </remarks>
public sealed class OllamaChatIdentityTokenProvider : IOllamaChatIdentityTokenProvider
{
    /// <summary>
    /// Refresh the token this long before it actually expires so a request never races the
    /// expiry boundary.
    /// </summary>
    private static readonly TimeSpan ExpirySafetyWindow = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Conservative cache lifetime used only when the JWT cannot be decoded (e.g. unexpected
    /// format). Over-refreshing is harmless; under-refreshing would cause 401s.
    /// </summary>
    private static readonly TimeSpan FallbackTokenLifetime = TimeSpan.FromMinutes(10);

    private readonly OllamaChatServiceSettings _settings;
    private readonly ILogger<OllamaChatIdentityTokenProvider> _logger;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);

    private readonly Func<string, CancellationToken, Task<string>> _fetch;
    private string? _cachedToken;
    private DateTimeOffset _cachedTokenExpiryUtc;

    public OllamaChatIdentityTokenProvider(
        OllamaChatServiceSettings settings,
        ILogger<OllamaChatIdentityTokenProvider> logger) : this(settings, logger, FetchAsync) { }

    internal OllamaChatIdentityTokenProvider(OllamaChatServiceSettings settings,
        ILogger<OllamaChatIdentityTokenProvider> logger, Func<string, CancellationToken, Task<string>> fetch)
    {
        _fetch = fetch;
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Returns a cached ID token for the configured audience, fetching (or refreshing) one
    /// when absent or close to expiry.
    /// </summary>
    public async Task<string> GetTokenAsync(CancellationToken cancellationToken)
    {
        await _refreshGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var cached = _cachedToken;
            if (cached is not null && IsTokenFresh())
            {
                return cached;
            }

            var token = await _fetch(_settings.Audience, cancellationToken);

            _cachedToken = token;
            _cachedTokenExpiryUtc = DecodeTokenExpiryUtc(token) ?? DateTimeOffset.UtcNow.Add(FallbackTokenLifetime);

            _logger.LogDebug(
                "Fetched OIDC identity token for Ollama audience {Audience}, expiry {Expiry}.",
                _settings.Audience,
                _cachedTokenExpiryUtc);

            return token;
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    /// <summary>
    /// Drops the cached token so the next request fetches a fresh one (used after a 401).
    /// </summary>
    public void InvalidateCachedToken()
    {
        Interlocked.Exchange(ref _cachedToken, null);
    }

    private static async Task<string> FetchAsync(string audience, CancellationToken token)
    {
        var credential = await Google.Apis.Auth.OAuth2.GoogleCredential.GetApplicationDefaultAsync(token);
        var options = Google.Apis.Auth.OAuth2.OidcTokenOptions.FromTargetAudience(audience);
        var oidc = await credential.GetOidcTokenAsync(options, token);
        return await oidc.GetAccessTokenAsync(token);
    }

    private bool IsTokenFresh() =>
        DateTimeOffset.UtcNow < _cachedTokenExpiryUtc - ExpirySafetyWindow;

    /// <summary>
    /// Extracts the "exp" claim from a JWT access/ID token, returning UTC expiry or null when
    /// the token cannot be decoded.
    /// </summary>
    private DateTimeOffset? DecodeTokenExpiryUtc(string token)
    {
        try
        {
            var parts = token.Split('.');
            if (parts.Length < 2)
            {
                return null;
            }

            var payload = parts[1].Replace('-', '+').Replace('_', '/');
            switch (payload.Length % 4)
            {
                case 2: payload += "=="; break;
                case 3: payload += "="; break;
            }

            using var doc = JsonDocument.Parse(Convert.FromBase64String(payload));
            if (doc.RootElement.TryGetProperty("exp", out var exp) &&
                exp.ValueKind == JsonValueKind.Number &&
                exp.TryGetInt64(out var seconds))
            {
                return DateTimeOffset.FromUnixTimeSeconds(seconds);
            }
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or JsonException)
        {
            _logger.LogDebug(ex, "Could not decode OIDC token expiry; using fallback cache lifetime.");
        }

        return null;
    }
}
