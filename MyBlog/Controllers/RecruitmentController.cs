using Microsoft.AspNetCore.Mvc;
using MyBlog.Services.Recruitment;

namespace MyBlog.Controllers;

[Route("recruitment")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class RecruitmentController(RecruitmentCatalogue catalogue, RecruitmentReviewService reviews,
    RecruitmentRunLimits limits) : Controller
{
    [HttpGet("")]
    public IActionResult Index() => View(Inbox());

    [HttpPost("{id}/review")]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(4096)]
    public async Task<IActionResult> Review(string id, CancellationToken cancellationToken)
    {
        var review = catalogue.Resolve(id);
        if (review is null)
            return NotFound();

        using var permit = limits.Acquire();
        if (!permit.Accepted)
            return StatusCode(StatusCodes.Status429TooManyRequests, "Review capacity is currently unavailable.");

        var report = await reviews.RunAsync(review, cancellationToken);
        if (Request.Headers["X-Recruitment-Partial"] == "1")
            return PartialView("_Report", report);

        ViewData["Report"] = report;
        return View("Index", Inbox());
    }

    private RecruitmentCase[] Inbox() => catalogue.Applications
        .Select(application => catalogue.Resolve(application.Id))
        .OfType<RecruitmentCase>().ToArray();

}
