using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using MyBlog.Services;

namespace MyBlog.Tests;

public partial class BlogIntegrationTests
{
    [Fact]
    public async Task MainNavigation_ExposesCurrentPageAndAccessibleMobileBehavior()
    {
        using var client = _factory.CreateClient();

        var html = await client.GetStringAsync("/blog");
        var script = await client.GetStringAsync("/js/site.js");
        var css = await client.GetStringAsync("/css/site.css");

        Assert.Contains("aria-current=\"page\" href=\"/blog\"", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("event.key !== \"Escape\"", script, StringComparison.Ordinal);
        Assert.Contains("navToggle.focus();", script, StringComparison.Ordinal);
        Assert.Contains("html.js .nav-links", css, StringComparison.Ordinal);
        Assert.Matches(@"\.nav-toggle\s*\{\s*display:\s*inline-flex;\s*width:\s*34px;\s*height:\s*34px;", css);
    }

    [Fact]
    public async Task MainSitePolish_IsScopedToTheMainLayoutAndExcludedFromAislePilot()
    {
        using var client = _factory.CreateClient();

        var homeHtml = await client.GetStringAsync("/");
        var aislePilotHtml = await client.GetStringAsync("/projects/aisle-pilot");
        var polishCss = await client.GetStringAsync("/css/main-site-polish.css");

        Assert.Contains("class=\"main-site route-home route-home-index\"", homeHtml, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("/css/main-site-polish.css", homeHtml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("/css/main-site-polish.css", aislePilotHtml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("class=\"main-site", aislePilotHtml, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("body.main-site", polishCss, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Home_PrioritizesFeaturedWritingImmediatelyAfterHero()
    {
        using var client = _factory.CreateClient();

        var html = await client.GetStringAsync("/");
        var featuredIndex = html.IndexOf("id=\"featured-writing-title\"", StringComparison.Ordinal);
        var workingStyleIndex = html.IndexOf("id=\"quick-bits-title\"", StringComparison.Ordinal);

        Assert.True(featuredIndex > 0);
        Assert.True(workingStyleIndex > featuredIndex);
        Assert.Contains("Reliable software, explained through real delivery.", html, StringComparison.Ordinal);
        Assert.Contains("/images/me-480.jpg 480w", html, StringComparison.Ordinal);
        Assert.Contains("/images/me-768.jpg 768w", html, StringComparison.Ordinal);
        Assert.Matches(@"(?s)<img class=""home-story-cover""[^>]+self-hosted-agent-card\.webp[^>]+loading=""eager""[^>]+fetchpriority=""high""", html);
    }

    [Theory]
    [InlineData("Could I replace Codex on a £20 monthly hosting budget? I rented a GPU and gave an open model a real job on this site.")]
    [InlineData("How approval prompts, policy checks, and audit logs work together to control what AI agents can do.")]
    [InlineData("See how Orleans uses virtual actors to handle concurrent updates to shared state, with an interactive demo and a C# example.")]
    public async Task FeaturedWriting_ShowsCompleteEditorialSummariesOnHomeAndArchive(string summary)
    {
        using var client = _factory.CreateClient();

        var home = await client.GetStringAsync("/");
        var archive = await client.GetStringAsync("/blog");

        Assert.Contains($">{summary}</p>", WebUtility.HtmlDecode(home), StringComparison.Ordinal);
        Assert.Contains($">{summary}</p>", WebUtility.HtmlDecode(archive), StringComparison.Ordinal);
    }

    [Fact]
    public async Task LikeControls_ExposeStateActionAndVisibleCountInTheirAccessibleName()
    {
        using var client = _factory.CreateClient();

        var html = await client.GetStringAsync("/blog/Why_AI_Permission_Popups_Matter");

        Assert.Matches("aria-label=\"(?:Like|Unlike) this post\\. \\d+ likes?\"\\s+aria-pressed=\"(?:true|false)\"", html);
        Assert.Contains("class=\"like-symbol\" aria-hidden=\"true\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Projects_UsesSequentialCaseStudyHeadings()
    {
        using var client = _factory.CreateClient();

        var html = await client.GetStringAsync("/projects");

        Assert.Contains("<h2 class=\"case-template-title\">", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<h3 class=\"case-template-title\">", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task EveryBlogPost_RendersOneAuthoritativePageHeadingAndContentFragment()
    {
        using var client = _factory.CreateClient();
        var posts = _factory.Services.GetRequiredService<BlogService>().GetAllPosts().ToList();

        foreach (var post in posts)
        {
            var html = await client.GetStringAsync($"/blog/{Uri.EscapeDataString(post.Id)}");
            var headings = Regex.Matches(html, "<h1\\b[^>]*>(?<title>.*?)</h1>", RegexOptions.IgnoreCase | RegexOptions.Singleline);

            Assert.Single(headings);
            Assert.Equal(post.Title, WebUtility.HtmlDecode(headings[0].Groups["title"].Value));
            Assert.DoesNotContain("<!DOCTYPE html>", post.Content, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("<html", post.Content, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("<body", post.Content, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void BlogService_ProvidesCoverArtForEveryPublishedArticle()
    {
        var posts = _factory.Services.GetRequiredService<BlogService>().GetAllPosts().ToList();
        var explicitCover = posts.Single(post => post.Id.Equals("How_AI_Agents_Actually_Work", StringComparison.OrdinalIgnoreCase));
        var piHole = posts.Single(post => post.Id.Equals("Setting_Up_A_Pi_Hole", StringComparison.OrdinalIgnoreCase));

        Assert.Equal("/images/blog/ai-agent-workflow-cover.svg", explicitCover.CoverImageUrl);
        Assert.Equal("/BlogStorage/PostsImages/pi-dashboard.png", piHole.CoverImageUrl);
        Assert.All(posts, post => Assert.False(string.IsNullOrWhiteSpace(post.CoverImageUrl), post.Id));
    }

    [Fact]
    public void BlogService_PreservesTechnicalAcronymsInGeneratedTitlesAndTags()
    {
        var posts = _factory.Services.GetRequiredService<BlogService>().GetAllPosts().ToList();

        Assert.Contains(posts, post => post.Title.Contains("xUnit", StringComparison.Ordinal));
        Assert.Contains(posts, post => post.Title.Contains("ASP.NET Core", StringComparison.Ordinal));
        Assert.DoesNotContain(posts, post => post.Title.Contains(" Aspnetcore", StringComparison.Ordinal));
        Assert.DoesNotContain(posts.SelectMany(post => post.Tags), tag => tag is "Ux" or "Agentic Ai");
    }

    [Fact]
    public async Task BlogRoutes_DoNotRequestHiddenNavigationCapsules()
    {
        var provider = new FakeDailyCodingCapsuleProvider(includeStoredYesterday: true);
        using var factory = CreateFactoryWithCapsuleProvider(provider);
        using var client = factory.CreateClient();

        await client.GetStringAsync("/blog");
        await client.GetStringAsync("/blog/Why_AI_Permission_Popups_Matter");

        Assert.Equal(0, provider.RequestCount);
    }
}
