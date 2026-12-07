using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using MyBlog.Controllers;
using MyBlog.Services;

namespace MyBlog.Tests;

public sealed class OllamaChatSafetyTests
{
    [Theory]
    [InlineData("http://inference.invalid")]
    [InlineData("https://inference.invalid/path")]
    public void InvalidAudienceDisablesChat(string endpoint) =>
        Assert.False(new OllamaChatServiceSettings { EnableOllamaChat = true, Endpoint = endpoint }.IsUsable);

    [Fact]
    public async Task IdentityToken_UsesServiceAudienceAndRefreshesNearExpiry()
    {
        var calls = 0;
        var provider = new OllamaChatIdentityTokenProvider(new() { Endpoint = "https://service.invalid/" },
            NullLogger<OllamaChatIdentityTokenProvider>.Instance, (audience, ct) =>
            {
                Assert.Equal("https://service.invalid", audience);
                var expiry = DateTimeOffset.UtcNow.AddSeconds(++calls == 1 ? 10 : 600).ToUnixTimeSeconds();
                var payload = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{{\"exp\":{expiry}}}")).TrimEnd('=');
                return Task.FromResult($"header.{payload}.signature");
            });
        await provider.GetTokenAsync(default);
        await provider.GetTokenAsync(default);
        await provider.GetTokenAsync(default);
        Assert.Equal(2, calls);
        provider.InvalidateCachedToken();
        await provider.GetTokenAsync(default);
        Assert.Equal(3, calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SlowDownstream_DeadlineOrDisconnectReleasesLease(bool disconnect)
    {
        var settings = new OllamaChatServiceSettings { EnableOllamaChat = true,
            Endpoint = "https://stub.invalid", TimeoutSeconds = disconnect ? 60 : 1 };
        var store = new OllamaChatQuotaStore(settings, NullLogger<OllamaChatQuotaStore>.Instance, allowInMemory: true);
        var sink = new StalledOutput();
        using var client = new HttpClient(new SuccessHandler());
        var controller = Controller(settings, store, client);
        controller.Response.Body = sink;
        using var abort = new CancellationTokenSource();
        var chat = controller.Chat(abort.Token);
        await sink.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        if (disconnect) abort.Cancel();
        await chat.WaitAsync(TimeSpan.FromSeconds(4));
        Assert.Equal(OllamaChatAccessResult.Success, (await store.TryAcquireAsync(default)).Access);
    }

    [Fact]
    public async Task UnconfiguredStoreReturns503AndNonAdminReturns403()
    {
        var settings = new OllamaChatServiceSettings { EnableOllamaChat = true, Endpoint = "https://stub.invalid" };
        var store = new OllamaChatQuotaStore(settings, NullLogger<OllamaChatQuotaStore>.Instance);
        using var client = new HttpClient(new SuccessHandler());
        var controller = Controller(settings, store, client);
        await controller.Chat(default);
        Assert.Equal(503, controller.Response.StatusCode);
        controller.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity([], "test"));
        await controller.Chat(default);
        Assert.Equal(403, controller.Response.StatusCode);
    }

    private static AIExperimentsController Controller(OllamaChatServiceSettings settings, OllamaChatQuotaStore store, HttpClient http)
    {
        var service = new OllamaChatService(http, settings, new StubOllamaChatIdentityTokenProvider(),
            store, NullLogger<OllamaChatService>.Instance);
        var context = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.Role, "Admin")], "test")) };
        context.Request.ContentType = "application/x-www-form-urlencoded";
        context.Request.Body = new MemoryStream("message=hello"u8.ToArray());
        return new AIExperimentsController(settings, service, NullLogger<AIExperimentsController>.Instance)
            { ControllerContext = new ControllerContext { HttpContext = context } };
    }

    [Fact]
    public async Task DisconnectAfterFirstChunk_CancelsPendingUpstreamReadAndDisposesStream()
    {
        var settings = new OllamaChatServiceSettings { EnableOllamaChat = true, Endpoint = "https://stub.invalid" };
        var store = new OllamaChatQuotaStore(settings, NullLogger<OllamaChatQuotaStore>.Instance, allowInMemory: true);
        var upstream = new PendingRead();
        using var client = new HttpClient(new PendingResponse(upstream));
        var controller = Controller(settings, store, client);
        using var output = new MemoryStream();
        controller.Response.Body = output;
        using var abort = new CancellationTokenSource();
        var chat = controller.Chat(abort.Token);
        await upstream.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Contains("event: chunk", Encoding.UTF8.GetString(output.ToArray()));
        abort.Cancel();
        await chat.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.False(upstream.CanRead);
        Assert.Equal(OllamaChatAccessResult.Success, (await store.TryAcquireAsync(default)).Access);
    }

    private sealed class PendingResponse(Stream stream) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StreamContent(stream) });
    }

    private sealed class PendingRead() : MemoryStream("{\"message\":{\"content\":\"first\"}}\n"u8.ToArray())
    {
        public TaskCompletionSource Waiting { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Position < Length) return await base.ReadAsync(buffer, cancellationToken);
            Waiting.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }
    }

    private sealed class SuccessHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                { Content = new StringContent("""{"message":{"content":"hello"},"done":true}""") });
    }

    private sealed class StalledOutput : MemoryStream
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            return Task.Delay(Timeout.Infinite, cancellationToken);
        }
    }
}
