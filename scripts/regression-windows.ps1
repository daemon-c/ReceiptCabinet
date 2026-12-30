# Runs the Windows regression suite used before packaging.
param([switch]$SkipOcr)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
Push-Location $root
try {
  dotnet restore ReceiptCabinet.sln -p:NuGetAudit=false
  if ($LASTEXITCODE -ne 0) { throw 'Restore failed.' }
  dotnet build ReceiptCabinet.sln -c Release --no-restore
  if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
  if ($SkipOcr) {
    dotnet run --project tests/ReceiptCabinet.Tests -c Release --no-build
  } else {
    dotnet run --project tests/ReceiptCabinet.Tests -c Release --no-build -- tests/fixtures
  }
  if ($LASTEXITCODE -ne 0) { throw 'Core regression tests failed.' }
  dotnet run --project tests/ReceiptCabinet.UiTests -c Release --no-build
  if ($LASTEXITCODE -ne 0) { throw 'UI regression tests failed.' }
  Write-Host 'Windows regression suite passed.'
} finally {
  Pop-Location
}
