using Microsoft.Playwright;

namespace MyBlog.Tests;

public sealed partial class PlaywrightE2ETests
{
    [Theory]
    [InlineData(390, ColorScheme.Light)]
    [InlineData(390, ColorScheme.Dark)]
    [InlineData(1280, ColorScheme.Light)]
    [InlineData(1280, ColorScheme.Dark)]
    public async Task OrleansEditorial_ContentsAndWalkthroughWork(int width, ColorScheme theme)
    {
        if (!IsE2EEnabled()) return;

        await using var context = await _browser!.NewContextAsync(new()
        {
            ColorScheme = theme,
            ReducedMotion = ReducedMotion.Reduce,
            ViewportSize = new() { Width = width, Height = 900 }
        });
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{_appHost!.BaseUrl}/blog/orleans_the_mystery_revealed");
        var cover = page.Locator(".orleans-feature .post-hero-media img");
        Assert.True(await cover.EvaluateAsync<bool>("img => img.decode().then(() => img.naturalWidth > 0)"));
        Assert.True(await page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= innerWidth"));

        var directory = Environment.GetEnvironmentVariable("ORLEANS_EDITORIAL_SCREENSHOTS");
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
            await page.EvaluateAsync("() => document.fonts.ready.then(() => true)");
            await page.ScreenshotAsync(new() { Path = Path.Combine(directory, $"orleans-{width}-{theme}.png") });
        }

        var index = page.GetByRole(AriaRole.Navigation, new() { Name = "Article sections" });
        Assert.Equal(width > 850, await index.Locator("details").EvaluateAsync<bool>("el => el.open"));
        if (width < 850) await index.Locator("summary").ClickAsync();
        await index.GetByRole(AriaRole.Link, new() { Name = "A grain in C#" }).ClickAsync();
        await Assertions.Expect(page.Locator("#grain-example")).ToBeInViewportAsync();
        await index.GetByRole(AriaRole.Link, new() { Name = "Interactive walkthrough" }).ClickAsync();
        await Assertions.Expect(page.Locator("#grain-demo")).ToBeInViewportAsync();
        if (width > 850)
        {
            await page.Locator("#orleansTryBtn").ClickAsync();
            await Assertions.Expect(page.Locator("#orleansMetricTotal")).Not.ToHaveTextAsync("0");
        }
    }
}
