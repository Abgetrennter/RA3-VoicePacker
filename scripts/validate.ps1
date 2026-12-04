param(
    [ValidateSet('Quick', 'Full')]
    [string]$Mode = 'Quick'
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $repoRoot
try {
    Write-Host "==> [RA3-VoicePacker] Build ($Mode)"
    dotnet build RA3VoicePacker.sln -c Release --nologo -v minimal
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    Write-Host "==> [RA3-VoicePacker] Test ($Mode)"
    dotnet test RA3VoicePacker.sln -c Release --no-build --nologo -v normal
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    if ($Mode -eq 'Full') {
        Write-Host "==> [RA3-VoicePacker] Verify Single-File Publish"
        $pubDir = Join-Path $repoRoot 'tmp\publish-check'
        if (Test-Path $pubDir) { Remove-Item $pubDir -Recurse -Force }
        dotnet publish src\RA3VoicePacker.App\RA3VoicePacker.App.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o $pubDir --nologo -v minimal
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
        $exe = Join-Path $pubDir 'RA3VoicePacker.exe'
        if (-not (Test-Path $exe)) {
            Write-Error "Publish output missing: $exe"
            exit 1
        }
        Remove-Item $pubDir -Recurse -Force
    }

    Write-Host "validate ($Mode): PASSED."
} finally {
    Pop-Location
}
