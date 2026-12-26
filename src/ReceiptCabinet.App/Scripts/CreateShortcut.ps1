param([Parameter(Mandatory=$true)][string]$Executable)
$ErrorActionPreference = 'Stop'
if (!(Test-Path -LiteralPath $Executable -PathType Leaf)) { throw 'Installed version executable missing' }
$folder = [Environment]::GetFolderPath('Programs')
New-Item -ItemType Directory -Force -Path $folder | Out-Null
$shell = New-Object -ComObject WScript.Shell
$link = $shell.CreateShortcut((Join-Path $folder 'Receipt Cabinet.lnk'))
$link.TargetPath = $Executable
$link.WorkingDirectory = [IO.Path]::GetDirectoryName($Executable)
$link.Description = 'Receipt Cabinet'
$link.Save()
