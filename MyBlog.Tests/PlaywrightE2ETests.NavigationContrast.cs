using Microsoft.Playwright;

namespace MyBlog.Tests;

public sealed partial class PlaywrightE2ETests
{
    [Fact]
    public async Task MainNavigation_ThemeToggleUsesSiteSurfaceInLightMode()
    {
        if (!IsE2EEnabled()) return;

        await using var context = await _browser!.NewContextAsync(new()
        {
            ColorScheme = ColorScheme.Light,
            ViewportSize = new() { Width = 1280, Height = 844 }
        });
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{_appHost!.BaseUrl}/blog");

        var toggle = page.Locator(".theme-toggle");
        await Assertions.Expect(toggle).ToBeVisibleAsync();
        await Assertions.Expect(toggle).ToHaveCSSAsync("background-color", "rgb(255, 255, 255)");
        var search = page.Locator(".blog-filter-row input[type='search']");
        await Assertions.Expect(search).ToHaveCSSAsync("background-color", "rgb(255, 255, 255)");

        await page.GotoAsync($"{_appHost.BaseUrl}/projects");
        var secondaryButton = page.Locator(".btn-secondary").First;
        await Assertions.Expect(secondaryButton).ToHaveCSSAsync("background-color", "rgb(255, 255, 255)");
        var details = page.Locator(".case-details > summary").First;
        await Assertions.Expect(details).ToHaveCSSAsync("background-color", "rgb(255, 255, 255)");
    }

    [Theory]
    [InlineData(390, ColorScheme.Light)]
    [InlineData(390, ColorScheme.Dark)]
    [InlineData(1280, ColorScheme.Dark)]
    [InlineData(1280, ColorScheme.Light)]
    public async Task MainNavigation_ActiveLinkHasReadableContrastAndVisibleKeyboardFocus(int width, ColorScheme theme)
    {
        if (!IsE2EEnabled()) return;

        await using var context = await _browser!.NewContextAsync(new()
        {
            ColorScheme = theme,
            ViewportSize = new() { Width = width, Height = 844 }
        });
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{_appHost!.BaseUrl}/blog");
        if (width < 680)
        {
            var toggle = page.GetByRole(AriaRole.Button, new() { Name = "Toggle navigation" });
            var ink = await page.Locator("body").EvaluateAsync<string>("body => getComputedStyle(body).color");
            var surface = await page.Locator(".nav-shell").EvaluateAsync<string>("nav => getComputedStyle(nav).backgroundColor");
            await Assertions.Expect(toggle.Locator(".nav-toggle-bar").First).ToHaveCSSAsync("background-color", ink);
            await Assertions.Expect(toggle).ToHaveCSSAsync("background-color", surface);
            await toggle.ClickAsync();
        }

        var menu = page.Locator("#primary-nav");
        await Assertions.Expect(menu).ToHaveCSSAsync("background-color", "rgba(0, 0, 0, 0)");
        await Assertions.Expect(menu).ToHaveCSSAsync("border-top-width", width < 680 ? "1px" : "0px");
        await Assertions.Expect(menu).ToHaveCSSAsync("border-left-width", "0px");

        var active = page.Locator("#primary-nav a[aria-current='page']");
        await Assertions.Expect(active).ToBeVisibleAsync();

        const string readGradientContrast = """
            link => {
                const { color, backgroundImage } = getComputedStyle(link);
                const channels = rgb => rgb.match(/\d+(?:\.\d+)?/g).slice(0, 3).map(Number);
                const luminance = rgb => channels(rgb).map(channel => channel / 255)
                    .map(value => value <= 0.04045 ? value / 12.92 : ((value + 0.055) / 1.055) ** 2.4)
                    .reduce((sum, value, index) => sum + value * [0.2126, 0.7152, 0.0722][index], 0);
                const foreground = luminance(color);
                return [...backgroundImage.matchAll(/rgb\([^)]+\)/g)].map(([color]) => {
                    const background = luminance(color);
                    return (Math.max(foreground, background) + 0.05) / (Math.min(foreground, background) + 0.05);
                });
            }
            """;
        var ratios = await active.EvaluateAsync<double[]>(readGradientContrast);
        Assert.Equal(2, ratios.Length);
        Assert.All(ratios, ratio => Assert.True(ratio >= 4.5, $"Contrast was {ratio:F2}:1."));

        if (width >= 680)
        {
            if (theme == ColorScheme.Light)
            {
                var inactive = page.Locator("#primary-nav .nav-link:not(.is-active)").First;
                await inactive.HoverAsync();
                await Assertions.Expect(inactive).ToHaveCSSAsync("background-color",
                    new System.Text.RegularExpressions.Regex("^color\\(srgb "));
            }
            await active.HoverAsync();
            var hoverRatios = await active.EvaluateAsync<double[]>(readGradientContrast);
            Assert.Equal(ratios, hoverRatios);
        }

        await page.Keyboard.PressAsync("Tab");
        await active.FocusAsync();
        await Assertions.Expect(active).ToBeFocusedAsync();
        await Assertions.Expect(active).ToHaveCSSAsync("outline-style", "solid");
        await Assertions.Expect(active).ToHaveCSSAsync("outline-width", "2px");
    }
}
