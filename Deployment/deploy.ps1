[CmdletBinding()]
param(
    [ValidateSet("Production", "Staging")]
    [string]$EnvironmentName = "Production",
    [ValidateSet("Combined", "BlogOnly", "AislePilotOnly")]
    [string]$AppMode = "Combined",
    [string]$ProjectId = "my-blog-website-470819",
    [string]$Region = "europe-west2",
    [string]$Service = "",
    [string]$PublicBaseUrl = "",
    [string]$AislePilotPublicBaseUrl = "",
    [string]$ObservabilityPublicDashboardUrl = "",
    [string]$OllamaChatEndpoint = "",
    [string]$OllamaChatModel = "",
    [switch]$EnableOllamaChat,
    [string]$Memory = "256Mi",
    [string]$Cpu = "0.25",
    [int]$Concurrency = 1,
    [int]$MinInstances = 0,
    [int]$MaxInstances = 1,
    [string]$RequestTimeout = "10m",
    [switch]$UseLegacyDockerBuilder,
    [switch]$SkipPreDeployChecks,
    [switch]$SkipBrowserInstall,
    [switch]$FullPreDeployE2E,
    [switch]$SkipAislePilotSmokeCheck,
    [switch]$SkipProductionSmokeCheck,
    [int]$DockerStartupTimeoutSeconds = 120
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

function Invoke-External {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Label,
        [Parameter(Mandatory = $true)]
        [string]$Command,
        [Parameter(Mandatory = $false)]
        [string[]]$Arguments = @()
    )

    Write-Host "==> $Label"
    & $Command @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "$Label failed with exit code $LASTEXITCODE."
    }
}

function Test-DockerReady {
    $previousErrorActionPreference = $ErrorActionPreference
    try {
        # Docker may emit benign warnings on stderr even when the daemon is ready.
        # We rely on exit code here and suppress stderr so warnings don't abort deploy.
        $ErrorActionPreference = "Continue"
        & docker info 2> $null > $null
        return $LASTEXITCODE -eq 0
    }
    finally {
        $ErrorActionPreference = $previousErrorActionPreference
    }
}

function Ensure-DockerRunning {
    param(
        [Parameter(Mandatory = $true)]
        [int]$TimeoutSeconds
    )

    if (Test-DockerReady) {
        return
    }

    Write-Host "Docker daemon is not ready. Attempting to start Docker Desktop..."

    $dockerDesktopProcess = Get-Process -Name "Docker Desktop" -ErrorAction SilentlyContinue
    if (-not $dockerDesktopProcess) {
        $candidatePaths = @(
            "$env:ProgramFiles\Docker\Docker\Docker Desktop.exe",
            "$env:ProgramFiles(x86)\Docker\Docker\Docker Desktop.exe",
            "$env:LocalAppData\Docker\Docker Desktop.exe"
        ) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) -and (Test-Path $_) }

        if ($candidatePaths.Count -eq 0) {
            throw "Docker is not ready and Docker Desktop was not found. Start Docker Desktop manually, then rerun deploy."
        }

        Start-Process -FilePath $candidatePaths[0] | Out-Null
    }

    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        Start-Sleep -Seconds 3
        if (Test-DockerReady) {
            Write-Host "Docker is ready."
            return
        }
    }

    throw "Docker did not become ready within $TimeoutSeconds seconds. Check Docker Desktop and rerun deploy."
}

function Invoke-AislePilotMealImageSmokeCheck {
    param(
        [Parameter(Mandatory = $true)]
        [string]$BaseUrl
    )

    $normalizedBaseUrl = $BaseUrl.Trim().TrimEnd("/")
    if ([string]::IsNullOrWhiteSpace($normalizedBaseUrl)) {
        throw "AislePilot smoke check base URL is empty."
    }

    $mealImagesUrl = "$normalizedBaseUrl/projects/aisle-pilot/meal-images?mealNames=Egg%20fried%20rice"
    Write-Host "==> Running AislePilot meal image smoke check"
    Write-Host "    URL: $mealImagesUrl"

    $payload = Invoke-RestMethod -Method Get -Uri $mealImagesUrl -TimeoutSec 45
    if ($null -eq $payload) {
        throw "AislePilot meal image smoke check failed: empty response payload."
    }

    $images = @($payload.images)
    if ($images.Count -eq 0) {
        throw "AislePilot meal image smoke check failed: response did not include images."
    }

    $imageUrl = [string]$images[0].imageUrl
    if ([string]::IsNullOrWhiteSpace($imageUrl)) {
        throw "AislePilot meal image smoke check failed: imageUrl was blank."
    }

    if ($imageUrl.StartsWith("/projects/aisle-pilot/images/", [System.StringComparison]::OrdinalIgnoreCase)) {
        Write-Host "AislePilot smoke check passed. imageUrl='$imageUrl'"
        return
    }

    if ($imageUrl.StartsWith("http://", [System.StringComparison]::OrdinalIgnoreCase) -or
        $imageUrl.StartsWith("https://", [System.StringComparison]::OrdinalIgnoreCase)) {
        Write-Host "AislePilot smoke check passed with absolute URL. imageUrl='$imageUrl'"
        return
    }

    throw "AislePilot meal image smoke check failed: unexpected imageUrl '$imageUrl'. Expected '/projects/aisle-pilot/images/...' or absolute URL."
}

