# SPDX-License-Identifier: GPL-3.0-or-later
<#
 Prueba de la Prueba de superficie y del Chequeo (chkdsk). REQUIERE ADMIN.
 - Por defecto crea un VHDX de 128 MB con diskpart (Windows 11 Home no tiene New-VHD), lo particiona y formatea NTFS, y prueba:
     surface <n>                 -> código 0, informe HTML escrito
     chkdsk <letra> --scan       -> código 0
     chkdsk <letra> --spotfix    -> código 0 o 1
     chkdsk <letra> --fix        -> código 0 o 1
     surface 999 y chkdsk Q      -> código 2 (no existe)
 - Con -Disco <n> corre SOLO `surface <n>` (solo lectura) sobre un disco real o extra. Sectores malos reales solo se prueban así, con un disco que los tenga.
 - Solo toca discos con BusType "File Backed Virtual" para el chkdsk. Limpia el VHDX al terminar.
 Uso: powershell -ExecutionPolicy Bypass -File tests\admin\superficie.ps1 [-Exe ruta\NebulaDirector.exe] [-Disco N]
#>
param(
    [string]$Exe = ([IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\src\NebulaDirector.App\bin\Release\net10.0-windows\win-x64\publish\NebulaDirector.exe'))),
    [string]$Work = 'F:\tmp\DiskSavior\superficie',
    [int]$Disco = -1
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2
$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Hace falta correr como administrador.' }
if (-not (Test-Path $Exe)) { throw "No encuentro el exe de la App: $Exe (pasalo con -Exe)." }
New-Item -ItemType Directory -Force -Path $Work | Out-Null
$script:fallas = @()
function Verificar([string]$Nombre, [bool]$Condicion) {
    if ($Condicion) { Write-Host "OK: $Nombre" } else { Write-Host "FALLO: $Nombre"; $script:fallas += $Nombre }
}
function Correr([string[]]$Argumentos) {
    $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
    try { $out = & $Exe @Argumentos 2>&1 | Out-String; $cod = $LASTEXITCODE } finally { $ErrorActionPreference = $old }
    Write-Host $out
    return @{ Codigo = $cod; Salida = $out }
}
function Invoke-Diskpart([string[]]$Lineas) {
    $f = Join-Path $env:TEMP ('nd-dp-' + [guid]::NewGuid().ToString('N') + '.txt')
    Set-Content -Path $f -Value $Lineas -Encoding ASCII
    try { $o = & diskpart.exe /s $f; if ($LASTEXITCODE -ne 0) { throw "diskpart falló: $($o -join "`n")" } } finally { Remove-Item $f -ErrorAction SilentlyContinue }
}

if ($Disco -ge 0) {
    $r = Correr @('surface', "$Disco")
    Verificar "surface $Disco termina con 0 (sin bloques ilegibles) o 1 (con ellos), nunca 2" ($r.Codigo -in 0, 1)
    Verificar 'el resumen aparece' ($r.Salida -match 'Bloques:|Blocks:')
    if ($script:fallas.Count) { exit 1 }
    Write-Host 'TODO OK'; exit 0
}

$vhd = Join-Path $Work 'superficie.vhdx'
if (Test-Path $vhd) { throw "Ya existe $vhd (borralo a mano si es de una corrida anterior)." }
$antes = @(Get-Disk | ForEach-Object Number)
$adjunto = $false
try {
    Invoke-Diskpart @("create vdisk file=`"$vhd`" maximum=128 type=expandable", "select vdisk file=`"$vhd`"", 'attach vdisk')
    $adjunto = $true
    Start-Sleep -Seconds 2
    $nuevo = @(Get-Disk | Where-Object { $antes -notcontains $_.Number })
    if ($nuevo.Count -ne 1) { throw 'No pude identificar el disco nuevo.' }
    $n = [int]$nuevo[0].Number
    if ((Get-Disk -Number $n).BusType -ne 'File Backed Virtual') { throw "GUARDIA: el disco $n no es un disco virtual en archivo. Aborto." }
    Initialize-Disk -Number $n -PartitionStyle GPT
    $p = New-Partition -DiskNumber $n -UseMaximumSize -AssignDriveLetter
    Format-Volume -Partition $p -FileSystem NTFS -NewFileSystemLabel 'SUPERF' -Confirm:$false | Out-Null
    $letra = $p.DriveLetter
    Write-Host "VHDX en el disco $n, unidad ${letra}:"

    $r = Correr @('surface', "$n")
    Verificar 'surface: código 0' ($r.Codigo -eq 0)
    Verificar 'surface: resumen con 0 ilegibles' ($r.Salida -match '(Ilegibles|Unreadable): 0')
    $informe = (Get-ChildItem (Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'NebulaDirector\Informes') -Filter 'informe-*.html' | Sort-Object LastWriteTime | Select-Object -Last 1)
    Verificar 'surface: se escribió el informe' ($null -ne $informe -and (Get-Content $informe.FullName -Raw) -match 'Prueba de superficie')

    $r = Correr @('chkdsk', "$letra", '--scan');    Verificar 'chkdsk --scan: código 0' ($r.Codigo -eq 0)
    # chkdsk /spotfix sobre un volumen montado y sano devuelve su codigo 3 ("Windows could not fix all issues", 0 corruption records):
    # el programa lo clasifica como CouldNotRun y sale con 1 (VolumeCheck.cs:53). Se acepta 0, o 1 con ese resultado nativo.
    $r = Correr @('chkdsk', "$letra", '--spotfix')
    Verificar 'chkdsk --spotfix: código 0, o 1 con el código 3 nativo de chkdsk sin registros de corrupción' ($r.Codigo -eq 0 -or ($r.Codigo -eq 1 -and $r.Salida -match 'exit code 3' -and $r.Salida -match '0 corruption records|0 registros'))
    $r = Correr @('chkdsk', "$letra", '--fix');     Verificar 'chkdsk --fix: código 0' ($r.Codigo -eq 0)

    $r = Correr @('surface', '999'); Verificar 'surface de un disco que no existe: código 2' ($r.Codigo -eq 2)
    $libre = ([char[]]'QRSTUVWXYZ' | Where-Object { -not (Test-Path "${_}:\") } | Select-Object -First 1)
    $r = Correr @('chkdsk', "$libre"); Verificar 'chkdsk de una unidad que no existe: código 2' ($r.Codigo -eq 2)
}
finally {
    if ($adjunto) { try { Invoke-Diskpart @("select vdisk file=`"$vhd`"", 'detach vdisk') } catch { Write-Host "No pude desmontar el VHDX: $_" } }
    Remove-Item $vhd -Force -ErrorAction SilentlyContinue
}
if ($script:fallas.Count) { Write-Host "FALLARON: $($script:fallas -join '; ')"; exit 1 }
Write-Host 'TODO OK'
