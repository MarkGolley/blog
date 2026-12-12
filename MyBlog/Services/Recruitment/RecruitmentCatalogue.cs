namespace MyBlog.Services.Recruitment;

public sealed record SyntheticApplication(string Id, string CandidateId, string CvId, string JobId, string Story);
public sealed record SyntheticCv(string Id, string CandidateId, string Version, string Text);
public sealed record EvidenceCriterion(string Id, string Title, string Requirement);
public sealed record RecruitmentJob(string Id, string Title, string Version, string RubricVersion, IReadOnlyList<EvidenceCriterion> Criteria);
public sealed record RecruitmentCase(SyntheticApplication Application, SyntheticCv Cv, RecruitmentJob Job);

public sealed class RecruitmentCatalogue
{
    private static readonly RecruitmentJob Developer = new("DEV-01", ".NET developer", "1", "1",
        Array.AsReadOnly(new EvidenceCriterion[]
        {
            new("DEV-API", "ASP.NET Core", "Explicit evidence describes building an ASP.NET Core API and an owned delivery responsibility. Partial evidence describes related API work or ASP.NET Core without that responsibility."),
            new("DEV-TEST", "Automated testing", "Explicit evidence identifies automated tests for an API and what they verify. Partial evidence mentions testing without showing automation or its scope.")
        }));

    private readonly IReadOnlyDictionary<string, SyntheticApplication> applications;
    private readonly IReadOnlyDictionary<string, SyntheticCv> cvs;
    private readonly IReadOnlyDictionary<string, RecruitmentJob> jobs;

    public RecruitmentCatalogue() : this(
        [new("A01", "C01", "CV01", "DEV-01", "API delivery")],
        [new("CV01", "C01", "1", "I built an ASP.NET Core API for inventory lookups and owned its rollout. I wrote xUnit integration tests covering successful lookups and missing items.")],
        [Developer])
    { }

    public RecruitmentCatalogue(IEnumerable<SyntheticApplication> applications, IEnumerable<SyntheticCv> cvs,
        IEnumerable<RecruitmentJob> jobs)
    {
        this.applications = applications.ToDictionary(item => item.Id, StringComparer.Ordinal);
        this.cvs = cvs.ToDictionary(item => item.Id, StringComparer.Ordinal);
        this.jobs = jobs.ToDictionary(item => item.Id, StringComparer.Ordinal);
    }

    public IEnumerable<SyntheticApplication> Applications => applications.Values;

    public RecruitmentCase? Resolve(string id)
    {
        if (!applications.TryGetValue(id, out var application) ||
            !cvs.TryGetValue(application.CvId, out var cv) ||
            !jobs.TryGetValue(application.JobId, out var job) ||
            cv.CandidateId != application.CandidateId)
        {
            return null;
        }

        return new(application, cv, job);
    }
}
