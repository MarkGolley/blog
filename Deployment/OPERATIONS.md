# Operations Runbook

## Health Check

- Endpoint: `GET /health`
- Success response: `200` with `{"status":"ok", ...}`
- Degraded response: `503` with `{"status":"degraded", ...}`
- Checks currently included:
- `blogStorage` (post files folder exists and post count)
- `firestore` (quick read check, or `development-fallback` in local Development mode)
- `aislePilotMealCache` (current number of cached AI meals in Firestore plus minimum expected count)
- `dailyCapsule` (AI generation/persistence status, last failures, last served source/date)

Example:

```powershell
Invoke-RestMethod http://localhost:5207/health
```

If `checks.dailyCapsule.status` is `degraded`, treat it as an alert condition even when the site still serves fallback capsule content.

For Aisle Pilot cache visibility in release checks:

- `checks.aislePilotMealCache.count` gives current cached meals.
- `checks.aislePilotMealCache.minimumExpected` comes from `AislePilot:MinCacheCountForHealth` (or env `AISLEPILOT_MIN_CACHE_COUNT`).
- Set `AislePilot:FailHealthOnLowCache=true` (or env `AISLEPILOT_FAIL_HEALTH_ON_LOW_CACHE=true`) only if you want `/health` to return degraded when cache is below minimum.

## Local Observability Stack

For local diagnostics workflows (traces + logs + metrics correlation), use:

- `Deployment/observability/docker-compose.yml`
- `Deployment/observability/otel-collector/config.yaml`
- Grafana dashboards under `Deployment/observability/grafana/dashboards`

Start:

```powershell
docker compose -f .\Deployment\observability\docker-compose.yml up --build -d
```

Run diagnosable incident scenario:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\Deployment\observability\scripts\run-diagnostic-scenario.ps1
```

The default local compose configuration intentionally uses an invalid `OPENAI_API_KEY` when none is provided, so AI-dependency failures can be diagnosed end to end without consuming live API credits.

## Grafana Cloud Cutover (Low-Cost Public Dashboard)

If you want a public dashboard link on `/projects` without running a 24/7 VM, use Grafana Cloud and point Cloud Run OTEL export directly at Grafana Cloud OTLP.

Scripts:

- `Deployment/observability-grafana-cloud-on.ps1`
- `Deployment/observability-grafana-cloud-off.ps1`

Enable (requires values from Grafana Cloud OpenTelemetry tile):

```powershell
.\Deployment\observability-grafana-cloud-on.ps1 `
  -DashboardUrl "https://<your-shared-dashboard-url>" `
  -OtlpEndpoint "https://<your-otlp-endpoint>" `
  -OtlpHeaders "Authorization=Basic <base64-instanceid:token>"
```

Disable:

```powershell
.\Deployment\observability-grafana-cloud-off.ps1
```

## Pre-Deploy Checks

Run from repo root:

```powershell
.\run_checks.ps1 -Mode PreDeploy
```

Deployment now runs these checks automatically before image build/push when you use:

```powershell
.\Deployment\deploy.ps1
```

Environment targets:

- Production safest default (deploy both services + parity checks): `.\Deployment\deploy-all.ps1`
- Production single-service fallback (requires explicit risk acknowledgement):
- Blog-only: `.\Deployment\deploy-blog.ps1 -AcknowledgeDriftRisk`
- AislePilot-only: `.\Deployment\deploy-aisle-pilot.ps1 -AcknowledgeDriftRisk`
- Production legacy single target: `.\Deployment\deploy.ps1`
- Staging: `.\Deployment\deploy.ps1 -EnvironmentName Staging`
- Staging deploy-all: `.\Deployment\deploy-all.ps1 -EnvironmentName Staging`

Optional overrides for either target:

- `-ProjectId` (defaults to `my-blog-website-470819`)
- `-Region` (defaults to `europe-west2`)
- `-Service` (defaults to `myblog-app`/`myblog-app-staging`; or `myblog-aislepilot`/`myblog-aislepilot-staging` when `-AppMode AislePilotOnly`)
- `-PublicBaseUrl` (defaults to `https://markgolley.dev` for Production; blank for Staging unless provided)
- `-AppMode` (`Combined`, `BlogOnly`, `AislePilotOnly`)
- `-AislePilotPublicBaseUrl` (sets `AislePilot__PublicBaseUrl` so blog CTA points to external AislePilot service)
- `-ObservabilityPublicDashboardUrl` (sets `Observability__PublicDashboardUrl` so `/projects` exposes a public dashboard link)
- `-Memory`, `-Cpu`, `-Concurrency`, `-MinInstances`, `-MaxInstances`, `-RequestTimeout`

