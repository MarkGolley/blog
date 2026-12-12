namespace MyBlog.Services.Recruitment;

public sealed record RecruitmentWorkspace(IReadOnlyList<RecruitmentJob> Jobs,
    IReadOnlyList<RecruitmentCase> Applications, RecruitmentReport? Report);

public sealed record RecruitmentMatch(string ApplicationId, string? CvId, string? JobId, string? RubricVersion);
