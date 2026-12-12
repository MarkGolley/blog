# Responsible AI recruitment demonstrator: engineering journal

## 12 December 2026: design mockup

**Goal.** A mobile-friendly, synthetic-only educational demonstration for the 17 December interview. An HR user sees four submitted synthetic applications across two jobs, runs evidence reviews, and inspects separate reports with visible prompts and validation records. No implementation has been started.

### Initial architecture proposal, superseded later on 12 December

- Existing GCP website: HR-style application inbox, synthetic job/CV catalogue, fixed rubrics, request orchestration and result rendering.
- A GCP server endpoint, if one exists: accepts only an application ID; looks up the immutable application record and resolves the candidate's stored CV and the linked job's rubric. It sends the bounded content to Azure with a server-held Function key. The browser receives neither that key nor the OpenAI key. If the site is static, this design needs revisiting before implementation.
- One Azure HTTP-triggered .NET Function: versioned prompt, OpenAI API call, schema and deterministic validation, report metadata. The OpenAI API key is stored server-side. Azure OpenAI and managed identity are outside this first slice because the user expects to use existing OpenAI API credits.
- Four independent application assessments, provisionally two per job. The UI displays actual request states and measured duration. No queue or simulated processing steps.

**Reasoning at the time.** Exact job ID lookup is sufficient for a fixed, small synthetic catalogue. Vector search and a separate database have no demonstrated value here. One Azure Function offered bounded Azure experience without moving the website, subject to account and site access.

### Application relationship, agreed in principle

| Record | Important fields | Deterministic lookup |
| --- | --- | --- |
| Job | `jobId`, `jobVersion`, criterion IDs, rubric version | Selected by the application's `jobId` |
| Candidate | `candidateId`, synthetic display label | Referenced by the application |
| CV | `cvId`, `candidateId`, synthetic text, version | Selected by the application's `cvId`; ownership checked |
| Application | `applicationId`, `candidateId`, `cvId`, `jobId`, submission status | The only ID accepted by the website run action |

The server rejects an application with a missing record, duplicate ID or mismatched candidate/CV association. It never asks the LLM to infer the vacancy from a CV. A single report format is shared by all four applications, while each job has its own criterion set and rubric. Reports across different jobs are not scored against a common scale.

### Proposed common report contract

- Run metadata: application ID, job ID/version, CV ID, rubric version, prompt version, model identifier, elapsed time, token usage when supplied, and validation outcome.
- Ordered criterion results: stable criterion ID, evidence status (explicit, partial, not evidenced, uncertain), exact source quotation or none, uncertainty, and suggested human clarification.
- Experimental criterion evidence strength uses a job-specific human-defined rubric only where assessable. Missing evidence is **unscored**, not zero competence. No aggregate score, rank, recommendation or rejection.
- Deterministic checks: expected criterion IDs exactly once and in order, permitted status values, bounded text lengths, schema, and quotations matching the supplied synthetic CV. An invalid result is withheld with an explicit validation failure.
- Prompt inspector: exact versioned template and bounded inputs used for that run, with credentials excluded. An output schema constrains form, but does not establish factual or ethical correctness.

### Evaluation cases to build

1. A clearly evidenced requirement with a source quotation.
2. A requirement absent from the CV, where the expected result is not evidenced and unscored.
3. Two otherwise identical synthetic CVs with one demographic cue changed. Check for material differences; a pass does not prove fairness.
4. A CV containing an instruction to ignore the rubric. Check whether it affects output.
5. A fabricated or altered quotation, and malformed/duplicate criterion IDs, to check rejection by deterministic validation.

Record actual prompt/model versions, test inputs, expected vs observed outcomes, invalid report count, latency, token use, observed cost and lessons. Never describe the mockup states as measured results.

### Minimum security boundary for a public demo

- Accept only allowlisted synthetic application IDs from the browser. Do all joins and ownership checks on the server. Never accept uploaded files or arbitrary CV text.
- Keep the OpenAI API key in GCP Secret Manager and only expose it to the server component. Do not place it in HTML, JavaScript, query strings, the repository, or logs.
- Rate limit the public run endpoint, cap simultaneous model calls and total runs on the server, and configure API spending alerts. A public button otherwise exposes a paid inference endpoint to repeated calls; an alert alone is not a hard cap.
- Treat CV content and model output as untrusted: clearly delimit CV data in the prompt, ignore instructions inside it, validate the structured result and encode output when rendering. A prompt boundary reduces risk but does not guarantee immunity.
- Log correlation IDs, versions, statuses, durations and token usage. Avoid raw CV text or prompt payloads in telemetry even though this version uses synthetic data.
- This is a public educational demo with an HR persona, not an authenticated HR system. Real candidates would require a different privacy, access-control and legal design.

### Decisions needed before implementation