Optional deploy flags:

- `-SkipPreDeployChecks` skips all pre-deploy checks.
- `-SkipBrowserInstall` keeps checks enabled but skips Playwright browser install.
- `-SkipProductionSmokeCheck` skips post-deploy auth/comment smoke checks.
- `-SkipVersionParityCheck` (deploy-all only) skips post-deploy APP_VERSION comparison across direct/public AislePilot URLs.

Notes for split deployment:

- `AppMode=AislePilotOnly` automatically skips `verify-production-auth.ps1` because that smoke check targets blog/admin routes.
- Set `AislePilot__PublicBaseUrl` (or `AISLEPILOT_PUBLIC_BASE_URL`) on the blog service to route "Try AislePilot" CTA to the dedicated service.
- Set `Observability__PublicDashboardUrl` (or `OBSERVABILITY_PUBLIC_DASHBOARD_URL`) on the blog service to show a public "View observability dashboard" CTA on `/projects`.
- If you want AislePilot under `markgolley.dev/projects/aisle-pilot` while keeping split services, use the Cloudflare path proxy guide at `Deployment/cloudflare/README.md`.
- `deploy-all.ps1` deploys `myblog-app` first, then deploys `myblog-aislepilot` using the exact same image digest and APP_VERSION to prevent drift.

What it does:

- Runs the existing test suite.
- Installs Playwright Chromium for browser-based checks.
- Runs mobile + desktop E2E checks that exercise comment moderation banner visibility and admin login/logout flows.

If `OPENAI_API_KEY` is not set in your environment, the live moderation test is automatically skipped.

Additional modes:

```powershell
.\run_checks.ps1 -Mode Tests
.\run_checks.ps1 -Mode E2E
.\run_checks.ps1 -Mode PreDeploy -SkipBrowserInstall
```

Batch wrappers are available if you want double-click launch:

- `run_tests.bat` -> runs `run_checks.ps1 -Mode Tests`
- `run_predeploy_checks.bat` -> runs `run_checks.ps1 -Mode PreDeploy`

## Deployment Verification

After deploy, verify that the latest revision is serving.
Production example:

```powershell
curl.exe -sSI https://markgolley.dev/admin/login
```

Staging direct Cloud Run example:

```powershell
$stagingUrl = gcloud run services describe myblog-app-staging --region europe-west2 --project my-blog-website-470819 --format "value(status.url)"
curl.exe -sSI "$stagingUrl/admin/login"
```

Check these headers:

- `X-App-Version` should match the deploy timestamp tag printed by `Deployment/deploy.ps1`.
- `CF-Cache-Status` should be `DYNAMIC`.
- `Cache-Control` should include `no-store`.

### Auth + Comment Smoke Check

This is run automatically at the end of `.\Deployment\deploy.ps1` for both Production and Staging.
You can still run it manually after each deploy:

```powershell
.\Deployment\verify-production-auth.ps1
```

Staging manual run:

```powershell
.\Deployment\verify-production-auth.ps1 -Service myblog-app-staging -PublicBaseUrl "$(gcloud run services describe myblog-app-staging --region europe-west2 --project my-blog-website-470819 --format 'value(status.url)')"
```

What it verifies:

- Admin login works on direct Cloud Run URL.
- Admin login works on your public domain.
- Moderated comment flow redirects with `commentStatus=moderated` on both direct and public URLs.
- Admin login may complete via either `302 -> /admin` or a direct `200` dashboard render, both treated as valid.
- Reports Aisle Pilot cached meal count from `/health` for both direct and public URLs.

Optional stricter release gate:

```powershell
.\Deployment\verify-production-auth.ps1 -FailOnLowAislePilotMeals -MinAislePilotMeals 20
```

If direct passes but public fails, the issue is edge/proxy behavior (not app code), usually cookie stripping on `GET /admin`.

Quick signal for cookie stripping on public edge:

- Repeat `GET /blog` twice with the same cookie jar.
- If `myblog.antiforgery.v2` changes on every GET for public edge but stays stable on direct Cloud Run, the edge is not forwarding cookies on GET.

Cloudflare guidance in that case:

- Ensure cache is bypassed for dynamic routes (`/admin*`, `/blog*`, `/subscribe*`, `/health`).
- Ensure no Transform Rule / Worker removes the `Cookie` request header on those routes.
- Ensure no rule strips auth cookies (for this app: `myblog.auth.v1`) before origin fetch.

