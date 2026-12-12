namespace MyBlog.Services.Recruitment;

public sealed record SyntheticApplicant(string Id, string Name, string CurrentRole, string Location);
public sealed record SyntheticApplication(string Id, string CandidateId, string CvId, string JobId,
    DateOnly SubmittedOn);
public sealed record SyntheticCv(string Id, string CandidateId, string Version, string FileName, string Text);
public sealed record EvidenceCriterion(string Id, string Title, string Requirement);
public sealed record RecruitmentJob(string Id, string Title, string Version, string RubricVersion,
    string Team, string Location, string Purpose, IReadOnlyList<EvidenceCriterion> Criteria);
public sealed record RecruitmentCase(SyntheticApplication Application, SyntheticApplicant Applicant,
    SyntheticCv Cv, RecruitmentJob Job);

public sealed class RecruitmentCatalogue
{
    private readonly IReadOnlyDictionary<string, SyntheticApplication> applications;
    private readonly IReadOnlyDictionary<string, SyntheticApplicant> applicants;
    private readonly IReadOnlyDictionary<string, SyntheticCv> cvs;
    private readonly IReadOnlyDictionary<string, RecruitmentJob> jobs;

    public RecruitmentCatalogue() : this(
        RecruitmentFixtures.Applications, RecruitmentFixtures.Applicants, RecruitmentFixtures.Cvs, RecruitmentFixtures.Jobs)
    { }

    internal RecruitmentCatalogue(IEnumerable<SyntheticApplication> applications, IEnumerable<SyntheticApplicant> applicants,
        IEnumerable<SyntheticCv> cvs, IEnumerable<RecruitmentJob> jobs)
    {
        this.applications = applications.ToDictionary(item => item.Id, StringComparer.OrdinalIgnoreCase);
        this.applicants = applicants.ToDictionary(item => item.Id, StringComparer.Ordinal);
        this.cvs = cvs.ToDictionary(item => item.Id, StringComparer.Ordinal);
        this.jobs = jobs.ToDictionary(item => item.Id, StringComparer.Ordinal);
    }

    public IEnumerable<SyntheticApplication> Applications => applications.Values.OrderBy(item => item.Id, StringComparer.Ordinal);
    public IEnumerable<RecruitmentJob> Jobs => jobs.Values.OrderBy(item => item.Id, StringComparer.Ordinal);

    public RecruitmentCase? Resolve(string id)
    {
        if (!applications.TryGetValue(id, out var application) ||
            !applicants.TryGetValue(application.CandidateId, out var applicant) ||
            !cvs.TryGetValue(application.CvId, out var cv) ||
            !jobs.TryGetValue(application.JobId, out var job) ||
            cv.CandidateId != applicant.Id)
        {
            return null;
        }

        return new(application, applicant, cv, job);
    }
}