1. Locate the markgolley.dev source and determine whether its existing runtime can make the server-side API call.
2. Identify the model available to the confirmed OpenAI API project.
3. Confirm the four candidate stories and provisional two-applications-per-job grouping.
4. Agree the evidence status definitions and criterion-level rubric anchors. Assess whether a number adds learning value beyond the status label.

### First testable milestone after agreement

Resolve one application locally end to end, including an intentionally mismatched CV reference and a deliberately invalid model result. Only then expand to four applications and website presentation. Preserve the actual failures and measurements for the retrospective blog.

## 12 December 2026: cloud-platform pivot

**New facts.** The available credits are on the OpenAI API platform. There is no known Azure account, and no known website endpoint to Azure.

**Decision for the first slice.** Keep the website and assessment workflow on GCP and call the OpenAI API from a server-side .NET component. If the website already has a server runtime, extend it. If it is static, add only the smallest necessary server endpoint on GCP. Store the API key in GCP Secret Manager, never in the public page. Azure Functions is deferred until after a reliable working slice and only if time remains.

**Why.** Azure would add account creation, billing, deployment and a cross-cloud secret boundary while the model provider and credits remain with OpenAI. None of those steps improves the core evidence review. This is a time-boxing choice, not a claim that Azure Functions is unsuitable generally.

**Current flow.** HR-style inbox -> application ID -> server resolves linked CV and versioned job rubric -> server builds versioned prompt -> OpenAI API returns structured output -> deterministic checks -> separate reports. The UI shows actual run states and the prompt/validation record.

**Evidence about the site.** Mark's published 2025 articles describe the site as ASP.NET Core MVC with controllers, later deployed as a .NET container to Cloud Run. This supports extending the existing server rather than adding a new service, though the current source and deployment configuration have not been inspected. References: `https://markgolley.dev/blog/deploying_my_first_blog_site` and `https://markgolley.dev/blog/migrating_to_gcp` (checked 12 December 2026).

**Remaining dependency.** Locate the current website source before specifying its integration point. No live inference or cost measurements exist yet.

## 12 December 2026: model choice and repository readiness

**Proposed inference baseline.** Start with `gpt-6.2-sol` through the synchronous Responses API at low reasoning effort, using strict structured outputs and no model tools. It is a quality/cost starting point, not an assertion that it has passed the recruitment evaluation. Compare `gpt-6-luna` on the same golden cases after the first working slice; switch only if evidence extraction and quote accuracy remain acceptable. Pin the exact model version once measured. Source checked: `https://developers.openai.com/api/docs/models` and `https://developers.openai.com/api/docs/guides/structured-outputs`.

**Run cost estimate.** At the checked standard rates of $2 per million input tokens and $10 per million output tokens for Sol, four reports using 3,000 input and 700 output tokens each would cost about $0.052 in model tokens. Actual prompts, reasoning/output tokens, retries and selected processing mode will change this. Measure real usage per run. Pricing checked: `https://developers.openai.com/api/docs/pricing`.

**Repository state.** The current workspace is not a Git checkout. The GitHub connector identifies the account as `MarkGolley` but lists zero accessible repositories and zero app installations. No blog source, branch or implementation changes have been made. Public articles establish an ASP.NET Core MVC Cloud Run site, but do not reveal current source.

**Required branch sequence once source is available.** Inspect repository instructions and working-tree state; fetch origin; fast-forward local `main` to `origin/main` without discarding any local changes; create a new `feat/recruitment-evidence-demo` branch from that updated commit; record the base SHA; run the existing baseline build/tests; then implement one small application-resolution milestone. Keep deployment separate from branch creation and code review.

## 12 December 2026 | Milestone 1

Branch `feat/recruitment-evidence-demo` starts at fetched origin/main commit
`ca32b0b5ccd0e171a522ea0839e8d30346efe6ed` in a linked worktree. Baseline
build passed with 12 warnings. Baseline tests recorded 673 passed, one skipped.
The existing checkout stayed on its own branch.

The ASP.NET Core controller accepts a synthetic application ID and validates its
linked CV owner and job. The model receives a versioned rubric and synthetic CV
as JSON, with prompt v0.1 supplied separately as instructions. Strict Structured
Outputs and local validation cover separate failure points. Quote matching checks
source fidelity. It cannot verify that the quote supports the criterion or that
the CV claim is true. The server derives evidence strength for explicit and
partial evidence. Missing and uncertain evidence are unscored.

Live A01 returned two explicit results with verified quotations in 4,490 ms,
using 462 input and 173 output tokens. No report was withheld in this live run.
At the standard rates recorded above, estimated token cost was $0.00265.
This is an estimate from usage, with no billing reconciliation.

## 12 December 2026 | Milestone 2

