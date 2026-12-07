using Microsoft.Playwright;
using System.Text.RegularExpressions;

namespace MyBlog.Tests;

public sealed partial class PlaywrightE2ETests
{
    [Theory]
    [InlineData(390)]
    [InlineData(1280)]
    public async Task AislePilotMealCard_PrioritisesRecipeAndSwap(int width)
    {
        if (!IsE2EEnabled())
        {
            return;
        }

        await using var context = await _browser!.NewContextAsync(new()
        {
            ViewportSize = new() { Width = width, Height = 844 },
            ReducedMotion = ReducedMotion.Reduce
        });
        var page = await context.NewPageAsync();
        await GoToAislePilotAndGeneratePlanAsync(page);

        var activeMeal = page.Locator("[data-day-card-slide][aria-hidden='false']:not([data-day-carousel-ghost='true']) [data-day-meal-panel][aria-hidden='false']").First;
        await activeMeal.WaitForAsync();
        Assert.Contains("View recipe", await activeMeal.Locator(".aislepilot-meal-image-hint-primary").InnerTextAsync(), StringComparison.OrdinalIgnoreCase);

        var actions = activeMeal.Locator("[data-meal-primary-actions]");
        var recipe = actions.GetByRole(AriaRole.Button, new() { Name = "Recipe" });
        var swap = actions.GetByRole(AriaRole.Button, new() { Name = "Swap meal" });
        var save = actions.GetByRole(AriaRole.Button, new() { NameRegex = new Regex("^(Save|Unsave) meal$") });
        var ignore = actions.GetByRole(AriaRole.Button, new() { Name = "Ignore meal" });
        Assert.True(await recipe.IsVisibleAsync());
        Assert.True(await swap.IsVisibleAsync());
        Assert.True(await save.IsVisibleAsync());
        Assert.True(await ignore.IsVisibleAsync());
        Assert.StartsWith("meal-swap-", await swap.GetAttributeAsync("form"), StringComparison.Ordinal);
        Assert.StartsWith("meal-save-", await save.GetAttributeAsync("form"), StringComparison.Ordinal);
        Assert.StartsWith("meal-ignore-", await ignore.GetAttributeAsync("form"), StringComparison.Ordinal);
        var recipeBox = (await recipe.BoundingBoxAsync())!;
        var swapBox = (await swap.BoundingBoxAsync())!;
        Assert.Equal(recipeBox.Y, swapBox.Y);
        Assert.True(recipeBox.Height >= 48 && swapBox.Height >= 48);
        Assert.True((await save.BoundingBoxAsync())!.Y >= recipeBox.Y + recipeBox.Height);
        var saveBox = (await save.BoundingBoxAsync())!;
        var ignoreBox = (await ignore.BoundingBoxAsync())!;
        Assert.Equal(recipeBox.Width, saveBox.Width);
        Assert.Equal(swapBox.Width, ignoreBox.Width);
        Assert.Equal(recipeBox.Height, saveBox.Height);
        Assert.Equal(swapBox.Height, ignoreBox.Height);
        await Assertions.Expect(swap).ToHaveTextAsync("Swap");

        await recipe.ClickAsync();
        Assert.True(await activeMeal.Locator("[data-inline-details-panel]").IsVisibleAsync());
        Assert.Equal("true", await recipe.GetAttributeAsync("aria-expanded"));
        Assert.Equal("Hide recipe", await recipe.InnerTextAsync());
        await recipe.ClickAsync();
        Assert.False(await activeMeal.Locator("[data-inline-details-panel]").IsVisibleAsync());

        Assert.False(await activeMeal.Locator(".aislepilot-more-actions-trigger").IsVisibleAsync());
        var title = activeMeal.Locator("h3.aislepilot-day-meal-title");
        var previousMeal = await title.InnerTextAsync();
        await swap.ClickAsync();
        await Assertions.Expect(title).Not.ToHaveTextAsync(previousMeal);
    }
}
