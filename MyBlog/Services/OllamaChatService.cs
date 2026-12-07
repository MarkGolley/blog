using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace MyBlog.Services;

/// <summary>
/// One decoded line from the Ollama streaming NDJSON response.
/// </summary>
/// <param name="Content">Incremental assistant text for this chunk, when present.</param>
/// <param name="IsFinal">True for the terminal chunk (Ollama "done" line or error).</param>
/// <param name="Usage">Token usage reported by Ollama on the final chunk.</param>
/// <param name="ErrorMessage">Upstream error text, when the response carried an error.</param>
public sealed record OllamaChatStreamChunk(
    string? Content,
    bool IsFinal,
    OllamaChatTokenUsage? Usage,
    string? ErrorMessage);

/// <summary>
/// Token usage reported by Ollama on the final streamed chunk.
/// </summary>
public sealed record OllamaChatTokenUsage(int PromptTokens, int CompletionTokens);

/// <summary>
/// Streams chat completions from the privately hosted Qwen4 Ollama endpoint on Cloud Run.
/// </summary>
/// <remarks>
/// Flow per request: <see cref="AcquireAccessAsync"/> reserves the global concurrency lease and
/// daily quota (must happen before any SSE bytes are written so rejections are plain HTTP
/// errors), then <see cref="StreamChatAsync"/> posts to Ollama's /api/chat with
/// stream=true and yields decoded NDJSON chunks. Callers must invoke
/// <see cref="ReleaseAccessAsync"/> in a finally block. Cancellation is cooperative: the
/// request-scoped token (wired to HttpContext.RequestAborted plus the end-to-end timeout)
/// aborts the upstream HTTP stream when the client disconnects.
/// </remarks>
public sealed class OllamaChatService
{
    private const string ProviderName = "ollama";
    private const string OperationName = "chat";

    private readonly HttpClient _client;
    private readonly OllamaChatServiceSettings _settings;
    private readonly IOllamaChatIdentityTokenProvider _tokenProvider;
    private readonly OllamaChatQuotaStore _quotaStore;
    private readonly ILogger<OllamaChatService> _logger;

    /// <summary>
    /// Lease owner id for the current logical request; null until access is acquired.
    /// One OllamaChatService instance is resolved per HTTP request (typed client is transient),
    /// so this instance field is request-scoped state.
    /// </summary>
    private string? _leaseOwnerId;

    public OllamaChatService(
        HttpClient client,
        OllamaChatServiceSettings settings,
        IOllamaChatIdentityTokenProvider tokenProvider,
        OllamaChatQuotaStore quotaStore,
        ILogger<OllamaChatService> logger)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _tokenProvider = tokenProvider ?? throw new ArgumentNullException(nameof(tokenProvider));
        _quotaStore = quotaStore ?? throw new ArgumentNullException(nameof(quotaStore));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Settings snapshot used by this request (controller reads limits off this).
    /// </summary>
    public OllamaChatServiceSettings Settings => _settings;

    /// <summary>
    /// True when the feature is enabled and configured; the controller maps a false value to 404.
    /// </summary>
    public bool IsAvailable => _settings.IsUsable;

    /// <summary>
    /// Validates free-form input against the configured maximum length.
    /// </summary>
    public bool IsInputValid(string? input) =>
        input is { Length: > 0 } && input.Length <= _settings.MaxInputCharacters;

    /// <summary>
    /// Reserves the concurrency lease and daily quota. Must be called before the response
    /// starts so rejections surface as plain HTTP status codes, not SSE error events.
    /// </summary>
    public async Task<OllamaChatAccessResult> AcquireAccessAsync(CancellationToken cancellationToken)
    {
        var (access, leaseOwnerId) = await _quotaStore.TryAcquireAsync(cancellationToken)
            .ConfigureAwait(false);

        if (access == OllamaChatAccessResult.Success)
        {
            _leaseOwnerId = leaseOwnerId;
        }

        return access;
    }

