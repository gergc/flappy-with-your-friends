param(
    [string]$Version,
    [switch]$SkipDocker
)
$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

# 1. Build server + tests.
dotnet build flappy.sln -c Release
if ($LASTEXITCODE -ne 0) { throw "build failed" }

# 2. Pre-render the web client's audio assets (same synth the desktop client
#    used; idempotent — safe to run every build).
$wwwroot = Join-Path $PSScriptRoot "FlappyServer\wwwroot"
dotnet run --project FlappyServer -c Release --no-build -- --render-assets $wwwroot
if ($LASTEXITCODE -ne 0) { throw "asset render failed" }

# 3. Run the test suite (includes a live two-client WebSocket lobby test
#    on a random port).
dotnet run --project FlappyTest -c Release --no-build
if ($LASTEXITCODE -ne 0) { throw "tests failed" }

# 4. Docker image for unRAID (skipped when docker isn't installed or -SkipDocker).
if (-not $SkipDocker -and (Get-Command docker -ErrorAction SilentlyContinue)) {
    $revision = $null
    $revisionArgs = @()
    if (Get-Command git -ErrorAction SilentlyContinue) {
        $revision = git rev-parse --verify HEAD 2>$null
        if ($LASTEXITCODE -eq 0) { $revisionArgs = @('--build-arg', "SOURCE_REVISION_ID=$revision") }
        else { $revision = $null }
    }
    if (-not $Version) {
        $baseVersion = ([xml](Get-Content FlappyServer/FlappyServer.csproj -Raw)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
        if (-not $baseVersion -or -not $revision) { throw "Cannot derive the image version. Specify -Version." }
        $Version = "$baseVersion-$($revision.Substring(0, 7))"
    }
    docker build @revisionArgs --build-arg "APP_VERSION=$Version" -t "flappy:$Version" -t "flappy:latest" .
    if ($LASTEXITCODE -ne 0) { throw "docker build failed" }
    Write-Host "Built flappy:$Version — deploy per README-unraid.md"
} else {
    Write-Host "Docker build skipped (no docker on this machine or -SkipDocker)."
}
