using Microsoft.Playwright;

namespace MyBlog.Tests;

public sealed partial class PlaywrightE2ETests
{
    [Theory]
    [InlineData(390, ColorScheme.Light)]
    [InlineData(390, ColorScheme.Dark)]
    [InlineData(1280, ColorScheme.Light)]
    [InlineData(1280, ColorScheme.Dark)]
    public async Task HomeEditorial_FeaturedWritingAndSpotlightHaveWorkingLinks(int width, ColorScheme theme)
    {
        if (!IsE2EEnabled()) return;

        await using var context = await _browser!.NewContextAsync(new()
        {
            ColorScheme = theme,
            ReducedMotion = ReducedMotion.Reduce,
            ViewportSize = new() { Width = width, Height = 844 }
        });
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{_appHost!.BaseUrl}/");

        var heading = page.GetByRole(AriaRole.Heading, new() { Name = "Featured writing", Exact = true });
        var headingBounds = await heading.BoundingBoxAsync();
        Assert.NotNull(headingBounds);
        Assert.InRange(headingBounds.Y, 0, 800);
        Assert.True(await page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= innerWidth"));

        var storyCovers = page.Locator(".featured-writing-grid .home-story-cover");
        await Assertions.Expect(storyCovers).ToHaveCountAsync(3);
        var lead = await storyCovers.First.BoundingBoxAsync();
        var second = await storyCovers.Nth(1).BoundingBoxAsync();
        Assert.NotNull(lead);
        Assert.NotNull(second);
        Assert.True(width < 680 ? second.Y >= lead.Y + lead.Height : second.X >= lead.X + lead.Width);

        var evidenceDirectory = Environment.GetEnvironmentVariable("HOME_EDITORIAL_SCREENSHOTS");
        if (!string.IsNullOrWhiteSpace(evidenceDirectory))
        {
            Directory.CreateDirectory(evidenceDirectory);
            await page.EvaluateAsync("() => document.fonts.ready.then(() => true)");
            await page.ScreenshotAsync(new() { Path = Path.Combine(evidenceDirectory, $"home-{width}-{theme}.png") });
        }

        await page.GetByRole(AriaRole.Link, new() { Name = "Read featured writing", Exact = true }).ClickAsync();
        Assert.Equal("#featured-writing-title", new Uri(page.Url).Fragment);
        await Assertions.Expect(heading).ToBeFocusedAsync();
        var firstArticle = page.Locator(".featured-writing-grid").GetByRole(AriaRole.Link).First;
        await firstArticle.ClickAsync();
        await Assertions.Expect(page.Locator("#post-title")).ToBeVisibleAsync();
        await page.GoBackAsync();

        var spotlight = page.GetByRole(AriaRole.Region, new() { Name = "AislePilot", Exact = true });
        var surface = await page.Locator(".nav-shell").EvaluateAsync<string>("nav => getComputedStyle(nav).backgroundColor");
        await Assertions.Expect(spotlight).ToHaveCSSAsync("background-color", theme == ColorScheme.Dark ? surface : "rgba(0, 0, 0, 0)");
        await Assertions.Expect(spotlight).ToHaveCSSAsync("border-width", theme == ColorScheme.Dark ? "1px" : "1px 0px 0px");
        await Assertions.Expect(spotlight).ToHaveCSSAsync("background-image", "none");
        var screenshot = spotlight.GetByRole(AriaRole.Img);
        await screenshot.ScrollIntoViewIfNeededAsync();
        Assert.True(await screenshot.EvaluateAsync<bool>("image => image.decode().then(() => image.naturalWidth > 0)"));
        if (!string.IsNullOrWhiteSpace(evidenceDirectory))
        {
            await spotlight.ScreenshotAsync(new() { Path = Path.Combine(evidenceDirectory, $"spotlight-{width}-{theme}.png") });
        }
        await spotlight.GetByRole(AriaRole.Link, new() { Name = "Read the build story" }).ClickAsync();
        await Assertions.Expect(page.Locator("#post-title")).ToContainTextAsync("AislePilot", new() { IgnoreCase = true });
    }
}
