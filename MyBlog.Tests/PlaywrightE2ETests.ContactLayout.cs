using Microsoft.Playwright;

namespace MyBlog.Tests;

public sealed partial class PlaywrightE2ETests
{
    [Theory]
    [InlineData(390)]
    [InlineData(1280)]
    public async Task Contact_FormFollowsIntroAndFieldsAdaptToWidth(int width)
    {
        if (!IsE2EEnabled()) return;

        await using var context = await _browser!.NewContextAsync(new()
        {
            ReducedMotion = ReducedMotion.Reduce,
            ViewportSize = new() { Width = width, Height = 900 }
        });
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{_appHost!.BaseUrl}/contact");
        var intro = (await page.Locator(".contact-intro").BoundingBoxAsync())!;
        var name = (await page.Locator("#name").BoundingBoxAsync())!;
        var email = (await page.Locator("#email").BoundingBoxAsync())!;
        var message = (await page.Locator("#message").BoundingBoxAsync())!;
        Assert.True(name.Y >= intro.Y + intro.Height);
        Assert.True(width < 640 ? email.Y >= name.Y + name.Height : email.Y == name.Y);
        Assert.True(message.Y >= email.Y + email.Height);
        Assert.True(message.X + message.Width <= width);
    }
}