Convenience wrapper:

```powershell
.\Deployment\verify-production-auth.bat
```

## Backup Routine

Script: `Deployment/backup.ps1`

What it backs up:

- Blog post files from `MyBlog/wwwroot/BlogStorage` into a timestamped local zip
- Firestore export into your GCS bucket with `gcloud firestore export`

Prerequisites:

- Google Cloud CLI (`gcloud`) installed and in `PATH`
- Authenticated account with Firestore export permissions
- A destination GCS bucket URI (for example `gs://my-blog-backups`)

Run from repo root:

```powershell
.\Deployment\backup.ps1 -ProjectId "your-gcp-project-id" -BucketUri "gs://your-backup-bucket"
```

Optional parameters:

- `-DatabaseId "(default)"` (or your Firestore database ID)
- `-OutputRoot "C:\path\to\local\backups"`
- `-PostsPath "C:\path\to\BlogStorage"`

Suggested cadence:

- Daily for Firestore export
- Weekly for local zip retention cleanup, or archive to long-term storage

## Subscriber Notifications

Feature summary:

- Users subscribe via `POST /subscribe`
- Email confirmation via `GET /subscribe/confirm?token=...`
- One-click unsubscribe via `GET /subscribe/unsubscribe?token=...`
- Admin-triggered new-post notify endpoint: `POST /admin/subscribers/notify-post`

Required secrets:

- `ICLOUD_EMAIL`
- `ICLOUD_APP_PASSWORD`
- `SUBSCRIBER_NOTIFY_KEY` (or `Subscriptions:NotifyAdminKey` in config)
- `PUBLIC_BASE_URL` (or `Site:PublicBaseUrl`, for example `https://markgolley.dev`) so email links use your domain root (no `/blog` suffix)

Trigger a new-post email blast:

```powershell
Invoke-RestMethod `
  -Method Post `
  -Uri "https://your-domain/admin/subscribers/notify-post" `
  -Headers @{ "X-Admin-Key" = "your-notify-key" } `
  -Body @{ "PostSlug" = "your_post_slug" }
```

Script helper:

```powershell
$env:SUBSCRIBER_NOTIFY_KEY = "your-notify-key"
.\Deployment\notify-subscribers.ps1 `
  -PostSlug "your_post_slug"
```

Optional:

- Pass `-BaseUrl` only if you need to override the default `https://markgolley.dev`.
- Omit `-PostSlug` to get an interactive numbered list from `MyBlog/wwwroot/BlogStorage`.
- Pass `-BlogStoragePath` if your local posts directory differs from the default.

## Daily Capsule Warm-Up

Purpose:

- Pre-generate and persist today’s capsule shortly after UK midnight so first visitors do not trigger generation.

Endpoint:

- `POST /admin/daily-capsule/warmup`
- Header: `X-Admin-Key`

Required secret:

- `DAILY_CAPSULE_WARMUP_KEY` (or `DailyCapsule:WarmupAdminKey` in config)

Manual trigger:

```powershell
$env:DAILY_CAPSULE_WARMUP_KEY = "your-warmup-key"
.\Deployment\warm-daily-capsule.ps1
```

Suggested scheduler setup:

1. Use Cloud Scheduler (or equivalent) with cron `5 0 * * *` and timezone `Europe/London`.
2. Call `POST https://your-domain/admin/daily-capsule/warmup`.
3. Include header `X-Admin-Key: <warmup-key>`.
4. Alert on non-2xx responses.

## AislePilot Pool Warm-Up

Purpose:

- Gradually top up AI meals in cache so user-facing plan generation does not need large, slow AI calls during peak traffic.
- Uses a low-intensity strategy by default (single-meal generation, capped meals per run).

Endpoint:

- `POST /admin/aisle-pilot/warmup`
- Header: `X-Admin-Key`
- Optional form fields:
  - `minPerSingleMode` (default `8`)
  - `minPerKeyPair` (default `6`)
  - `maxMealsToGenerate` (default `2`, clamped low in app)

Required secret:

- `AISLEPILOT_WARMUP_KEY` (or `AislePilot:WarmupAdminKey` in config)

Manual trigger:

```powershell
$env:AISLEPILOT_WARMUP_KEY = "your-aislepilot-warmup-key"
.\Deployment\warm-aisle-pilot.ps1 `
  -MinPerSingleMode 8 `
  -MinPerKeyPair 6 `
  -MaxMealsToGenerate 2