function Resolve-DeploymentTarget {
    param(
        [Parameter(Mandatory = $true)]
        [string]$EnvironmentName,
        [Parameter(Mandatory = $true)]
        [string]$AppMode,
        [Parameter(Mandatory = $false)]
        [string]$Service,
        [Parameter(Mandatory = $false)]
        [string]$PublicBaseUrl
    )

    $normalizedEnvironment = $EnvironmentName.Trim().ToLowerInvariant()

    switch ($normalizedEnvironment) {
        "production" {
            $defaultService = if ($AppMode -eq "AislePilotOnly") { "myblog-aislepilot" } else { "myblog-app" }
            $defaultPublicBaseUrl = if ($AppMode -eq "AislePilotOnly") { "" } else { "https://markgolley.dev" }
            $aspNetCoreEnvironment = "Production"
        }
        "staging" {
            $defaultService = if ($AppMode -eq "AislePilotOnly") { "myblog-aislepilot-staging" } else { "myblog-app-staging" }
            $defaultPublicBaseUrl = ""
            $aspNetCoreEnvironment = "Staging"
        }
        default {
            throw "Unsupported EnvironmentName '$EnvironmentName'."
        }
    }

    $effectiveService = if ([string]::IsNullOrWhiteSpace($Service)) { $defaultService } else { $Service.Trim() }
    $effectivePublicBaseUrl = if ([string]::IsNullOrWhiteSpace($PublicBaseUrl)) { $defaultPublicBaseUrl } else { $PublicBaseUrl.Trim() }

    [PSCustomObject]@{
        EnvironmentName      = if ($normalizedEnvironment -eq "staging") { "Staging" } else { "Production" }
        AspNetCoreEnvironment = $aspNetCoreEnvironment
        Service              = $effectiveService
        PublicBaseUrl        = $effectivePublicBaseUrl
    }
}

$deploymentTarget = Resolve-DeploymentTarget `
    -EnvironmentName $EnvironmentName `
    -AppMode $AppMode `
    -Service $Service `
    -PublicBaseUrl $PublicBaseUrl

$tag = "{0}-{1}" -f $deploymentTarget.EnvironmentName.ToLowerInvariant(), (Get-Date -Format "yyyyMMdd-HHmmss")
$image = "gcr.io/$ProjectId/$($deploymentTarget.Service):$tag"
$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")

