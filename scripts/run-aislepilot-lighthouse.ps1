[CmdletBinding()]
param([switch]$SkipInstall)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$chromeProcess = $null
$chromeProfile = $null
$tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
Push-Location $repoRoot
try {
    if (-not $SkipInstall) {
        npm ci
        if ($LASTEXITCODE -ne 0) { throw "npm ci failed with exit code $LASTEXITCODE." }
    }
    $playwrightChrome = Get-ChildItem -LiteralPath "$env:LOCALAPPDATA\ms-playwright" `
        -Filter "chrome.exe" -Recurse -ErrorAction SilentlyContinue |
        Select-Object -First 1 -ExpandProperty FullName
    $chromeCandidates = @(
        "$env:ProgramFiles\Google\Chrome\Application\chrome.exe",
        "${env:ProgramFiles(x86)}\Google\Chrome\Application\chrome.exe",
        "$env:LOCALAPPDATA\Google\Chrome\Application\chrome.exe",
        $playwrightChrome,
        "$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe",
        "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe"
    )
    $chromePath = $chromeCandidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if (-not $chromePath) { throw "Chrome or Edge is required for Lighthouse CI." }
    $env:CHROME_PATH = $chromePath
    $env:ASPNETCORE_ENVIRONMENT = "Development"
    $env:AislePilot__EnableAiGeneration = "false"
    $env:PORT = "5087"

    # Chrome assigns the port. Attaching to this browser leaves process and profile cleanup to this script.
    $chromeProfile = Join-Path $tempRoot ("aislepilot-lighthouse-" + [Guid]::NewGuid().ToString("N"))
    $chromeProcess = Start-Process -FilePath $chromePath -WindowStyle Hidden -PassThru -ArgumentList @(
        "--headless=new",
        "--remote-debugging-address=127.0.0.1",
        "--remote-debugging-port=0",
        "--no-first-run",
        "--disable-background-networking",
        "--disable-extensions",
        "--user-data-dir=`"$chromeProfile`"",
        "about:blank"
    )
    $activePortFile = Join-Path $chromeProfile "DevToolsActivePort"
    $debugPort = 0
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    do {
        if ($chromeProcess.HasExited) { throw "Lighthouse browser exited during startup." }
        $portLines = @(Get-Content -LiteralPath $activePortFile -ErrorAction SilentlyContinue)
        if ($portLines.Count -ge 2 -and [int]::TryParse($portLines[0], [ref]$debugPort)) { break }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $deadline)
    if ($debugPort -le 0) { throw "Lighthouse browser did not publish a DevTools port." }

    npm run lighthouse:mobile -- "--collect.settings.port=$debugPort"
    if ($LASTEXITCODE -ne 0) { throw "Mobile Lighthouse CI failed with exit code $LASTEXITCODE." }
    npm run lighthouse:desktop -- "--collect.settings.port=$debugPort"
    if ($LASTEXITCODE -ne 0) { throw "Desktop Lighthouse CI failed with exit code $LASTEXITCODE." }
    & "$PSScriptRoot\check-lighthouse-third-parties.ps1" -ReportRoot (Join-Path $repoRoot "artifacts/lighthouse")
}
finally {
    if ($chromeProcess -and -not $chromeProcess.HasExited) {
        Stop-Process -Id $chromeProcess.Id -Force -ErrorAction SilentlyContinue
        [void]$chromeProcess.WaitForExit(5000)
    }
    if ($chromeProfile) {
        $resolvedProfile = [IO.Path]::GetFullPath($chromeProfile)
        if ($resolvedProfile.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase) -and
            (Split-Path -Leaf $resolvedProfile) -match '^aislepilot-lighthouse-[a-f0-9]{32}$') {
            for ($attempt = 0; $attempt -lt 5 -and (Test-Path -LiteralPath $resolvedProfile); $attempt++) {
                Remove-Item -LiteralPath $resolvedProfile -Recurse -Force -ErrorAction SilentlyContinue
                if (Test-Path -LiteralPath $resolvedProfile) { Start-Sleep -Milliseconds 300 }
            }
            if (Test-Path -LiteralPath $resolvedProfile) {
                Write-Warning "Could not remove the temporary Lighthouse profile: $resolvedProfile"
            }
        }
    }
    Pop-Location
}
