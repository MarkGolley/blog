using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;

namespace MyBlog.Tests;

/// <summary>
/// Integration coverage for the self-hosted Ollama chat experiment:
/// auth gating, antiforgery, payload limits, SSE streaming, quota and rate limiting.
/// </summary>
public sealed class OllamaChatIntegrationTests : IClassFixture<TestWebApplicationFactory>
{
    private static readonly Regex AntiForgeryTokenRegexPrimary =
        new(@"name=""__RequestVerificationToken""[^>]*value=""([^""]+)""", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex AntiForgeryTokenRegexFallback =
        new(@"value=""([^""]+)""[^>]*name=""__RequestVerificationToken""", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly TestWebApplicationFactory _factory;

    public OllamaChatIntegrationTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Chat_AnonymousRequest_Returns401()
    {
        using var client = CreateClient();
        // Antiforgery still has to validate before the action's auth check runs, so fetch an
        // anonymous token from any form-bearing page first.
        var antiForgeryToken = await GetAntiForgeryTokenAsync(client, "/projects/aisle-pilot");

        using var response = await PostChatAsync(client, antiForgeryToken, "hello");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Chat_AdminRequest_StreamsSseReply()
    {
        using var client = await CreateAdminClientAsync();
        var antiForgeryToken = await GetAntiForgeryTokenAsync(client, "/ai-experiments");

        using var response = await PostChatAsync(client, antiForgeryToken, "Say hello");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.StartsWith("text/event-stream", response.Content.Headers.ContentType?.ToString() ?? string.Empty,
            StringComparison.OrdinalIgnoreCase);

        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("event: chunk", body, StringComparison.Ordinal);
        // Each streamed fragment is delivered as its own SSE event, so assert on the fragments
        // rather than the concatenated reply text.
        Assert.Contains("\"content\":\"Hello\"", body, StringComparison.Ordinal);
        Assert.Contains("\"content\":\" from\"", body, StringComparison.Ordinal);
        Assert.Contains("\"content\":\" Ollama.\"", body, StringComparison.Ordinal);
        Assert.Contains("event: done", body, StringComparison.Ordinal);
        Assert.Contains("\"promptTokens\":7", body, StringComparison.Ordinal);
        Assert.Contains("\"completionTokens\":5", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Chat_FlagDisabled_Returns404()
    {
        using var disabledFactory = _factory.WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, configBuilder) =>
                configBuilder.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["OllamaChat:EnableOllamaChat"] = "false"
                })));

        using var client = await CreateAdminClientAsync(disabledFactory);
        // With the flag off the /ai-experiments page renders no antiforgery token (the chat lab
        // section is hidden), so source the token from a page that always embeds one. The cookie
        // travels with the same client, so the POST still validates.
        var antiForgeryToken = await GetAntiForgeryTokenAsync(client, "/projects/aisle-pilot");

        using var response = await PostChatAsync(client, antiForgeryToken, "hello");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Chat_MissingAntiForgeryToken_Returns400()
    {
        using var client = await CreateAdminClientAsync();

        using var response = await client.PostAsync("/ai-experiments/chat",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["message"] = "hello"
            }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Chat_MessageTooLong_Returns413()
    {
        using var smallLimitFactory = _factory.WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, configBuilder) =>
                configBuilder.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["OllamaChat:MaxInputCharacters"] = "16"
                })));

        using var client = await CreateAdminClientAsync(smallLimitFactory);
        var antiForgeryToken = await GetAntiForgeryTokenAsync(client, "/ai-experiments");

        using var response = await PostChatAsync(client, antiForgeryToken, new string('x', 64));

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public async Task Chat_DailyQuotaExhausted_SecondRequestReturns429()
    {
        using var quotaFactory = _factory.WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, configBuilder) =>
                configBuilder.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["OllamaChat:DailyRequestQuota"] = "1"
                })));

        using var client = await CreateAdminClientAsync(quotaFactory);
        var antiForgeryToken = await GetAntiForgeryTokenAsync(client, "/ai-experiments");

        using (var first = await PostChatAsync(client, antiForgeryToken, "first"))
        {
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
            // Drain the SSE body so the request fully completes and releases its lease.
            await first.Content.ReadAsStringAsync();
        }

        using var second = await PostChatAsync(client, antiForgeryToken, "second");
        Assert.Equal((HttpStatusCode)429, second.StatusCode);

        var body = await second.Content.ReadAsStringAsync();
        Assert.Contains("quota", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Chat_RateLimitExceeded_Returns429()
    {
        using var rateLimitFactory = _factory.WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, configBuilder) =>
                configBuilder.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["OllamaChat:RateLimitPermitLimit"] = "1"
                })));

        using var client = await CreateAdminClientAsync(rateLimitFactory);
        var antiForgeryToken = await GetAntiForgeryTokenAsync(client, "/ai-experiments");

        using (var first = await PostChatAsync(client, antiForgeryToken, "first"))
        {
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
            await first.Content.ReadAsStringAsync();
        }

        using var second = await PostChatAsync(client, antiForgeryToken, "second");
        Assert.Equal((HttpStatusCode)429, second.StatusCode);
    }

    [Fact]
    public async Task Chat_UpstreamErrorLine_EmitsSseErrorEvent()
    {
        StubOllamaChatMessageHandler.Responder = _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"error\":\"model overloaded\"}\n",
                System.Text.Encoding.UTF8, "application/x-ndjson")
        };

        try
        {
            using var client = await CreateAdminClientAsync();
            var antiForgeryToken = await GetAntiForgeryTokenAsync(client, "/ai-experiments");

            using var response = await PostChatAsync(client, antiForgeryToken, "hello");

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await response.Content.ReadAsStringAsync();
            Assert.Contains("event: error", body, StringComparison.Ordinal);
            Assert.Contains("upstream_error", body, StringComparison.Ordinal);
        }
        finally
        {
            StubOllamaChatMessageHandler.Reset();
        }
    }

    [Fact]
    public async Task Index_AnonymousVisitor_HidesChatSection()
    {
        using var client = CreateClient();

        var html = await client.GetStringAsync("/ai-experiments");

        Assert.DoesNotContain("ai-experiments-ollama-chat.js", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Self-hosted model chat", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Index_AdminVisitor_SeesChatSection()
    {
        using var client = await CreateAdminClientAsync();

        var html = await client.GetStringAsync("/ai-experiments");

        Assert.Contains("Self-hosted model chat", html, StringComparison.Ordinal);
        Assert.Contains("ai-experiments-ollama-chat.js", html, StringComparison.Ordinal);
        Assert.Contains("lab-ollama-send", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Chat_OversizedChunkedForm_IsRejectedBeforeAntiforgery()
    {
        using var client = await CreateAdminClientAsync();
        using var body = new StreamContent(new NonSeekableBody(new byte[20000]));
        body.Headers.ContentType = new("application/x-www-form-urlencoded");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/ai-experiments/chat") { Content = body };
        request.Headers.TransferEncodingChunked = true;
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    private sealed class NonSeekableBody(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public async Task Login_MissingPassword_CannotIssueAdminCookie(string configuredPassword)
    {
        using var factory = _factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, config) =>
            config.AddInMemoryCollection(new Dictionary<string, string?> { ["ADMIN_PASSWORD"] = configuredPassword })));
        using var client = factory.CreateClient();
        using var login = await client.PostAsync("/Admin/Login", new FormUrlEncodedContent(
            new Dictionary<string, string> { ["username"] = "admin", ["password"] = "password" }));
        Assert.DoesNotContain("lab-ollama-send", await client.GetStringAsync("/ai-experiments"));
    }

    [Fact]
    public async Task Chat_RefreshesOnceAfter401_AndYieldsContentlessTerminalEvent()
    {
        var calls = 0;
        StubOllamaChatMessageHandler.Responder = req =>
        {
            Assert.Equal("Bearer", req.Headers.Authorization?.Scheme);
            Assert.Equal($"stub-ollama-id-token-{calls}", req.Headers.Authorization?.Parameter);
            Assert.Equal("https://ollama-stub.invalid/api/chat", req.RequestUri?.AbsoluteUri);
            return ++calls == 1 ? new HttpResponseMessage(HttpStatusCode.Unauthorized) :
                new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(
                    """{"done":true,"prompt_eval_count":3,"eval_count":2}""") };
        };
        try
        {
            using var client = await CreateAdminClientAsync();
            var token = await GetAntiForgeryTokenAsync(client, "/ai-experiments");
            using var response = await PostChatAsync(client, token, "hello");
            Assert.Contains("event: done", await response.Content.ReadAsStringAsync());
            Assert.Equal(2, calls);
        }
        finally { StubOllamaChatMessageHandler.Reset(); }
    }

    private HttpClient CreateClient()
    {
        return _factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });
    }

    private async Task<HttpClient> CreateAdminClientAsync(
        Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program>? factory = null)
    {
        factory ??= _factory;
        var client = factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

        // AdminController.Login falls back to these defaults when the environment variables
        // are unset; mirror the same resolution so the tests work in any environment.
        var username = Environment.GetEnvironmentVariable("ADMIN_USERNAME") ?? "admin";
        var password = Environment.GetEnvironmentVariable("ADMIN_PASSWORD") ?? "password";

        using var loginResponse = await client.PostAsync("/Admin/Login",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["username"] = username,
                ["password"] = password
            }));

        Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);
        return client;
    }

    private static async Task<string> GetAntiForgeryTokenAsync(HttpClient client, string path)
    {
        var html = await client.GetStringAsync(path);
        var match = AntiForgeryTokenRegexPrimary.Match(html);
        if (!match.Success)
        {
            match = AntiForgeryTokenRegexFallback.Match(html);
        }

        Assert.True(match.Success, $"Anti-forgery token was not found in response for '{path}'.");
        return match.Groups[1].Value;
    }

    private static async Task<HttpResponseMessage> PostChatAsync(
        HttpClient client,
        string antiForgeryToken,
        string message)
    {
        client.DefaultRequestHeaders.Remove("X-Requested-With");
        client.DefaultRequestHeaders.Add("X-Requested-With", "XMLHttpRequest");

        return await client.PostAsync("/ai-experiments/chat",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["message"] = message,
                ["__RequestVerificationToken"] = antiForgeryToken
            }));
    }
}