Push-Location $repoRoot
try {
    if (-not $SkipPreDeployChecks) {
        $checkArgs = @(
            "-NoProfile",
            "-ExecutionPolicy", "Bypass",
            "-File", (Join-Path $repoRoot "run_checks.ps1"),
            "-Mode", "PreDeploy"
        )

        if ($SkipBrowserInstall) {
            $checkArgs += "-SkipBrowserInstall"
        }
        if ($FullPreDeployE2E) {
            $checkArgs += "-FullPreDeployE2E"
        }

        Invoke-External `
            -Label "Running pre-deploy checks" `
            -Command "powershell" `
            -Arguments $checkArgs
    }
    else {
        Write-Host "Skipping pre-deploy checks because -SkipPreDeployChecks was provided."
    }

    Ensure-DockerRunning -TimeoutSeconds $DockerStartupTimeoutSeconds

    $previousBuildkit = $env:DOCKER_BUILDKIT
    $buildkitValue = if ($UseLegacyDockerBuilder) { "0" } else { "1" }
    $env:DOCKER_BUILDKIT = $buildkitValue
    if ($UseLegacyDockerBuilder) {
        Write-Host "Using legacy Docker builder (DOCKER_BUILDKIT=0)."
    }
    else {
        Write-Host "Using Docker BuildKit (DOCKER_BUILDKIT=1)."
    }
    Invoke-External `
        -Label "Building Docker image" `
        -Command "docker" `
        -Arguments @("build", "-t", $image, ".")

    if ($null -eq $previousBuildkit) {
        Remove-Item Env:DOCKER_BUILDKIT -ErrorAction SilentlyContinue
    }
    else {
        $env:DOCKER_BUILDKIT = $previousBuildkit
    }

    Invoke-External `
        -Label "Pushing Docker image to GCR" `
        -Command "docker" `
        -Arguments @("push", $image)

    $envVars = @(
        "APP_VERSION=$tag",
        "ASPNETCORE_ENVIRONMENT=$($deploymentTarget.AspNetCoreEnvironment)",
        "App__Mode=$AppMode"
    )

    if (-not [string]::IsNullOrWhiteSpace($deploymentTarget.PublicBaseUrl)) {
        $envVars += "Site__PublicBaseUrl=$($deploymentTarget.PublicBaseUrl)"
    }
    if (-not [string]::IsNullOrWhiteSpace($AislePilotPublicBaseUrl)) {
        $envVars += "AislePilot__PublicBaseUrl=$($AislePilotPublicBaseUrl.Trim())"
    }
    if (-not [string]::IsNullOrWhiteSpace($ObservabilityPublicDashboardUrl)) {
        $envVars += "Observability__PublicDashboardUrl=$($ObservabilityPublicDashboardUrl.Trim())"
    }
    if (-not [string]::IsNullOrWhiteSpace($OllamaChatEndpoint)) {
        # Trim the trailing slash so the OIDC audience matches the Cloud Run service URL exactly.
        $envVars += "OllamaChat__Endpoint=$($OllamaChatEndpoint.Trim().TrimEnd('/'))"
    }
    if (-not [string]::IsNullOrWhiteSpace($OllamaChatModel)) {
        $envVars += "OllamaChat__Model=$($OllamaChatModel.Trim())"
    }
    if ($EnableOllamaChat) {
        $envVars += "OllamaChat__EnableOllamaChat=true"
    }

    $envVarsArgument = [string]::Join(",", $envVars)

    Invoke-External `
        -Label "Deploying to Cloud Run ($($deploymentTarget.EnvironmentName))" `
        -Command "gcloud" `
        -Arguments @(
            "run", "deploy", $deploymentTarget.Service,
            "--image", $image,
            "--region", $Region,
            "--project", $ProjectId,
            "--platform", "managed",
            "--allow-unauthenticated",
            "--update-env-vars", $envVarsArgument,
            "--labels", "environment=$($deploymentTarget.EnvironmentName.ToLowerInvariant())",
            "--memory=$Memory",
            "--cpu=$Cpu",
            "--concurrency=$Concurrency",
            "--min-instances=$MinInstances",
            "--max-instances=$MaxInstances",
            "--timeout", $RequestTimeout
        )

    $resolvedDirectBaseUrl = & gcloud run services describe $deploymentTarget.Service --region $Region --project $ProjectId --format "value(status.url)"
    if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($resolvedDirectBaseUrl)) {
        throw "Unable to resolve Cloud Run service URL after deploy."
    }
    $resolvedDirectBaseUrl = $resolvedDirectBaseUrl.Trim().TrimEnd("/")

    if (-not $SkipAislePilotSmokeCheck -and $AppMode -ne "BlogOnly") {
        $aislePilotSmokeBaseUrl = if ([string]::IsNullOrWhiteSpace($deploymentTarget.PublicBaseUrl)) {
            $resolvedDirectBaseUrl
        }
        else {
            $deploymentTarget.PublicBaseUrl
        }

        Invoke-AislePilotMealImageSmokeCheck -BaseUrl $aislePilotSmokeBaseUrl
    }
    elseif ($AppMode -eq "BlogOnly") {
        Write-Host "Skipping AislePilot meal image smoke check for AppMode=BlogOnly."
    }
    else {
        Write-Host "Skipping AislePilot meal image smoke check because -SkipAislePilotSmokeCheck was provided."
    }

    $skipAuthSmokeChecks = $SkipProductionSmokeCheck -or $AppMode -eq "AislePilotOnly"
    if (-not $skipAuthSmokeChecks) {
        $smokePublicBaseUrl = $deploymentTarget.PublicBaseUrl
        if ([string]::IsNullOrWhiteSpace($smokePublicBaseUrl)) {
            $smokePublicBaseUrl = $resolvedDirectBaseUrl
            Write-Host "PublicBaseUrl not provided for $($deploymentTarget.EnvironmentName). Using direct Cloud Run URL for smoke checks: $smokePublicBaseUrl"
        }

        Invoke-External `
            -Label "Running auth smoke checks ($($deploymentTarget.EnvironmentName))" `
            -Command "powershell" `
            -Arguments @(
                "-NoProfile",
                "-ExecutionPolicy", "Bypass",
                "-File", (Join-Path $repoRoot "Deployment\verify-production-auth.ps1"),
                "-PublicBaseUrl", $smokePublicBaseUrl,
                "-ProjectId", $ProjectId,
                "-Service", $deploymentTarget.Service,
                "-Region", $Region
            )
    }
    elseif ($AppMode -eq "AislePilotOnly" -and -not $SkipProductionSmokeCheck) {
        Write-Host "Skipping auth smoke checks for AppMode=AislePilotOnly (auth script targets blog/admin routes)."
    }
    else {
        Write-Host "Skipping auth smoke checks because -SkipProductionSmokeCheck was provided."
    }

    Write-Host "Environment: $($deploymentTarget.EnvironmentName)"
    Write-Host "App mode: $AppMode"
    Write-Host "Service: $($deploymentTarget.Service)"
    Write-Host "Deployed image: $image"
    Write-Host "APP_VERSION set to: $tag"
}
finally {
    Pop-Location
}
