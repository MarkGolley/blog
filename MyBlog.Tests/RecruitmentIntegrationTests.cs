using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MyBlog.Services.Recruitment;

namespace MyBlog.Tests;

public sealed class RecruitmentIntegrationTests(TestWebApplicationFactory factory)
    : IClassFixture<TestWebApplicationFactory>
{
    [Fact]
    public async Task PrimaryNavigation_OpensTheRecruitmentWorkspace()
    {
        using var client = factory.CreateClient();
        var home = await client.GetStringAsync("/");
        var link = Regex.Match(home, """<a\b[^>]*href="(?<path>/recruitment)"[^>]*>Recruitment</a>""");
        Assert.True(link.Success);

        var workspace = await client.GetStringAsync(link.Groups["path"].Value);
        Assert.Contains("Recruitment workspace", workspace);
        Assert.Contains("Job specifications", workspace);
        Assert.Contains("Portal submissions", workspace);
    }

    [Fact]
    public async Task MatchCatalogue_UsesStoredLinksForAllFourSubmissions()
    {
        using var client = factory.CreateClient();
        var matches = await client.GetFromJsonAsync<RecruitmentMatch[]>("/recruitment/matches");

        Assert.Collection(matches!,
            match => Assert.Equal(new RecruitmentMatch("A01", "CV01", "DEV-01", "2"), match),
            match => Assert.Equal(new RecruitmentMatch("A02", "CV02", "DEV-01", "2"), match),
            match => Assert.Equal(new RecruitmentMatch("A03", "CV03", "SUP-02", "2"), match),
            match => Assert.Equal(new RecruitmentMatch("A04", "CV04", "SUP-02", "2"), match));
    }

    [Fact]
    public async Task Review_WithholdsFabricatedQuoteAndKeepsPortalMetadataOutOfModelRequest()
    {
        using var handler = new FabricatedQuoteHandler();
        using var host = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.AddTransient(provider => new RecruitmentReviewService(new HttpClient(handler, disposeHandler: false),
                provider.GetRequiredService<IConfiguration>(),
                provider.GetRequiredService<ILogger<RecruitmentReviewService>>()))));
        using var client = host.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new("https://localhost") });
        var page = await client.GetStringAsync("/recruitment");
        Assert.Contains("morgan-ellis-cv.txt", page);
        Assert.Contains("Recruitment workspace", page);

        var token = Regex.Match(page, """name="__RequestVerificationToken"[^>]+value="([^"]+)""").Groups[1].Value;
        Assert.NotEmpty(token);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/recruitment/a01/review")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token })
        };
        request.Headers.Add("X-Recruitment-Partial", "1");

        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadAsStringAsync();

        Assert.Contains("data-outcome=\"withheld\"", body);
        Assert.Contains("A quotation did not match the stored CV", body);
        Assert.DoesNotContain("data-score=", body);
        Assert.Contains("DEV-API", handler.RequestBody);
        Assert.Contains("inventory lookups", handler.RequestBody);
        Assert.DoesNotContain("Morgan Ellis", handler.RequestBody);
        Assert.DoesNotContain("morgan-ellis-cv.txt", handler.RequestBody);
    }

    private sealed class FabricatedQuoteHandler : HttpMessageHandler
    {
        public string RequestBody { get; private set; } = string.Empty;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestBody = await request.Content!.ReadAsStringAsync(cancellationToken);
            const string verdict = """
                {"criteria":[{"criterionId":"DEV-API","status":"explicit","quote":"A fabricated CV claim","uncertainty":"None stated","question":"What did you own?"}]}
                """;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new
                {
                    status = "completed",
                    model = "test",
                    output = new[] { new { type = "message", content = new[] { new { type = "output_text", text = verdict } } } }
                })
            };
        }
    }
}
