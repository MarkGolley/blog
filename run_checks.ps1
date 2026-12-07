[CmdletBinding()]
param(
    [ValidateSet("Tests", "E2E", "Lighthouse", "PreDeploy", "ModerationEval")]
    [string]$Mode = "PreDeploy",
    [ValidateSet("Debug", "Release")]
    [string]$Configuration,
    [switch]$SkipBrowserInstall,
    [switch]$FullPreDeployE2E,
    [string]$ModerationDataset = "docs/ai-moderation-v2/datasets/smoke-v1.json",
    [string]$ModerationLabel = "smoke-v1"
)

$ErrorActionPreference = "Stop"

if (-not $Configuration) {
    $Configuration = if ($Mode -eq "PreDeploy") { "Release" } else { "Debug" }
}

function Invoke-Step {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Name,
        [Parameter(Mandatory = $true)]
        [scriptblock]$Action
    )

    Write-Host ""
    Write-Host "==> $Name"
    & $Action
    if ($LASTEXITCODE -ne 0) {
        throw "Step failed: $Name"
    }
}

function Stop-LocalMyBlogHosts {
    $myBlogHostProcesses = Get-CimInstance Win32_Process |
        Where-Object {
            $_.Name -eq "dotnet.exe" -and
            (
                ($_.CommandLine -match "\\MyBlog\\bin\\(Debug|Release)\\net\\d+\\.\\d+\\MyBlog\\.dll") -or
                ($_.CommandLine -match "run --project\\s+.*MyBlog[\\\\/]MyBlog\\.csproj")
            )
        }

    if (-not $myBlogHostProcesses) {
        return
    }

    $processIds = $myBlogHostProcesses | Select-Object -ExpandProperty ProcessId
    Write-Host "Stopping local MyBlog host process(es): $($processIds -join ', ')"
    $processIds | ForEach-Object { Stop-Process -Id $_ -Force -ErrorAction SilentlyContinue }
}

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
Push-Location $root

try {
    $testProject = "MyBlog.Tests\MyBlog.Tests.csproj"
    $hasOpenAiKey = -not [string]::IsNullOrWhiteSpace($env:OPENAI_API_KEY)

    Invoke-Step -Name "Checking source file sizes" -Action {
        powershell -NoProfile -ExecutionPolicy Bypass -File ".\scripts\check-oversized-files.ps1" `
            -RepoRoot $root `
            -AllowListPath ".\scripts\oversized-files-allowlist.txt"
    }

    Invoke-Step -Name "Checking AislePilot asset budgets" -Action {
        powershell -NoProfile -ExecutionPolicy Bypass -File ".\scripts\check-aislepilot-asset-budgets.ps1" -RepoRoot $root
    }

    if ($Mode -eq "Tests" -or $Mode -eq "PreDeploy") {
        Stop-LocalMyBlogHosts

        Invoke-Step -Name "Testing Ollama chat stream rendering" -Action {
            & node --test scripts/tests/ollama-chat-stream.test.cjs
        }

        Invoke-Step -Name "Testing deployment version probe" -Action {
            powershell -NoProfile -ExecutionPolicy Bypass -File ".\Deployment\tests\app-version-probe.tests.ps1"
        }

        $testFilter = "Category!=E2E"
        if (-not $hasOpenAiKey) {
            Write-Host "OPENAI_API_KEY is not set. Skipping live moderation test (AIModerationServiceLiveTests)."
            $testFilter += "&FullyQualifiedName!~AIModerationServiceLiveTests"
        } else {
            Write-Host "OPENAI_API_KEY detected. Live moderation test is enabled."
        }

        Invoke-Step -Name "Running automated tests ($Configuration)" -Action {
            dotnet test $testProject --configuration $Configuration --filter $testFilter
        }
    }

    if ($Mode -eq "E2E" -or $Mode -eq "PreDeploy") {
        Stop-LocalMyBlogHosts

        Invoke-Step -Name "Building test project for Playwright tooling" -Action {
            dotnet build $testProject --configuration $Configuration
        }

        if (-not $SkipBrowserInstall) {
            Invoke-Step -Name "Installing Playwright Chromium browser" -Action {
                powershell -NoProfile -ExecutionPolicy Bypass -File ".\MyBlog.Tests\bin\${Configuration}\net10.0\playwright.ps1" install chromium
            }
        } else {
            Write-Host "Skipping Playwright browser install because -SkipBrowserInstall was provided."
        }

        Invoke-Step -Name "Running browser E2E checks (desktop + mobile)" -Action {
            $env:RUN_PLAYWRIGHT_E2E = "1"
            $e2eFilter = "Category=E2E"
            if ($Mode -eq "PreDeploy" -and -not $FullPreDeployE2E) {
                $e2eFilter = "Category=E2ESmoke"
                Write-Host "Running Playwright smoke subset for pre-deploy checks. Use -FullPreDeployE2E for the full E2E suite."
            }

            dotnet test $testProject --configuration $Configuration --filter $e2eFilter
        }
    }

    if ($Mode -eq "Lighthouse" -or $Mode -eq "PreDeploy") {
        Stop-LocalMyBlogHosts
        Invoke-Step -Name "Running AislePilot Lighthouse budgets (mobile + desktop)" -Action {
            powershell -NoProfile -ExecutionPolicy Bypass -File ".\scripts\run-aislepilot-lighthouse.ps1"
        }
    }

    if ($Mode -eq "ModerationEval") {
        Invoke-Step -Name "Running AI moderation smoke diagnostics" -Action {
            dotnet run --project "MyBlog.ModerationEval" -- --dataset $ModerationDataset --label $ModerationLabel
        }
    }

    Write-Host ""
    Write-Host "All requested checks passed."
}
finally {
    Pop-Location
}
