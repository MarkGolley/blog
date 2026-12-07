using Microsoft.Playwright;

namespace MyBlog.Tests;

public sealed partial class PlaywrightE2ETests
{
    [Theory]
    [InlineData(390, ColorScheme.Light)]
    [InlineData(390, ColorScheme.Dark)]
    [InlineData(1280, ColorScheme.Light)]
    [InlineData(1280, ColorScheme.Dark)]
    public async Task BlogArchive_LeadAndFiltersWorkAcrossViewports(int width, ColorScheme theme)
    {
        if (!IsE2EEnabled()) return;

        await using var context = await _browser!.NewContextAsync(new()
        {
            ColorScheme = theme,
            ReducedMotion = ReducedMotion.Reduce,
            ViewportSize = new() { Width = width, Height = 900 }
        });
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{_appHost!.BaseUrl}/blog");

        var lead = page.Locator(".blog-post-lead");
        var cover = lead.Locator("img.blog-post-cover");
        await Assertions.Expect(cover).ToBeVisibleAsync();
        Assert.True(await cover.EvaluateAsync<bool>("img => img.decode().then(() => img.naturalWidth > 0)"));

        await Assertions.Expect(cover).ToHaveAttributeAsync("src", "/images/blog/self-hosted-agent-card.webp");

        await Assertions.Expect(cover).ToHaveAttributeAsync("fetchpriority", "high");
        await Assertions.Expect(cover).ToHaveAttributeAsync("loading", "eager");

        var archiveCover = page.Locator(".blog-post:not(.pinned-blog-post) img[src$='agent-learning-log-card.webp']");
        await Assertions.Expect(archiveCover).ToBeVisibleAsync();
        await archiveCover.ScrollIntoViewIfNeededAsync();
        Assert.True(await archiveCover.EvaluateAsync<bool>("img => img.decode().then(() => img.naturalWidth > 0)"));
        Assert.True(await page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= innerWidth"));

        foreach (var imageName in new[] { "agent-policy-check-card.webp", "orleans-grain-mailbox-card.webp" })
        {
            var thumbnail = page.Locator($".pinned-blog-post:not(.blog-post-lead) img[src$='{imageName}']");
            await Assertions.Expect(thumbnail).ToBeVisibleAsync();
            await thumbnail.ScrollIntoViewIfNeededAsync();
            Assert.True(await thumbnail.EvaluateAsync<bool>("img => img.decode().then(() => img.naturalWidth > 0)"));
        }
        await page.EvaluateAsync("window.scrollTo(0, 0)");

        var evidenceDirectory = Environment.GetEnvironmentVariable("BLOG_ARCHIVE_SCREENSHOTS");
        if (!string.IsNullOrWhiteSpace(evidenceDirectory))
        {
            Directory.CreateDirectory(evidenceDirectory);
            await page.EvaluateAsync("() => document.fonts.ready.then(() => true)");
            await page.ScreenshotAsync(new() { Path = Path.Combine(evidenceDirectory, $"articles-{width}-{theme}.png") });
        }

        await Assertions.Expect(lead).ToHaveCountAsync(1);
        var leadLink = lead.GetByRole(AriaRole.Heading).GetByRole(AriaRole.Link);
        var leadTitle = (await leadLink.InnerTextAsync()).Trim();
        await leadLink.ClickAsync();
        await Assertions.Expect(page.Locator("#post-title")).ToHaveTextAsync(leadTitle);
        await page.GoBackAsync();

        var search = page.GetByRole(AriaRole.Searchbox);
        var topic = page.GetByRole(AriaRole.Combobox);
        var apply = page.GetByRole(AriaRole.Button, new() { Name = "Apply filters" });
        var secondTitle = (await page.Locator(".pinned-blog-post").Nth(1)
            .GetByRole(AriaRole.Heading).InnerTextAsync()).Trim();
        await search.FillAsync(secondTitle);
        await topic.SelectOptionAsync(new SelectOptionValue { Label = "Formal Methods" });
        await apply.ClickAsync();
        await Assertions.Expect(lead.GetByRole(AriaRole.Heading)).ToHaveTextAsync(secondTitle);
        await Assertions.Expect(page.Locator(".pinned-blog-post")).ToHaveCountAsync(1);
        await Assertions.Expect(page.GetByText("No articles match these filters")).ToHaveCountAsync(0);

        await search.FillAsync("no-article-should-match-this-9876");
        var selectedTopic = await topic.Locator("option").Nth(1).GetAttributeAsync("value");
        Assert.False(string.IsNullOrWhiteSpace(selectedTopic));
        await topic.SelectOptionAsync(selectedTopic);
        await apply.ClickAsync();
        await page.ReloadAsync();

        await Assertions.Expect(search).ToHaveValueAsync("no-article-should-match-this-9876");
        await Assertions.Expect(topic).ToHaveValueAsync(selectedTopic!);
        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "No articles match these filters" })).ToBeVisibleAsync();
        await Assertions.Expect(lead).ToHaveCountAsync(0);
        Assert.True(await page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= innerWidth"));
        var reset = page.GetByRole(AriaRole.Link, new() { Name = "Reset", Exact = true });
        var resetBounds = await reset.BoundingBoxAsync();
        Assert.NotNull(resetBounds);
        Assert.InRange(resetBounds.X + resetBounds.Width, 0, width);
        await reset.ClickAsync();
        await Assertions.Expect(lead).ToHaveCountAsync(1);
    }
}
