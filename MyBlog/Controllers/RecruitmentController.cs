using Microsoft.AspNetCore.Mvc;
using MyBlog.Services.Recruitment;

namespace MyBlog.Controllers;

[Route("recruitment")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class RecruitmentController(RecruitmentCatalogue catalogue, RecruitmentReviewService reviews,
    RecruitmentRunLimits limits) : Controller
{
    [HttpGet("")]
    public IActionResult Index() => View(Workspace());

    [HttpGet("matches")]
    public IActionResult Matches() => Json(catalogue.Applications.Select(application =>
    {
        var match = catalogue.Resolve(application.Id);
        return new RecruitmentMatch(application.Id, match?.Cv.Id, match?.Job.Id, match?.Job.RubricVersion);
    }).ToArray());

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
        return Request.Headers["X-Recruitment-Partial"] == "1"
            ? PartialView("_Report", report)
            : View("Index", Workspace(report));
    }

    private RecruitmentWorkspace Workspace(RecruitmentReport? report = null) => new(
        catalogue.Jobs.ToArray(),
        catalogue.Applications.Select(application => catalogue.Resolve(application.Id)).OfType<RecruitmentCase>().ToArray(),
        report);
}
