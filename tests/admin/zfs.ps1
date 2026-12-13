# SPDX-License-Identifier: GPL-3.0-or-later
<#
 Prueba de punta a punta de ZFS (NebulaDirector zfs ...) con discos virtuales VHDX. REQUIERE ADMIN.
 - Si OpenZFS no está instalado, lo instala con `zfs install` (descarga fija, SHA-256 y firma comprobados). No lo desinstala al final.
 - Solo toca discos con BusType "File Backed Virtual" (o los de -Discos, que no pueden ser de arranque ni de sistema).
 - Casos: pool sobre una partición con lz4 y letra; rechazo con serie equivocada; datos con hashes SHA-256; scrub sin errores;
   agrandar (Resize-Partition, export, import, zpool online -e con el nombre nuevo); add + remove a otro disco con los mismos hashes;
   export/import; destroy con serie equivocada (rechazado) y correcta; limpieza de todo.
 - La consola de NebulaDirector todavía no tiene `zfs add`, `zfs remove` ni `zfs expand`: esos pasos se hacen con zpool.exe de InstallLocation.
 - Verifica el EFECTO de cada paso (zpool, zfs, Win32_LogicalDisk, hashes), no solo el código de salida.
 Uso: powershell -ExecutionPolicy Bypass -File tests\admin\zfs.ps1 -Exe D:\ruta\NebulaDirector.exe [-Discos 7,8]