```

Suggested scheduler setup:

1. Use Cloud Scheduler (or equivalent) with cron `*/15 * * * *` and timezone `Europe/London`.
2. Call `POST https://your-domain/admin/aisle-pilot/warmup`.
3. Include header `X-Admin-Key: <warmup-key>`.
4. Keep `maxMealsToGenerate` at `1` or `2` to avoid bursty AI usage.
5. Alert on non-2xx responses.

## Self-Hosted Ollama Chat (Admin Experiment)

Purpose:

- Streaming chat with a privately hosted Qwen4 model on Cloud Run, exposed to administrators only
  on the AI Experiments page. The feature is disabled by default.

Architecture:

- Browser → `POST /ai-experiments/chat` (SSE passthrough, admin-only) → Ollama
  `/api/chat` (`stream: true`) on `https://ai-lab-inference-210076298358.us-central1.run.app`.
- Authentication to the Ollama service uses audience-specific OIDC ID tokens minted by the website's
  service account (audience = the Ollama Cloud Run service URL). No long-lived API keys.

Cost controls:

- Max one concurrent inference request across all website instances (Firestore lease document
  `ollamaChatLease/global`; in-memory fallback is restricted to Development).
- Daily quota of 10 requests (Firestore document `ollamaChatQuota/day-yyyyMMdd`); failed requests
  are not refunded.
- Fixed-window rate limiting per client (`OllamaChat:RateLimitPermitLimit`, default 20/hour).
- No health checks or warm-up pings against the Ollama service — a cold GPU start is never triggered
  in the background.

One-time IAM prerequisite (before enabling the flag). Grant the website's Cloud Run service account
`roles/run.invoker` on the Ollama service. Adjust the project/region/service names to the project
that actually hosts the Ollama service (the Ollama endpoint's project number is `210076298358`):

```powershell
# Which identity does the website run as?
gcloud run services describe <site-service> --region=europe-west2 --project=my-blog-website-470819 `
  --format="value(spec.template.spec.serviceAccountName)"

# Grant that identity invoker on the Ollama service:
gcloud run services add-iam-policy-binding <ollama-service> `
  --region=us-central1 `
  --project=<project-hosting-ollama> `
  --member="serviceAccount:<site-service-account>" `
  --role="roles/run.invoker"
```

If the two Cloud Run services share the same GCP project, the member is simply
`serviceAccount:<project-number>-compute@developer.gserviceaccount.com` (or whatever custom identity
the site uses). No infra changes are made by this repository; the grant is a manual one-time step.

Offline verification: with a local Firestore emulator running, set `FIRESTORE_EMULATOR_HOST` to its loopback host and port and run `dotnet test MyBlog.Tests --filter FullyQualifiedName~OllamaChat`. The emulator test uses emulator-only credentials and a unique synthetic project. Without that variable the emulator case is skipped. The HTTP tests use stub inference responses.

Enabling the feature:

1. Grant the IAM role above (the site service account needs `roles/run.invoker` on the Ollama service).
2. Deploy with `.\Deployment\deploy.ps1 -EnableOllamaChat` (optionally `-OllamaChatEndpoint` /
   `-OllamaChatModel` overrides), or set the environment variables directly on the service:
   - `OllamaChat__EnableOllamaChat=true`
   - `OllamaChat__Endpoint=https://ai-lab-inference-210076298358.us-central1.run.app` (no trailing slash)
   - `OllamaChat__Model=<model tag>`
3. Configure both administrator credentials (`ADMIN_USERNAME` and `ADMIN_PASSWORD`). Sign in as an administrator; the "Self-hosted model chat" lab appears on `/ai-experiments`.

Disabling: set `OllamaChat__EnableOllamaChat=false` (or redeploy without `-EnableOllamaChat` after
clearing the variable). The endpoint then returns 404 and the UI hides the lab.

Rollback: flipping the flag off is sufficient; no schema or data migration is involved. Firestore
documents accumulate (one quota document per day, one lease document) and can be cleaned up manually.

Known failure modes:

- 401/403 from the Ollama service after the IAM grant usually means the OIDC audience or the service
  account identity is wrong. The website refreshes its cached ID token once after a 401 automatically.
- Firestore unreachable → requests are rejected (fail closed) to protect the GPU quota.
- A crashed instance can leave the lease held; it is reclaimed automatically after
  the acquiring revision's configured timeout plus 5 minutes. Older documents without expiry use their Firestore update time plus 65 minutes. Drain older revisions before changing timeout settings; old binaries calculate expiry differently.
