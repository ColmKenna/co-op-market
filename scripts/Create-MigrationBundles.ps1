param (
    [string]$OutputDir = "artifacts/migrations",
    [string]$RuntimeIdentifier = ""
)

$ErrorActionPreference = "Stop"

$repositoryRoot = Split-Path -Parent $PSScriptRoot
$identityProject = Join-Path $repositoryRoot "src/CoopMarket/CoopMarket.csproj"
$resolvedOutputDir = [System.IO.Path]::GetFullPath($OutputDir, $repositoryRoot)

$targetsWindows = if ([string]::IsNullOrWhiteSpace($RuntimeIdentifier)) { $IsWindows } else { $RuntimeIdentifier -like "win*" }

New-Item -ItemType Directory -Path $resolvedOutputDir -Force | Out-Null

function Invoke-DotNet {
    param([Parameter(Mandatory = $true)][string[]]$Arguments)

    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet $($Arguments -join ' ') failed with exit code $LASTEXITCODE."
    }
}

Invoke-DotNet -Arguments @("tool", "restore")

$bundles = @(
    @{ Context = "ApplicationDbContext"; Name = "identity"; Project = $identityProject }
    @{ Context = "ConfigurationDbContext"; Name = "configuration"; Project = $identityProject }
    @{ Context = "PersistedGrantDbContext"; Name = "operational"; Project = $identityProject }
    @{ Context = "MembersDbContext"; Name = "members"; Project = Join-Path $repositoryRoot "src/CoopMarket.Api/CoopMarket.Api.csproj" }
    @{ Context = "SharingDbContext"; Name = "sharing"; Project = Join-Path $repositoryRoot "src/CoopMarket.Api/CoopMarket.Api.csproj" }
    @{ Context = "ExchangesDbContext"; Name = "exchanges"; Project = Join-Path $repositoryRoot "src/CoopMarket.Api/CoopMarket.Api.csproj" }
    @{ Context = "AlertsDbContext"; Name = "alerts"; Project = Join-Path $repositoryRoot "src/CoopMarket.Api/CoopMarket.Api.csproj" }
    @{ Context = "ModerationDbContext"; Name = "moderation"; Project = Join-Path $repositoryRoot "src/CoopMarket.Api/CoopMarket.Api.csproj" }
    @{ Context = "CommerceDbContext"; Name = "commerce"; Project = Join-Path $repositoryRoot "src/CoopMarket.Api/CoopMarket.Api.csproj" }
    @{ Context = "CatalogueDbContext"; Name = "catalogue"; Project = Join-Path $repositoryRoot "src/CoopMarket.Api/CoopMarket.Api.csproj" }
    @{ Context = "OrderingDbContext"; Name = "ordering"; Project = Join-Path $repositoryRoot "src/CoopMarket.Api/CoopMarket.Api.csproj" }
    @{ Context = "RefusalsDbContext"; Name = "security"; Project = Join-Path $repositoryRoot "src/CoopMarket.Modules/CoopMarket.Modules.csproj"; StartupProject = Join-Path $repositoryRoot "src/CoopMarket.Api/CoopMarket.Api.csproj" }
    @{ Context = "SessionsDbContext"; Name = "website"; Project = Join-Path $repositoryRoot "src/CoopMarket.Web/CoopMarket.Web.csproj" }
)

foreach ($project in $bundles.Project | Select-Object -Unique) {
    Invoke-DotNet -Arguments @("restore", $project)
}

foreach ($bundle in $bundles) {
    $artifactName = if ($targetsWindows) { "$($bundle.Name).exe" } else { $bundle.Name }
    $artifactPath = Join-Path $resolvedOutputDir $artifactName
    # A library can't start, so its bundle needs an application that uses it.
    $startupProject = if ($bundle.StartupProject) { $bundle.StartupProject } else { $bundle.Project }
    $arguments = @(
        "ef", "migrations", "bundle",
        "--project", $bundle.Project,
        "--startup-project", $startupProject,
        "--context", $bundle.Context,
        "--configuration", "Release",
        "--output", $artifactPath,
        "--force"
    )

    if (-not [string]::IsNullOrWhiteSpace($RuntimeIdentifier)) {
        # Not --runtime: that only changes the build the tool inspects, and the bundle is still
        # made for this machine.
        $arguments += @("--target-runtime", $RuntimeIdentifier)
    }

    Write-Host "Building $($bundle.Context) migration bundle: $artifactPath"
    Invoke-DotNet -Arguments $arguments

    if (-not (Test-Path -LiteralPath $artifactPath -PathType Leaf)) {
        throw "Expected migration bundle was not created: $artifactPath"
    }
}

Write-Host "All $($bundles.Count) migration bundles were created in $resolvedOutputDir."
