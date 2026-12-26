# PowerShell 7. Builds a self-contained Windows x64 ZIP for GitHub Releases.
param(
  [string]$Repository = '',
  [string]$SupportEmail = '',
  [string]$OutputDirectory = ''
)
$ErrorActionPreference='Stop'
$root=(Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if (!$OutputDirectory) { $OutputDirectory=Join-Path $root 'artifacts/release' }
$OutputDirectory=[IO.Path]::GetFullPath($OutputDirectory)
[xml]$props=Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props')
$version=[string]$props.Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Directory.Build.props must contain a stable version.' }
if ($Repository -and $Repository -notmatch '^[a-zA-Z0-9-]+/[a-zA-Z0-9_.-]+$') { throw 'Repository must be owner/repository.' }
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$stage=Join-Path $OutputDirectory ('.package-'+[guid]::NewGuid().ToString('N'))
$zip=Join-Path $OutputDirectory 'ReceiptCabinet-Windows-x64.zip'
if (Test-Path -LiteralPath $zip) { throw "Release ZIP already exists: $zip. Use a fresh output directory." }
try {
  $app=Join-Path $stage 'app'
  New-Item -ItemType Directory -Force -Path $app | Out-Null
  dotnet publish (Join-Path $root 'src/ReceiptCabinet.App/ReceiptCabinet.App.csproj') -c Release -r win-x64 --self-contained true -o $app
  if ($LASTEXITCODE -ne 0) { throw 'Windows publish failed.' }
  Set-Content -LiteralPath (Join-Path $app 'receiptcabinet-version.txt') -Value $version -Encoding utf8
  @{githubRepository=$Repository;supportEmail=$SupportEmail} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $app 'deployment.json') -Encoding utf8
  Copy-Item -LiteralPath (Join-Path $root 'README.md') -Destination $stage
  Copy-Item -LiteralPath (Join-Path $root 'WINDOWS-QUICK-START.txt') -Destination $stage
  Copy-Item -LiteralPath (Join-Path $root 'THIRD-PARTY-LICENSES') -Destination $app -Recurse
  Copy-Item -LiteralPath (Join-Path $root 'tests/fixtures') -Destination (Join-Path $stage 'Sample Scans') -Recurse
  Add-Type -AssemblyName System.IO.Compression.FileSystem
  [IO.Compression.ZipFile]::CreateFromDirectory($stage,$zip,[IO.Compression.CompressionLevel]::Optimal,$false)
  $digest=(Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
  Set-Content -LiteralPath ($zip+'.sha256') -Value "$digest  ReceiptCabinet-Windows-x64.zip" -Encoding ascii
  Write-Host "Packaged v$version to $zip"
} finally {
  if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
}