    /// <summary>
    /// Releases the concurrency lease reserved by <see cref="AcquireAccessAsync"/>.
    /// Idempotent; safe to call from a finally block. Daily quota is never refunded.
    /// </summary>
    public async Task ReleaseAccessAsync(CancellationToken cancellationToken)
    {
        var leaseOwnerId = _leaseOwnerId;
        _leaseOwnerId = null;

        if (leaseOwnerId is not null)
        {
            await _quotaStore.ReleaseLeaseAsync(leaseOwnerId, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Streams assistant reply chunks from Ollama. Throws when access was not acquired, when the
    /// upstream call fails, or when cancellation is requested; telemetry is recorded either way.
    /// </summary>
    public async IAsyncEnumerable<OllamaChatStreamChunk> StreamChatAsync(
        string userMessage,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (_leaseOwnerId is null)
        {
            throw new InvalidOperationException(
                "Ollama chat access was not acquired; call AcquireAccessAsync before streaming.");
        }

        using var activity = MyBlogTelemetry.StartActivity("ai.ollama.chat", ActivityKind.Client);
        activity?.SetTag("ai.model", _settings.Model);

        var stopwatch = Stopwatch.StartNew();
        bool success = false;
        int? promptTokens = null;
        int? completionTokens = null;
        string? errorType = null;

        try
        {
            using var response = await SendChatRequestAsync(userMessage, cancellationToken)
                .ConfigureAwait(false);

            await using var responseStream = await response.Content
                .ReadAsStreamAsync(cancellationToken)
                .ConfigureAwait(false);
            using var reader = new StreamReader(responseStream, Encoding.UTF8);

            while (!cancellationToken.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (line is null)
                {
                    break; // upstream ended the stream
                }

                if (line.Trim().Length == 0)
                {
                    continue;
                }

                OllamaChatStreamChunk? chunk;
                try
                {
                    chunk = DecodeChunk(line);
                }
                catch (JsonException ex)
                {
                    _logger.LogWarning(ex, "Skipping malformed Ollama NDJSON line.");
                    continue;
                }

                if (chunk.ErrorMessage is not null)
                {
                    errorType = "upstream_error";
                    yield return chunk;
                    yield break;
                }

                if (chunk.Content is not null || chunk.IsFinal)
                {
                    yield return chunk;
                }

                if (chunk.IsFinal)
                {
                    if (chunk.Usage is { } usage)
                    {
                        promptTokens = usage.PromptTokens;
                        completionTokens = usage.CompletionTokens;
                    }

                    success = true;
                    yield break;
                }
            }

            if (!success)
            {
                // Stream ended without a done line (e.g. cancellation observed first).
                errorType = cancellationToken.IsCancellationRequested ? "cancelled" : "truncated_stream";
            }
        }
        finally
        {
            // C# forbids yield inside a try block with catch clauses, so exception-driven
            // classification happens here from observable state instead.
            if (!success && errorType is null)
            {
                errorType = cancellationToken.IsCancellationRequested ? "cancelled"
                    : "stream_failure";
            }

            stopwatch.Stop();
            activity?.SetTag("ai.success", success);
            MyBlogTelemetry.RecordAiRequest(
                ProviderName,
                OperationName,
                _settings.Model,
                stopwatch.Elapsed,
                success,
                promptTokens,
                completionTokens,
                estimatedCostUsd: null,
                errorType);
        }
    }

    private async Task<HttpResponseMessage> SendChatRequestAsync(
        string userMessage,
        CancellationToken cancellationToken)
    {
        var token = await _tokenProvider.GetTokenAsync(cancellationToken).ConfigureAwait(false);
        var response = await SendAsync(token, userMessage, cancellationToken).ConfigureAwait(false);

        if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
        {
            // Cached token was rejected (revoked/expired early): drop it and retry once.
            response.Dispose();
            _tokenProvider.InvalidateCachedToken();
            _logger.LogInformation("Ollama endpoint returned 401; refreshed identity token and retrying once.");

            token = await _tokenProvider.GetTokenAsync(cancellationToken).ConfigureAwait(false);
            response = await SendAsync(token, userMessage, cancellationToken).ConfigureAwait(false);
        }

        if (!response.IsSuccessStatusCode)
        {
            using (response) response.EnsureSuccessStatusCode();
        }
        return response;
    }

    private async Task<HttpResponseMessage> SendAsync(
        string bearerToken,
        string userMessage,
        CancellationToken cancellationToken)
    {
        var payload = new
        {
            model = _settings.Model,
            messages = new[]
            {
                new { role = "user", content = userMessage }
            },
            stream = true,
            options = new
            {
                num_predict = _settings.MaxOutputTokens
            }
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"{_settings.Audience}/api/chat"))
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", bearerToken);

        return await _client
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Decodes one Ollama NDJSON line: {"message":{"content":"..."},"done":false,...}
    /// or an error line: {"error":"..."}.
    /// </summary>
    internal static OllamaChatStreamChunk DecodeChunk(string jsonLine)
    {
        using var doc = JsonDocument.Parse(jsonLine);
        var root = doc.RootElement;

        if (root.TryGetProperty("error", out var errorProp) &&
            errorProp.ValueKind == JsonValueKind.String)
        {
            return new OllamaChatStreamChunk(null, true, null, errorProp.GetString());
        }

        var content = default(string);
        if (root.TryGetProperty("message", out var messageProp) &&
            messageProp.ValueKind == JsonValueKind.Object &&
            messageProp.TryGetProperty("content", out var contentProp) &&
            contentProp.ValueKind == JsonValueKind.String)
        {
            content = contentProp.GetString();
        }

        OllamaChatTokenUsage? usage = null;
        var isFinal = root.TryGetProperty("done", out var doneProp) &&
                      doneProp.ValueKind == JsonValueKind.True;
        if (isFinal &&
            root.TryGetProperty("prompt_eval_count", out var promptProp) &&
            root.TryGetProperty("eval_count", out var evalProp) &&
            promptProp.ValueKind == JsonValueKind.Number &&
            evalProp.ValueKind == JsonValueKind.Number)
        {
            usage = new OllamaChatTokenUsage(promptProp.GetInt32(), evalProp.GetInt32());
        }

        return new OllamaChatStreamChunk(content, isFinal, usage, null);
    }
}
