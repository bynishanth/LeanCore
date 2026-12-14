param(
    [string]$OutputDir = "dist",
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"

Write-Host "Publishing LeanCore (win-x64, single-file, trimmed)..." -ForegroundColor Cyan

dotnet publish "src\LeanCore\LeanCore.csproj" `
    -c $Configuration `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:PublishTrimmed=true `
    -p:TrimMode=partial `
    -p:_SuppressWinFormsTrimError=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -o $OutputDir

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

$exePath = Join-Path $OutputDir "LeanCore.exe"
if (Test-Path $exePath) {
    $sizeMb = [Math]::Round((Get-Item $exePath).Length / 1MB, 2)
    Write-Host "Published: $exePath ($sizeMb MB)" -ForegroundColor Green
}
