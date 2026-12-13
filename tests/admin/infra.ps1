# SPDX-License-Identifier: GPL-3.0-or-later
# Prueba de Instantáneas VSS y SMART. Requiere administrador.
# Uso: powershell -ExecutionPolicy Bypass -File tests\admin\infra.ps1 [-Volume D:\]
param([string]$Volume = 'D:\')
$ErrorActionPreference = 'Stop'
if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Hay que ejecutarlo como administrador.'
}
$ok = $true
function Ids { (Get-CimInstance Win32_ShadowCopy | ForEach-Object { $_.ID }) }
$antes = @(Ids)

# 1) Instantánea: crear, listar un archivo por la ruta mapeada, borrar
$r = Invoke-CimMethod -ClassName Win32_ShadowCopy -MethodName Create -Arguments @{ Volume = $Volume; Context = 'ClientAccessible' }
if ($r.ReturnValue -ne 0) { throw "Win32_ShadowCopy.Create devolvió $($r.ReturnValue)" }
$id = $r.ShadowID
try {
    $sc = Get-CimInstance Win32_ShadowCopy | Where-Object { $_.ID -eq $id }
    $dev = $sc.DeviceObject.TrimEnd('\')
    Write-Host "Instantánea $id -> $dev"
    $archivo = Get-ChildItem -LiteralPath $Volume -File -Force -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $archivo) { $archivo = Get-ChildItem -LiteralPath $Volume -Recurse -File -Force -ErrorAction SilentlyContinue | Select-Object -First 1 }
    if (-not $archivo) { throw "No encontré ningún archivo en $Volume para listar." }
    $rel = $archivo.FullName.Substring($Volume.Length)
    $mapeada = "$dev\$rel"
    cmd /c mklink /d "$env:TEMP\nd-vss-link" "$dev\" | Out-Null
    try {
        if (Test-Path -LiteralPath "$env:TEMP\nd-vss-link\$rel") { Write-Host "OK: '$rel' visible por la ruta mapeada ($mapeada)" }
        else { Write-Host "FALLO: no se ve '$rel' en la Instantánea"; $ok = $false }
    } finally { cmd /c rmdir "$env:TEMP\nd-vss-link" | Out-Null }
} finally {
    $sc2 = Get-CimInstance Win32_ShadowCopy | Where-Object { $_.ID -eq $id }
    if ($sc2) { Remove-CimInstance -InputObject $sc2 }
}
$despues = @(Ids)
$sobran = $despues | Where-Object { $antes -notcontains $_ }
vssadmin list shadows | Out-Host
if ($sobran) { Write-Host "FALLO: quedaron Instantáneas creadas por la prueba: $($sobran -join ', ')"; $ok = $false }
else { Write-Host 'OK: no quedó ninguna Instantánea creada por la prueba.' }

# 2) SMART de todos los discos
Write-Host "`n== SMART =="
foreach ($pd in Get-PhysicalDisk) {
    $rc = $pd | Get-StorageReliabilityCounter
    Write-Host ("Disco {0} {1} [{2}] salud={3}" -f $pd.DeviceId, $pd.FriendlyName, $pd.BusType, $pd.HealthStatus)
    $rc | Format-List Wear, Temperature, PowerOnHours, ReadErrorsUncorrected, WriteErrorsUncorrected | Out-Host
}
try {
    Get-CimInstance -Namespace root\wmi -ClassName MSStorageDriver_FailurePredictStatus | Select-Object InstanceName, PredictFailure | Format-Table -AutoSize | Out-Host
} catch { Write-Host "SMART ATA (root\wmi) no disponible: $($_.Exception.Message)" }

if (-not $ok) { exit 1 }
Write-Host 'TODO OK'