#>
param(
    [string]$Exe = ([IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\src\NebulaDirector.App\bin\Release\net10.0-windows\win-x64\publish\NebulaDirector.exe'))),
    [string]$Work = 'F:\tmp\DiskSavior\zfs',
    [int[]]$Discos = @()           # dos discos extra ya existentes (por ejemplo los de la VM); sin esto se crean dos VHDX
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2

$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Hace falta correr como administrador.' }
if (-not (Test-Path $Exe)) { throw "No encuentro el exe de la App: $Exe (hacer primero dotnet publish single-file self-contained Release win-x64, o pasarlo con -Exe)." }
New-Item -ItemType Directory -Force -Path $Work | Out-Null

$script:vhds = @()
$script:failures = @()
$script:checks = 0
$Pool = 'labpool'

function Check([bool]$Ok, [string]$Caso) {
    $script:checks++
    if ($Ok) { Write-Host "  [OK] $Caso" } else { Write-Host "  [FALLA] $Caso" -ForegroundColor Red; $script:failures += $Caso }
}

function Invoke-Diskpart([string[]]$Lines) {
    $f = Join-Path $env:TEMP ('nd-dp-' + [guid]::NewGuid().ToString('N') + '.txt')
    Set-Content -Path $f -Value $Lines -Encoding ASCII
    try {
        # Tras export/import de un pool queda un volumen fantasma y vds.exe se cae (vdsbas.dll, 0xc0000005): diskpart da "RPC failed".
        # Se reinicia vds y se reintenta (hasta 3 veces).
        for ($i = 0; $i -lt 3; $i++) {
            $out = & diskpart.exe /s $f
            if ($LASTEXITCODE -eq 0) { return $out }
            if (($out -join "`n") -notmatch 'remote procedure call failed|disk management services') { break }
            Write-Host "diskpart: VDS caido, reinicio el servicio y reintento ($($i + 1))"
            Restart-Service vds -Force -ErrorAction SilentlyContinue; Start-Sleep -Seconds 5
        }
        throw "diskpart fallo ($LASTEXITCODE): $($out -join "`n")"
    } finally { Remove-Item $f -ErrorAction SilentlyContinue }
}

function Assert-Seguro([int]$Number) {
    $d = Get-Disk -Number $Number
    if ($d.IsBoot -or $d.IsSystem) { throw "GUARDIA: el disco $Number es de arranque o de sistema. Aborto." }
    if ($d.BusType -ne 'File Backed Virtual' -and $Discos -notcontains $Number) {
        throw "GUARDIA: el disco $Number tiene BusType '$($d.BusType)' y no esta en -Discos. Aborto."
    }
}

$script:extra = [System.Collections.Generic.Queue[int]]::new()
foreach ($x in $Discos) { $script:extra.Enqueue($x) }
function New-TestDisk([string]$Name, [int]$SizeMB) {
    if ($script:extra.Count -gt 0) {
        $n = $script:extra.Dequeue()
        Assert-Seguro $n
        Invoke-Diskpart @("select disk $n", 'online disk noerr', 'attributes disk clear readonly noerr', 'clean') | Out-Null
        Start-Sleep -Seconds 2
        return $n
    }
    $path = Join-Path $Work $Name
    if (Test-Path $path) { throw "Ya existe $path (borralo a mano si es de una corrida anterior)." }
    $before = @(Get-Disk | ForEach-Object Number)
    Invoke-Diskpart @("create vdisk file=`"$path`" maximum=$SizeMB type=expandable", "select vdisk file=`"$path`"", 'attach vdisk') | Out-Null
    $script:vhds += $path
    Start-Sleep -Seconds 2
    $new = @(Get-Disk | Where-Object { $before -notcontains $_.Number })
    if ($new.Count -ne 1) { throw "No pude identificar el disco nuevo de $Name." }
    Assert-Seguro $new[0].Number
    return [int]$new[0].Number
}

function Remove-TestVhds {
    foreach ($p in $script:vhds) {
        try { Invoke-Diskpart @("select vdisk file=`"$p`"", 'detach vdisk') | Out-Null } catch { Write-Warning "No pude desmontar ${p}: $_" }
        Start-Sleep -Milliseconds 500
        Remove-Item $p -Force -ErrorAction SilentlyContinue
    }
    $script:vhds = @()
}

function Get-Serie([int]$Disk) {
    $d = Get-Disk -Number $Disk
    if ($d.SerialNumber -and $d.SerialNumber.Trim()) { return $d.SerialNumber.Trim() }
    return $d.UniqueId.Trim()
}

function Get-FreeLetter {
    $used = @((Get-PSDrive -PSProvider FileSystem).Name)
    foreach ($c in [char[]]'ZYXWVUTSRQPONMLKJIHG') { if ($used -notcontains [string]$c) { return [string]$c } }
    throw 'No quedan letras.'
}

# Corre "NebulaDirector zfs ..." y devuelve @{ Code; Out }.
function Invoke-Zfs([string[]]$ZfsArgs) {
    Write-Host ">> zfs $($ZfsArgs -join ' ')"
    $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
    try { $out = & $Exe zfs @ZfsArgs 2>&1 | Out-String; $code = $LASTEXITCODE } finally { $ErrorActionPreference = $old }
    Write-Host $out.TrimEnd()
    return @{ Code = $code; Out = $out }
}

function Get-ZfsDir {
    foreach ($v in 'Registry64', 'Registry32') {
        $base = [Microsoft.Win32.RegistryKey]::OpenBaseKey('LocalMachine', $v)
        $k = $base.OpenSubKey('SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{61A38ED1-4D3F-4869-A8D5-87A58A301D56}_is1')
        if ($k) { return [string]$k.GetValue('InstallLocation') }
    }
    return $null
}

# zpool.exe de InstallLocation (nunca del PATH). Escribe en stderr avisos normales: no es error.
function Invoke-Zpool([string[]]$ZpoolArgs) {
    $zpool = Join-Path (Get-ZfsDir) 'zpool.exe'
    Write-Host ">> zpool $($ZpoolArgs -join ' ')"
    $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
    try { $out = & $zpool @ZpoolArgs 2>&1 | Out-String; $code = $LASTEXITCODE } finally { $ErrorActionPreference = $old }
    Write-Host $out.TrimEnd()
    return @{ Code = $code; Out = $out }
}

function Get-VdevPath([guid]$PartGuid) {
    $p = @(Get-Partition | Where-Object { $_.Guid -eq "{$PartGuid}" })
    if ($p.Count -ne 1) { throw "No hay exactamente una particion con GUID $PartGuid." }
    return "Harddisk$($p[0].DiskNumber)Partition$($p[0].PartitionNumber)"
}

function Get-Hashes([string]$Dir) {
    $h = @{}
    Get-ChildItem $Dir -File -Recurse | ForEach-Object { $h[$_.FullName.Substring($Dir.Length)] = (Get-FileHash $_.FullName -Algorithm SHA256).Hash }
    return $h
}
function Same-Hashes($A, $B) {
    if ($A.Count -ne $B.Count) { return $false }
    foreach ($k in $A.Keys) { if (-not $B.ContainsKey($k) -or $B[$k] -ne $A[$k]) { return $false } }
    return $true
}

# El volumen ZFS tarda en aparecer en Win32_LogicalDisk (FileSystem vacio al principio) y PowerShell no registra por si solo una letra
# creada despues de arrancar el proceso (Get-PSDrive / New-Item dan "Cannot find drive"). Espera y registra el PSDrive. Devuelve el LogicalDisk.
function Wait-ZfsLetter([string]$Letter, [int]$Seconds = 90) {
    $ld = $null
    for ($i = 0; $i -lt $Seconds; $i++) {
        $ld = Get-CimInstance Win32_LogicalDisk -Filter "DeviceID='${Letter}:'"
        if ($null -ne $ld -and $ld.FileSystem -eq 'ZFS' -and [IO.Directory]::Exists("${Letter}:\")) { break }
        Start-Sleep -Seconds 1
    }
    if (-not (Get-PSDrive -Name $Letter -ErrorAction SilentlyContinue)) {
        New-PSDrive -Name $Letter -PSProvider FileSystem -Root "${Letter}:\" -Scope Global -ErrorAction SilentlyContinue | Out-Null
    }
    return $ld
}

function Wait-PoolFree([string]$Letter) {
    for ($i = 0; $i -lt 30; $i++) { if (-not (Test-Path "${Letter}:\")) { return }; Start-Sleep -Seconds 1 }
}

try {
    # --- 1. OpenZFS instalado ---
    Write-Host '=== instalacion ==='
    if (-not (Get-ZfsDir)) {
        $r = Invoke-Zfs @('install')
        Check ($r.Code -eq 0) "zfs install (codigo $($r.Code))"
    }
    $dir = Get-ZfsDir
    Check ([bool]$dir -and (Test-Path (Join-Path $dir 'zpool.exe'))) "zpool.exe existe en InstallLocation ($dir)"
    $r = Invoke-Zfs @('status')
    Check ($r.Code -eq 0 -and $r.Out -match '2\.4\.4p1') 'zfs status informa la version instalada'
    if ((Invoke-Zpool @('list', '-H', '-o', 'name')).Out.Trim()) { throw "Ya hay pools importados: exportalos antes de correr esta prueba." }

    # --- 2. Pool sobre una particion ---
    # Tras un snapshot VSS con OpenZFS instalado (copia.ps1), el servicio VSS y el proveedor ZfsVssProvider quedan cargados y la letra ZFS nueva queda ocupada (zunmount: busy, Directory.Exists falso).
    Stop-Service -Name ZfsVssProvider, VSS -Force -ErrorAction SilentlyContinue
    Write-Host '=== crear ==='
    $dA = New-TestDisk 'zfsA.vhdx' 1024
    Initialize-Disk -Number $dA -PartitionStyle GPT
    $pA = New-Partition -DiskNumber $dA -Size 400MB
    $guidA = [guid]($pA.Guid.Trim('{', '}'))
    $serieA = Get-Serie $dA
    $letra = Get-FreeLetter

    $r = Invoke-Zfs @('create', $Pool, "${dA}:$($pA.PartitionNumber)", '--letter', $letra, '--confirm', 'BORRAR', '--confirm-serial', 'SERIE-EQUIVOCADA')
    Check ($r.Code -eq 2) 'create con la serie equivocada: rechazado'
    Check (-not (Invoke-Zpool @('list', '-H', '-o', 'name')).Out.Trim()) 'create rechazado: no hay pool'

    $r = Invoke-Zfs @('create', $Pool, "${dA}:$($pA.PartitionNumber)", '--letter', $letra, '--confirm', 'BORRAR', '--confirm-serial', $serieA)
    Check ($r.Code -eq 0) "create (codigo $($r.Code))"
    $l = Invoke-Zpool @('list', '-Hp')
    Check ($l.Out -match "^$Pool\s" -and $l.Out -match 'ONLINE') 'el pool esta ONLINE'
    $ld = Wait-ZfsLetter $letra
    Check ($null -ne $ld -and $ld.FileSystem -eq 'ZFS') "la letra ${letra}: es un volumen ZFS"
    if ($null -eq $ld -or $ld.FileSystem -ne 'ZFS') {   # diagnostico para entender por que la letra no aparece
        Write-Host '--- diagnostico: letra ZFS ausente ---'
        Get-CimInstance Win32_LogicalDisk | Format-Table DeviceID, DriveType, FileSystem, VolumeName, Size -AutoSize | Out-String | Write-Host
        (& mountvol.exe 2>&1 | Out-String) | Write-Host
        $zd = Get-ZfsDir
        foreach ($c in @(@('list'), @('get', '-H', 'mountpoint,mounted', $Pool))) { (& (Join-Path $zd 'zfs.exe') @c 2>&1 | Out-String) | Write-Host }
        Get-Service OpenZFS*, vds, VSS | Format-Table Name, Status -AutoSize | Out-String | Write-Host
        Get-PSDrive -PSProvider FileSystem | Format-Table Name, Root -AutoSize | Out-String | Write-Host
        Write-Host '--- fin diagnostico ---'
    }
    $zfsExe = Join-Path (Get-ZfsDir) 'zfs.exe'
    $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'; try { $comp = & $zfsExe get -Hp compression $Pool 2>&1 | Out-String } finally { $ErrorActionPreference = $old }
    Check ($comp -match "lz4\s+local") 'compression=lz4'
    $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'; try { $cs = & $zfsExe get -Hp casesensitivity $Pool 2>&1 | Out-String } finally { $ErrorActionPreference = $old }
    Check ($cs -match 'insensitive') 'casesensitivity=insensitive'

    # --- 3. Datos con hashes ---
    Write-Host '=== datos ==='
    $datos = "${letra}:\datos"
    New-Item -ItemType Directory -Force -Path $datos | Out-Null
    $rnd = New-Object Random 42
    for ($i = 0; $i -lt 30; $i++) {
        $b = New-Object byte[] (($rnd.Next(1, 400)) * 1024)
        $rnd.NextBytes($b)
        [IO.File]::WriteAllBytes((Join-Path $datos "archivo$i.bin"), $b)
    }
    $h0 = Get-Hashes $datos
    Check ($h0.Count -eq 30) 'se escribieron 30 archivos'

    # --- 4. Scrub ---
    Write-Host '=== scrub ==='
    $r = Invoke-Zfs @('scrub', $Pool)
    Check ($r.Code -eq 0) "scrub termina sin errores (codigo $($r.Code))"
    $st = (Invoke-Zpool @('status', $Pool)).Out
    Check ($st -match 'scrub repaired 0B .* with 0 errors') 'zpool status: scrub con 0 errores'
    Check (Same-Hashes $h0 (Get-Hashes $datos)) 'hashes iguales tras el scrub'

    # --- 5. Agrandar: Resize-Partition, export, import, online -e ---
    Write-Host '=== agrandar ==='
    $sizeAntes = [int64](((Invoke-Zpool @('list', '-Hp')).Out -split "`t")[1])
    Resize-Partition -DiskNumber $dA -PartitionNumber $pA.PartitionNumber -Size 800MB
    $r = Invoke-Zfs @('export', $Pool)
    Check ($r.Code -eq 0) 'export'
    $r = Invoke-Zfs @('import', $Pool)
    Check ($r.Code -eq 0) 'import'
    Wait-ZfsLetter $letra | Out-Null
    $vdev = Get-VdevPath $guidA     # nombre ACTUAL por GUID de particion (la numeracion puede haber cambiado)
    $r = Invoke-Zpool @('online', '-e', $Pool, "//?/$vdev")
    Check ($r.Code -eq 0) 'zpool online -e'
    $sizeDespues = [int64](((Invoke-Zpool @('list', '-Hp')).Out -split "`t")[1])
    Check ($sizeDespues -gt ($sizeAntes * 1.5)) "el pool crecio ($sizeAntes -> $sizeDespues)"
    Check (Same-Hashes $h0 (Get-Hashes $datos)) 'hashes iguales tras agrandar'

    # --- 6. add + remove a otro disco ---
    Write-Host '=== add / remove ==='
    $dB = New-TestDisk 'zfsB.vhdx' 1536
    Initialize-Disk -Number $dB -PartitionStyle GPT
    $pB = New-Partition -DiskNumber $dB -Size 1000MB
    $guidB = [guid]($pB.Guid.Trim('{', '}'))
    $r = Invoke-Zpool @('add', $Pool, (Get-VdevPath $guidB))
    Check ($r.Code -eq 0) 'zpool add'
    $r = Invoke-Zpool @('remove', $Pool, "//?/$(Get-VdevPath $guidA)")
    Check ($r.Code -eq 0) 'zpool remove del vdev viejo'
    for ($i = 0; $i -lt 90; $i++) {
        $s = (Invoke-Zpool @('status', '-P', $Pool)).Out
        if ($s -notmatch 'remove:.*in progress') { break }
        Start-Sleep -Seconds 2
    }
    Check ($s -notmatch 'remove:.*in progress') 'termino la evacuacion'
    Check (Same-Hashes $h0 (Get-Hashes $datos)) 'hashes iguales tras remove'
    $r = Invoke-Zfs @('scrub', $Pool)
    Check ($r.Code -eq 0) 'scrub despues del remove'
    Remove-Partition -DiskNumber $dA -PartitionNumber $pA.PartitionNumber -Confirm:$false
    Check ($true) 'se borro la particion vieja'
    $r = Invoke-Zfs @('export', $Pool); Check ($r.Code -eq 0) 'export tras remove'
    $r = Invoke-Zfs @('import');        Check ($r.Code -eq 0 -and $r.Out -match $Pool) 'import sin argumentos lista el pool'
    $r = Invoke-Zfs @('import', $Pool); Check ($r.Code -eq 0) 'import por nombre'
    Wait-ZfsLetter $letra | Out-Null
    Check (Same-Hashes $h0 (Get-Hashes $datos)) 'hashes iguales tras export/import'

    # --- 7. destroy ---
    Write-Host '=== destroy ==='
    $r = Invoke-Zfs @('destroy', $Pool)
    Check ($r.Code -eq 2) 'destroy sin confirmacion: rechazado'
    $r = Invoke-Zfs @('destroy', $Pool, '--confirm', 'BORRAR', '--confirm-serial', 'SERIE-EQUIVOCADA')
    Check ($r.Code -eq 2) 'destroy con la serie equivocada: rechazado'
    Check ((Invoke-Zpool @('list', '-H', '-o', 'name')).Out -match $Pool) 'el pool sigue existiendo tras los rechazos'
    $r = Invoke-Zfs @('destroy', $Pool, '--confirm', 'BORRAR', '--confirm-serial', (Get-Serie $dB))
    Check ($r.Code -eq 0) 'destroy con la serie correcta'
    Wait-PoolFree $letra
    Check (-not (Invoke-Zpool @('list', '-H', '-o', 'name')).Out.Trim()) 'ya no hay pools'
    Check (-not (Test-Path "${letra}:\")) "la letra ${letra}: quedo libre"
}
catch {
    Write-Host "EXCEPCION: $_" -ForegroundColor Red
    $script:failures += "excepcion: $_"
}
finally {
    # Limpieza: destruir el pool si quedo, soltar la letra y desmontar los VHDX.
    try { if ((Get-ZfsDir) -and (Invoke-Zpool @('list', '-H', '-o', 'name')).Out -match $Pool) { Invoke-Zpool @('destroy', '-f', $Pool) | Out-Null } } catch { Write-Warning "No pude destruir el pool: $_" }
    Remove-TestVhds
    foreach ($n in $Discos) { try { Invoke-Diskpart @("select disk $n", 'online disk noerr', 'clean') | Out-Null } catch { } }
}

Write-Host ''
Write-Host "Comprobaciones: $script:checks, fallas: $($script:failures.Count)"
if ($script:failures.Count) { $script:failures | ForEach-Object { Write-Host "  - $_" -ForegroundColor Red }; exit 1 }
Write-Host 'TODO OK'
exit 0
