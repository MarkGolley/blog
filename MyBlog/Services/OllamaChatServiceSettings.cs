using Microsoft.Extensions.Configuration;

namespace MyBlog.Services;

/// <summary>
/// Typed view over the "OllamaChat" configuration section. Settings are read once at
/// construction time and can be overridden with OllamaChat__* environment variables
/// (standard .NET configuration binding), e.g. OllamaChat__EnableOllamaChat=true.
/// </summary>
public sealed class OllamaChatServiceSettings
{
    public const string SectionName = "OllamaChat";

    public static readonly OllamaChatServiceSettings Disabled = new()
    {
        EnableOllamaChat = false,
        Endpoint = string.Empty,
        Model = "qwen4:35b-a3b-q4_K_M",
        TimeoutSeconds = 600,
        MaxInputCharacters = 4000,
        MaxOutputTokens = 512,
        MaxRequestBodyBytes = 16384,
        DailyRequestQuota = 10,
        RateLimitPermitLimit = 20,
        RateLimitWindowMinutes = 60
    };

    public bool EnableOllamaChat { get; init; }

    public string Endpoint { get; init; } = string.Empty;

    public string Model { get; init; } = "qwen4:35b-a3b-q4_K_M";

    public int TimeoutSeconds { get; init; } = 600;

    public int MaxInputCharacters { get; init; } = 4000;

    public int MaxOutputTokens { get; init; } = 512;

    public long MaxRequestBodyBytes { get; init; } = 16384;

    public int DailyRequestQuota { get; init; } = 10;

    public int RateLimitPermitLimit { get; init; } = 20;

    public int RateLimitWindowMinutes { get; init; } = 60;

    /// <summary>
    /// Endpoint URL without a trailing slash. Used both as the request base URL and as
    /// the OIDC audience (Cloud Run services authenticate ID tokens issued for their URL).
    /// </summary>
    public string Audience => Endpoint.TrimEnd('/');

    public static OllamaChatServiceSettings FromConfiguration(IConfiguration configuration)
    {
        if (configuration is null)
        {
            return Disabled;
        }

        return new OllamaChatServiceSettings
        {
            EnableOllamaChat = configuration.GetValue($"{SectionName}:EnableOllamaChat", false),
            Endpoint = configuration[$"{SectionName}:Endpoint"] ?? string.Empty,
            Model = configuration[$"{SectionName}:Model"] ?? "qwen4:35b-a3b-q4_K_M",
            TimeoutSeconds = Math.Max(1, configuration.GetValue($"{SectionName}:TimeoutSeconds", 600)),
            MaxInputCharacters = Math.Max(1, configuration.GetValue($"{SectionName}:MaxInputCharacters", 4000)),
            MaxOutputTokens = Math.Max(1, configuration.GetValue($"{SectionName}:MaxOutputTokens", 512)),
            MaxRequestBodyBytes = Math.Max(1024, configuration.GetValue<long?>($"{SectionName}:MaxRequestBodyBytes") ?? 16384),
            DailyRequestQuota = Math.Max(1, configuration.GetValue($"{SectionName}:DailyRequestQuota", 10)),
            RateLimitPermitLimit = Math.Max(1, configuration.GetValue($"{SectionName}:RateLimitPermitLimit", 20)),
            RateLimitWindowMinutes = Math.Max(1, configuration.GetValue($"{SectionName}:RateLimitWindowMinutes", 60))
        };
    }

    /// <summary>
    /// True when the feature is enabled and the endpoint is usable. Requests are rejected
    /// with 404 unless both hold so a misconfiguration never starts an SSE stream.
    /// </summary>
    public bool IsUsable =>
        EnableOllamaChat &&
        Uri.TryCreate(Audience, UriKind.Absolute, out var uri) &&
        uri.Scheme == Uri.UriSchemeHttps && uri.AbsolutePath == "/" &&
        uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0;
}
