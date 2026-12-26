param(
    [Parameter(Mandatory=$true)][ValidateSet('list','scan')][string]$Action,
    [string]$DeviceId,
    [string]$OutputDirectory,
    [ValidateSet('Flatbed','Feeder','Duplex')][string]$Mode = 'Flatbed',
    [int]$Dpi = 300
)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
$manager = New-Object -ComObject WIA.DeviceManager

function Find-Property($properties, [int]$id) {
    foreach ($p in $properties) { if ($p.PropertyID -eq $id) { return $p } }
    return $null
}
function Set-Property($properties, [int]$id, [int]$value, [bool]$required) {
    $p = Find-Property $properties $id
    if ($null -eq $p) {
        if ($required) { throw "Scanner does not expose WIA property $id for the selected mode." }
        return
    }
    try { $p.Value = $value }
    catch { if ($required) { throw "Scanner rejected WIA property $id value $value. Try another mode or resolution." } }
}
$devices = @($manager.DeviceInfos | Where-Object { $_.Type -eq 1 })
if ($Action -eq 'list') {
    $result = @($devices | ForEach-Object {
        $name = $_.Properties.Item('Name').Value
        [pscustomobject]@{ Id = [string]$_.DeviceID; Name = [string]$name }
    })
    ConvertTo-Json -InputObject $result -Compress
    exit 0
}

$info = $devices | Where-Object { $_.DeviceID -eq $DeviceId } | Select-Object -First 1
if (!$info) { throw 'Scanner not found. Refresh the scanner list.' }
$device = $info.Connect()
if ($device.Items.Count -lt 1) { throw 'Scanner has no available image source.' }
$select = switch ($Mode) { 'Feeder' { 1 }; 'Duplex' { 5 }; default { 2 } }
Set-Property $device.Properties 3088 $select ($Mode -ne 'Flatbed')
if ($Mode -ne 'Flatbed') {
    # One image per transfer; repeat until WIA reports paper empty.
    Set-Property $device.Properties 3096 1 $false
}
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$count = 0
$limit = if ($Mode -eq 'Flatbed') { 1 } else { 200 }
for ($i=1; $i -le $limit; $i++) {
    try {
        $item = $device.Items.Item(1)
        Set-Property $item.Properties 6147 $Dpi $true
        Set-Property $item.Properties 6148 $Dpi $true
        # WIA JPEG format is widely supported. Do not reset dimensions or color mode explicitly.
        $image = $item.Transfer('{B96B3CAE-0728-11D3-9D7B-0000F81EF32E}')
        if ($null -eq $image) { throw 'Scanner returned no image.' }
        $image.SaveFile((Join-Path $OutputDirectory ('page-{0:D4}.jpg' -f $i)))
        $count++
    } catch {
        # WIA_ERROR_PAPER_EMPTY = 0x80210003. Never ignore jams, busy states, or other errors.
        $exception = $_.Exception
        $paperEmpty = $false
        while ($exception) {
            if (($exception.HResult -band 0xFFFFFFFFL) -eq 0x80210003L -or $exception.Message -match "(?i)no documents left in the document feeder") { $paperEmpty = $true; break }
            $exception = $exception.InnerException
        }
        if ($paperEmpty -and $count -gt 0 -and $Mode -ne 'Flatbed') { break }
        throw
    }
}
if ($count -eq 0) { throw 'No pages were scanned.' }
if ($Mode -ne 'Flatbed' -and $count -eq $limit) { throw 'Stopped at the 200-page safety limit; completed images remain in Scanner Intake.' }
Write-Output "$count pages scanned."
