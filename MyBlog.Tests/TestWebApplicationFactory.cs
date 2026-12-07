using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MyBlog.Services;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace MyBlog.Tests;

public sealed class TestWebApplicationFactory : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        var allowLiveOpenAi = string.Equals(
            Environment.GetEnvironmentVariable("MYBLOG_TESTS_USE_LIVE_OPENAI"),
            "true",
            StringComparison.OrdinalIgnoreCase);
        var apiKey = Environment.GetEnvironmentVariable("OPENAI_API_KEY");
        var resolvedOpenAiKey = allowLiveOpenAi && !string.IsNullOrWhiteSpace(apiKey)
            ? apiKey
            : "integration-openai-key";

        builder.ConfigureAppConfiguration((_, configBuilder) =>
        {
            configBuilder.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Subscriptions:NotifyAdminKey"] = "integration-notify-key",
                ["DailyCapsule:EnableAiGeneration"] = "false",
                ["DailyCapsule:WarmupAdminKey"] = "integration-daily-capsule-key",
                ["AislePilot:EnableAiGeneration"] = "false",
                ["AislePilot:AllowTemplateFallback"] = "true",
                ["AislePilot:WarmupAdminKey"] = "integration-aislepilot-key",
                ["Observability:EnableOtlp"] = "false",
                ["Observability:LocalRunLogs:Enabled"] = "false",
                ["ADMIN_USERNAME"] = Environment.GetEnvironmentVariable("ADMIN_USERNAME") ?? "admin",
                ["ADMIN_PASSWORD"] = Environment.GetEnvironmentVariable("ADMIN_PASSWORD") ?? "password",
                ["OPENAI_API_KEY"] = resolvedOpenAiKey,
                // Ollama chat is enabled with a stub endpoint so integration tests can exercise
                // the SSE pipeline without any real inference or credentials. Tests that need a
                // different configuration (flag off, tiny quota) use WithWebHostBuilder overrides.
                ["OllamaChat:EnableOllamaChat"] = "true",
                ["OllamaChat:Endpoint"] = "https://ollama-stub.invalid",
                ["Firestore:ProjectId"] = string.Empty
            });
        });

        builder.ConfigureServices(services =>
        {
            if (!allowLiveOpenAi)
            {
                services.AddTransient<AIModerationService>(sp =>
                {
                    var configuration = sp.GetRequiredService<IConfiguration>();
                    var logger = sp.GetRequiredService<ILogger<AIModerationService>>();
                    var httpClient = new HttpClient(new StubModerationMessageHandler())
                    {
                        Timeout = TimeSpan.FromSeconds(3)
                    };
                    return new AIModerationService(httpClient, configuration, logger);
                });

            }

            // Replace the OIDC token provider and the Ollama HTTP stack with deterministic
            // stubs: no Application Default Credentials and no real network calls.
            services.AddSingleton<IOllamaChatIdentityTokenProvider, StubOllamaChatIdentityTokenProvider>();
            services.AddTransient<OllamaChatService>(sp =>
            {
                var settings = sp.GetRequiredService<OllamaChatServiceSettings>();
                var tokenProvider = sp.GetRequiredService<IOllamaChatIdentityTokenProvider>();
                var quotaStore = sp.GetRequiredService<OllamaChatQuotaStore>();
                var logger = sp.GetRequiredService<ILogger<OllamaChatService>>();
                var httpClient = new HttpClient(new StubOllamaChatMessageHandler())
                {
                    Timeout = Timeout.InfiniteTimeSpan
                };
                return new OllamaChatService(httpClient, settings, tokenProvider, quotaStore, logger);
            });
        });
    }

    private sealed class StubModerationMessageHandler : HttpMessageHandler
    {
        private static readonly string[] UnsafeKeywords =
        [
            "kill yourself",
            "deserve to die",
            "die"
        ];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (request.RequestUri is null ||
                !request.RequestUri.AbsoluteUri.Contains("/v1/moderations", StringComparison.OrdinalIgnoreCase))
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            var content = request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken);
            var normalized = content.ToLowerInvariant();
            var isFlagged = UnsafeKeywords.Any(keyword => normalized.Contains(keyword, StringComparison.Ordinal));

            var payload = JsonSerializer.Serialize(new
            {
                results = new[]
                {
                    new { flagged = isFlagged }
                }
            });

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
        }
    }
}
