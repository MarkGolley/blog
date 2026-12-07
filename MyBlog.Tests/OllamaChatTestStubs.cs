using System.Net;
using System.Text;
using MyBlog.Services;

namespace MyBlog.Tests;

/// <summary>
/// Deterministic OIDC identity-token stub so Ollama chat integration tests never touch
/// Application Default Credentials.
/// </summary>
internal sealed class StubOllamaChatIdentityTokenProvider : IOllamaChatIdentityTokenProvider
{
    public int InvalidateCount { get; private set; }

    public Task<string> GetTokenAsync(CancellationToken cancellationToken) =>
        Task.FromResult($"stub-ollama-id-token-{InvalidateCount}");

    public void InvalidateCachedToken() => InvalidateCount++;
}

/// <summary>
/// Configurable stub for the Ollama /api/chat endpoint used by integration tests.
/// Default behaviour: a realistic four-line NDJSON streaming response with a final
/// done line carrying token usage. Tests can set <see cref="Responder"/> to simulate
/// errors, truncation, or 401s, and must call <see cref="Reset"/> when done.
/// </summary>
internal sealed class StubOllamaChatMessageHandler : HttpMessageHandler
{
    private static readonly object Gate = new();

    private static Func<HttpRequestMessage, HttpResponseMessage>? _responder;
    private static int _requestCount;

    /// <summary>
    /// Optional custom responder. When null the default NDJSON success stream is returned.
    /// </summary>
    public static Func<HttpRequestMessage, HttpResponseMessage>? Responder
    {
        get { lock (Gate) { return _responder; } }
        set { lock (Gate) { _responder = value; } }
    }

    public static int RequestCount
    {
        get { lock (Gate) { return _requestCount; } }
    }

    public static void Reset()
    {
        lock (Gate)
        {
            _responder = null;
            _requestCount = 0;
        }
    }

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        HttpResponseMessage response;
        lock (Gate)
        {
            _requestCount++;
            response = _responder?.Invoke(request) ?? DefaultSuccessResponse();
        }

        return Task.FromResult(response);
    }

    private static HttpResponseMessage DefaultSuccessResponse()
    {
        // Mirrors Ollama's NDJSON streaming shape: content chunks followed by a done line
        // that carries prompt_eval_count / eval_count usage.
        var payload = string.Join("\n",
            """{"model":"qwen4:35b-a3b-q4_K_M","message":{"role":"assistant","content":"Hello"},"done":false}""",
            """{"model":"qwen4:35b-a3b-q4_K_M","message":{"role":"assistant","content":" from"},"done":false}""",
            """{"model":"qwen4:35b-a3b-q4_K_M","message":{"role":"assistant","content":" Ollama."},"done":false}""",
            """{"model":"qwen4:35b-a3b-q4_K_M","message":{"role":"assistant","content":""},"done":true,"prompt_eval_count":7,"eval_count":5}""")
            + "\n";

        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/x-ndjson")
        };
    }
}