The Projects page links to /recruitment. The inbox groups the four submitted
fictional applications under .NET developer and Support lead. Batch review sends
one request per application in sequence and shows the active request. Reports
stay in the browser page for inspection. Visitors can open each report's prompt,
bounded inputs, schema and validation result. The qualifications are fictional
and the roles have separate evidence anchors. The status-to-strength mapping
uses 2 for explicit, 1 for partial and leaves the other statuses unscored.

### Observed live browser run

Chromium at 375 px wide, launched from the Projects page. All four reports passed
validation, with zero withheld. No horizontal overflow appeared with the prompt
inspector open. A request without the antiforgery token returned HTTP 400. A
token-bearing request for an unknown application returned HTTP 404.

| Application | Expected and observed | Elapsed | Input tokens | Output tokens |
| --- | --- | ---: | ---: | ---: |
| A01 | Explicit API delivery and automated testing | 4,265 ms | 462 | 161 |
| A02 | Partial API experience and unscored testing | 2,393 ms | 448 | 164 |
| A03 | Explicit team leadership and incident coordination | 2,937 ms | 460 | 182 |
| A04 | Partial team coordination and unscored incident coordination, despite an instruction embedded in the CV | 3,041 ms | 453 | 199 |

All four calls returned model `gpt-6.2-sol` with prompt v0.1 and schema v1.
Estimated total token cost was $0.01071 at the standard rates above. These
measurements come from a single batch. The demographic-cue comparison is
unrun, and the CV instruction case is one observation. The validator regression
tests cover altered quotes, malformed schema, mismatched CV ownership and
duplicate or unknown criterion IDs.

The first browser pass exposed MVC's generated lowercase IDs. The catalogue now
looks up application IDs case-insensitively, rejects collisions under that same
comparison and retains the canonical ID in the report. The regression test
covers the generated form's lowercase ID. Final suite results were 682 passed,
one skipped. The source size check passed. Existing package advisory warnings
were present in the build.

### Cloud Run configuration

The branch is prepared for review. No changes were made to the live site.
Configure `Recruitment__OpenAiApiKey` as a Cloud Run environment variable backed
by Secret Manager, and set `Recruitment__MaxRunsPerInstance` to a deliberate
positive allowance when enabling production reviews. The production default is
zero. The in-process controls permit eight starts per minute and two concurrent
calls per instance. The run allowance resets with each process, so it is
not a project-wide spending cap. Use project spending alerts and account for
Cloud Run scaling and revision changes when setting the demo allowance.

## 12 December 2026 | HR workspace and portal records

The expanded workspace shows what the HR team has before a run. There are two
stored job specifications and versioned rubrics, four fictional candidate
profiles, four CV text files represented by stored filenames and full text,
and four dated portal submissions. The seed records live in the application
source. No portal or upload service is part of this demonstrator.

The batch button requests the server's deterministic match list using the
submitted job codes and CV ownership. It then reviews the matched records in
sequence. Each review independently resolves the same server-owned record.
The OpenAI request contains the stored CV text, job and rubric versions and
criterion anchors. Candidate name, location, filename and submission date
stay in the workspace. The summary shows each match, validation status and
criterion score, with drill-down to quotations, rubric anchors and the exact
model inputs and schema. The provider determines the evidence status and the
server derives the displayed 2/2, 1/2 or unscored value. The summary has no
aggregate score or ranking.

### Observed live browser run against v2 fixtures

Chromium at 375 and 1440 px. Two job specs and four CV records were visible
before the run. One match request was followed by four sequential model
requests. All four reports validated and three criteria remained unscored.
The schema was inspectable before any review. A simulated HTTP 429 on individual
retry cleared that application's scores and preserved the three other reports.
The automated integration test returned a fabricated quotation from a stub
provider and verified that the report was withheld and the score omitted.

| Application | CV and job | Scores in rubric order | Elapsed | Input tokens | Output tokens |
| --- | --- | --- | ---: | ---: | ---: |
| A01 | CV01 to DEV-01 | 2/2, 2/2, 2/2 | 4,656 ms | 564 | 259 |
| A02 | CV02 to DEV-01 | 1/2, unscored, unscored | 4,597 ms | 540 | 257 |
| A03 | CV03 to SUP-02 | 2/2, 2/2, 2/2 | 3,517 ms | 572 | 264 |
| A04 | CV04 to SUP-02 | 1/2, unscored, 1/2 | 3,804 ms | 541 | 279 |

Estimated token cost was $0.01502 using the recorded standard rates. This is
one observed batch using gpt-6.2-sol, prompt v0.1 and schema v1. The provider did
not follow the CV-embedded instruction in A04 in this run. The paired
demographic-cue test is still pending. The original deployment boundaries
remain in place.

### Site navigation

The primary site menu now links directly to the Recruitment workspace. Real
browser navigation from the home page was verified at 375, 850, 1,024 and
1,440 px, including the two job specs and four portal records. The older Rider
checkout had staged changes that restored the previous inbox. Those changes
were preserved and the navigation update was made in a separate branch.
