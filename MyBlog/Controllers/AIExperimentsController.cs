using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using MyBlog.Services;

namespace MyBlog.Controllers;

[Route("ai-experiments")]
public class AIExperimentsController : Controller
{
    private readonly OllamaChatServiceSettings _ollamaSettings;
    private readonly OllamaChatService _ollamaChatService;
    private readonly ILogger<AIExperimentsController> _logger;

    public AIExperimentsController(
        OllamaChatServiceSettings ollamaSettings,
        OllamaChatService ollamaChatService,
        ILogger<AIExperimentsController> logger)
    {
        _ollamaSettings = ollamaSettings;
        _ollamaChatService = ollamaChatService;
        _logger = logger;
    }

    [HttpGet("")]
    public IActionResult Index()
    {
        ViewBag.OllamaChatEnabled = _ollamaSettings.IsUsable;
        ViewBag.OllamaChatMaxInputCharacters = _ollamaSettings.MaxInputCharacters;
        return View();
    }

    /// <summary>
    /// Streams an assistant reply from the privately hosted Qwen4 Ollama endpoint as SSE.
    /// All rejectable conditions (flag off, auth, body size, quota, rate limit) are answered
    /// with plain HTTP status codes before any SSE byte is written.
    /// </summary>
    [HttpPost("chat")]
    [EnableRateLimiting("ollama-chat")]
    [TypeFilter(typeof(OllamaChatBodyLimitFilter), Order = int.MinValue)]
    [ValidateAntiForgeryToken]
    public async Task Chat(CancellationToken cancellationToken)
    {
        if (!_ollamaSettings.IsUsable)
        {
            Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        if (User.Identity?.IsAuthenticated != true)
        {
            Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        if (!User.IsInRole("Admin"))
        {
            Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        if (Request.ContentLength > _ollamaSettings.MaxRequestBodyBytes)
        {
            Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            return;
        }

        string message;
        try
        {
            var form = await Request.ReadFormAsync(cancellationToken);
            message = (form["message"].ToString() ?? string.Empty).Trim();
        }
        catch (InvalidOperationException)
        {
            // Not a form content type (or body unreadable) — nothing we can stream.
            Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        if (message.Length == 0 ||
            message.Length > _ollamaSettings.MaxInputCharacters ||
            Encoding.UTF8.GetByteCount(message) > _ollamaSettings.MaxRequestBodyBytes)
        {
            Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            return;
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(_ollamaSettings.TimeoutSeconds));
        cancellationToken = deadline.Token;
        OllamaChatAccessResult access;
        try
        {
            access = await _ollamaChatService.AcquireAccessAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (!HttpContext.RequestAborted.IsCancellationRequested)
        {
            Response.StatusCode = StatusCodes.Status504GatewayTimeout;
            return;
        }
        if (access == OllamaChatAccessResult.StoreUnavailable)
        {
            Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return;
        }

        if (access == OllamaChatAccessResult.QuotaExceeded)
        {
            Response.StatusCode = StatusCodes.Status429TooManyRequests;
            await Response.WriteAsync("Daily Ollama chat quota exceeded.", cancellationToken);
            return;
        }

        if (access == OllamaChatAccessResult.ServerBusy)
        {
            Response.StatusCode = StatusCodes.Status429TooManyRequests;
            await Response.WriteAsync("Another Ollama chat request is already running.", cancellationToken);
            return;
        }

        try
        {
            Response.StatusCode = StatusCodes.Status200OK;
            Response.ContentType = "text/event-stream";
            Response.Headers.CacheControl = "no-cache";

            await foreach (var chunk in _ollamaChatService.StreamChatAsync(message, cancellationToken))
            {
                if (chunk.ErrorMessage is not null)
                {
                    await WriteSseEventAsync("error", new { error = "upstream_error" }, cancellationToken);
                    break;
                }

                if (chunk.Content is not null)
                {
                    await WriteSseEventAsync("chunk", new { content = chunk.Content }, cancellationToken);
                }

                if (chunk.IsFinal)
                {
                    await WriteSseEventAsync("done", new
                    {
                        promptTokens = chunk.Usage?.PromptTokens,
                        completionTokens = chunk.Usage?.CompletionTokens
                    }, cancellationToken);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Client disconnect or end-to-end timeout: the stream simply ends. No SSE trailer can
            // be guaranteed once the peer is gone; telemetry inside the service already recorded it.
            _logger.LogInformation("Ollama chat stream ended via cancellation (client abort or timeout).");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Ollama chat streaming failed after the response started.");
            try
            {
                await WriteSseEventAsync("error", new { error = "stream_failed" }, cancellationToken);
            }
            catch (Exception writeEx)
            {
                _logger.LogDebug(writeEx, "Could not deliver SSE error event to a disconnected client.");
            }
        }
        finally
        {
            // Cleanup has an independent, bounded deadline after disconnect.
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await _ollamaChatService.ReleaseAccessAsync(cleanup.Token);
        }
    }

    private async Task WriteSseEventAsync(string eventName, object payload, CancellationToken cancellationToken)
    {
        // JSON serialization keeps the payload on a single line (newlines inside content are
        // escaped), which is required for the SSE "data:" framing.
        await Response.WriteAsync($"event: {eventName}\ndata: {JsonSerializer.Serialize(payload)}\n\n", cancellationToken);
        await Response.Body.FlushAsync(cancellationToken);
    }
}
