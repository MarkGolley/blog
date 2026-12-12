using MyBlog.Services.Recruitment;
using Xunit;

namespace MyBlog.Tests;

public sealed class RecruitmentServiceTests
{
    private static RecruitmentCase Review => new RecruitmentCatalogue().Resolve("A01")!;

    [Fact]
    public void Resolve_RejectsUnknownApplicationAndMismatchedCvOwner()
    {
        var review = Review;
        var catalogue = new RecruitmentCatalogue([review.Application], [review.Applicant],
            [review.Cv with { CandidateId = "OTHER" }], [review.Job]);

        Assert.Null(catalogue.Resolve("A01"));
        Assert.Null(catalogue.Resolve("unknown"));
    }

    [Fact]
    public void Resolve_AcceptsTheLowercaseRouteGeneratedByMvc() =>
        Assert.Equal("A01", new RecruitmentCatalogue().Resolve("a01")?.Application.Id);

    [Theory]
    [InlineData("DEV-TEST", "I built an ASP.NET Core API for inventory lookups", true)]
    [InlineData("DEV-TEST", "I designed an ASP.NET Core API for inventory lookups", false)]
    [InlineData("DEV-API", "I built an ASP.NET Core API for inventory lookups", false)]
    [InlineData("UNKNOWN", "I built an ASP.NET Core API for inventory lookups", false)]
    public void Validate_RejectsAlteredQuotesAndIncorrectCriterionIds(string secondId, string quote, bool valid)
    {
        var json = $$"""
            {"criteria":[
                {"criterionId":"DEV-API","status":"explicit","quote":"{{quote}}","uncertainty":"None stated","question":"What did you own?"},
                {"criterionId":"{{secondId}}","status":"not evidenced","quote":null,"uncertainty":"Testing is absent","question":"What tests did you write?"},
                {"criterionId":"DEV-OPS","status":"not evidenced","quote":null,"uncertainty":"No incident details","question":"What did you diagnose?"}
            ]}
            """;

        var (_, evidence) = RecruitmentContract.Validate(json, Review);

        if (!valid)
        {
            Assert.Null(evidence);
            return;
        }

        Assert.NotNull(evidence);
        Assert.Null(evidence[1].Strength);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"criteria\":[],\"criteria\":[]}")]
    [InlineData("{\"criteria\":[null]}")]
    public void Validate_WithholdsMalformedReports(string json) =>
        Assert.Null(RecruitmentContract.Validate(json, Review).Evidence);
}
