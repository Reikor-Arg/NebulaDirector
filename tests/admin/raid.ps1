# SPDX-License-Identifier: GPL-3.0-or-later
<#
 Prueba de punta a punta de los Espacios de almacenamiento y los discos dinamicos (NebulaDirector raid ...). REQUIERE ADMIN.
 PENSADA PARA LA VM DE PRUEBAS (Windows 11 Pro): no correrla en la PC del dueno.
 - Usa 3 discos extra, vacios: por defecto los de -Discos (en la VM: 8 GB, 12 GB y 6 GB, en ese orden); sin -Discos crea 3 VHDX con diskpart.
 - Solo toca esos discos. Guardia: nunca un disco de arranque o de sistema, ni uno que no sea de -Discos o "File Backed Virtual".
 - Casos (verifica el EFECTO con Get-StoragePool / Get-VirtualDisk / Get-Volume, y la ESCRITURA con un archivo y su hash):
     espejo 8+12 (NumberOfDataCopies 2) con letra y escritura; rechazos (serie equivocada, serie de menos o de mas, 1 disco para espejo,
     disco de sistema); delete-space con serie equivocada (no borra) y correcta (borra y los discos vuelven a CanPool);
     paridad 8/12/6 (3 columnas) con escritura; simple fino (thin) con escritura;
     dinamico stripe 8+12 con escritura (en Windows Home se espera el rechazo); raid list muestra cada cosa.
 - Limpia al terminar: pools, discos virtuales, discos dinamicos (diskpart clean) y los VHDX.
 Uso: powershell -ExecutionPolicy Bypass -File tests\admin\raid.ps1 -Exe D:\ruta\NebulaDirector.exe [-Discos 3,4,5]
#>
param(
    [string]$Exe = ([IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\src\NebulaDirector.App\bin\Release\net10.0-windows\win-x64\publish\NebulaDirector.exe'))),
    [string]$Work = 'F:\tmp\DiskSavior\raid',
    [int[]]$Discos = @()           # tres discos extra ya existentes (8, 12 y 6 GB); sin esto se crean VHDX
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2

$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Hace falta correr como administrador.' }
if (-not (Test-Path $Exe)) { throw "No encuentro el exe de la App: $Exe (publicar primero single-file self-contained Release win-x64, o pasarlo con -Exe)." }
if ($Discos.Count -ne 0 -and $Discos.Count -ne 3) { throw '-Discos lleva exactamente tres numeros de disco (8, 12 y 6 GB).' }
New-Item -ItemType Directory -Force -Path $Work | Out-Null

$script:vhds = @()
$script:vhdNumbers = @()
$script:failures = @()
$script:checks = 0
$script:isHome = ((Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion').EditionID -like 'Core*')
$script:pools = @()

function Invoke-Diskpart([string[]]$Lines) {
    $f = Join-Path $env:TEMP ('nd-dp-' + [guid]::NewGuid().ToString('N') + '.txt')
    Set-Content -Path $f -Value $Lines -Encoding ASCII
    try {
        $out = & diskpart.exe /s $f
        if ($LASTEXITCODE -ne 0) { throw "diskpart fallo ($LASTEXITCODE): $($out -join "`n")" }
        return $out
    } finally { Remove-Item $f -ErrorAction SilentlyContinue }
}

function Assert-Seguro([int]$Number) {
    $d = Get-Disk -Number $Number -ErrorAction SilentlyContinue
    if (-not $d) {
        # Get-Disk no lista los discos dinamicos ni algunos miembros de pool: se aceptan solo si son de -Discos o VHDX creados aca.
        if ($Discos -contains $Number -or $script:vhdNumbers -contains $Number) { return }
        throw "GUARDIA: Windows no lista el disco $Number y no es de -Discos. Aborto."
    }
    if ($d.IsBoot -or $d.IsSystem) { throw "GUARDIA: el disco $Number es de arranque o de sistema. Aborto." }
    if ($d.BusType -ne 'File Backed Virtual' -and $Discos -notcontains $Number) {
        throw "GUARDIA: el disco $Number tiene BusType '$($d.BusType)' y no esta en -Discos. Aborto."
    }
}

function Clear-TestDisk([int]$Number) {
    Assert-Seguro $Number
    Invoke-Diskpart @("select disk $Number", 'online disk noerr', 'attributes disk clear readonly noerr', 'clean') | Out-Null
}

$script:extra = [System.Collections.Generic.Queue[int]]::new()
foreach ($x in $Discos) { $script:extra.Enqueue($x) }
function New-TestDisk([string]$Name, [int]$SizeMB) {
    if ($script:extra.Count -gt 0) {
        $n = $script:extra.Dequeue()
        Clear-TestDisk $n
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
    $script:vhdNumbers += [int]$new[0].Number
    Assert-Seguro $new[0].Number
    return [int]$new[0].Number
}

# Serie que pide la consola: la del disco o, si no tiene, su UniqueId (como SerieDestino). Para un disco ya en un pool, la del disco fisico.
function Get-Serie([int]$Disk) {
    $d = Get-Disk -Number $Disk
    if ($d.SerialNumber -and $d.SerialNumber.Trim()) { return $d.SerialNumber.Trim() }
    return $d.UniqueId.Trim()
}
function Get-SerieFisica([int]$Disk) {
    $p = Get-PhysicalDisk | Where-Object { $_.DeviceId -eq "$Disk" }
    if ($p.SerialNumber -and $p.SerialNumber.Trim()) { return $p.SerialNumber.Trim() }
    return $p.UniqueId.Trim()
}

function Invoke-Raid([string[]]$RaidArgs) {
    Write-Host ">> raid $($RaidArgs -join ' ')"
    $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
    try { $out = & $Exe raid @RaidArgs 2>&1 | Out-String; $code = $LASTEXITCODE } finally { $ErrorActionPreference = $old }
    Write-Host $out.TrimEnd()
    return @{ Code = $code; Out = $out }
}

function Check([bool]$Ok, [string]$Caso) {
    $script:checks++
    if ($Ok) { Write-Host "  [OK] $Caso" } else { Write-Host "  [FALLA] $Caso" -ForegroundColor Red; $script:failures += $Caso }
}
function Expect-Ok([hashtable]$R, [string]$Caso) { Check ($R.Code -eq 0) "$Caso (codigo $($R.Code))" }
function Expect-Rechazo([hashtable]$R, [string]$Caso) { Check ($R.Code -eq 2) "$Caso (rechazado, codigo $($R.Code))" }

function Get-PoolOrNull([string]$Name) { return (Get-StoragePool -FriendlyName $Name -ErrorAction SilentlyContinue) }

# Letra del volumen del disco virtual (espera a que aparezca).
function Get-VdiskLetter([string]$Name) {
    for ($i = 0; $i -lt 40; $i++) {
        $vd = Get-VirtualDisk -FriendlyName $Name -ErrorAction SilentlyContinue
        if ($vd) {
            $disk = $vd | Get-Disk
            $part = Get-Partition -DiskNumber $disk.Number -ErrorAction SilentlyContinue | Where-Object { $_.DriveLetter -and $_.DriveLetter -ne [char]0 } | Select-Object -First 1
            if ($part) { return [string]$part.DriveLetter }
        }
        Start-Sleep -Seconds 1
    }
    return $null
}

# Escribe 20 MB al azar en la letra, los vuelve a leer y compara el hash.
function Test-Escritura([string]$Letter, [string]$Caso) {
    if (-not $Letter) { Check $false "$Caso : el volumen no tiene letra"; return }
    $f = "${Letter}:\prueba-raid.bin"
    $bytes = New-Object byte[] (20MB)
    [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
    $h1 = [BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash($bytes))
    [IO.File]::WriteAllBytes($f, $bytes)
    Write-VolumeCache -DriveLetter $Letter
    # .NET directo: en Windows PowerShell 5.1 (Server 2016) una letra creada despues de arrancar el proceso no tiene PSDrive y Get-FileHash/Remove-Item dan "Cannot find drive".
    $h2 = [BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash([IO.File]::ReadAllBytes($f))) -replace '-', ''
    Check ($h2 -eq ($h1 -replace '-', '')) "$Caso : escritura y relectura con el mismo hash"
    [IO.File]::Delete($f)
}

function Remove-PoolDePrueba([string]$Name) {
    $p = Get-PoolOrNull $Name
    if (-not $p) { return }
    Get-VirtualDisk -StoragePool $p -ErrorAction SilentlyContinue | Remove-VirtualDisk -Confirm:$false -ErrorAction SilentlyContinue
    Remove-StoragePool -InputObject $p -Confirm:$false -ErrorAction SilentlyContinue
}

function Remove-TestVhds {
    foreach ($p in $script:vhds) {
        try { Invoke-Diskpart @("select vdisk file=`"$p`"", 'detach vdisk') | Out-Null } catch { Write-Warning "No pude desmontar ${p}: $_" }
        Start-Sleep -Milliseconds 500
        Remove-Item $p -Force -ErrorAction SilentlyContinue
    }
    $script:vhds = @()
}

$d8 = $null; $d12 = $null; $d6 = $null
try {
    $d8 = New-TestDisk 'raid-8.vhdx' 8192
    $d12 = New-TestDisk 'raid-12.vhdx' 12288
    $d6 = New-TestDisk 'raid-6.vhdx' 6144
    $s8 = Get-Serie $d8; $s12 = Get-Serie $d12; $s6 = Get-Serie $d6
    $boot = @(Get-Disk | Where-Object { $_.IsBoot -or $_.IsSystem })[0]
    Write-Host "Discos de prueba: $d8 (8 GB), $d12 (12 GB), $d6 (6 GB). Edicion Home: $script:isHome"

    # =============================================================== espejo 8+12
    Write-Host '=== espejo 8+12 ==='
    $script:pools += 'TestEspejo'
    Expect-Rechazo (Invoke-Raid @('create-space', 'TestEspejo', "$d8", "$d12", '--type', 'mirror', '--confirm', 'BORRAR', '--confirm-serial', $s8)) 'espejo con la serie de un solo disco'
    Expect-Rechazo (Invoke-Raid @('create-space', 'TestEspejo', "$d8", "$d12", '--type', 'mirror', '--confirm', 'BORRAR', '--confirm-serial', $s8, '--confirm-serial', 'XXXX')) 'espejo con serie equivocada'
    Expect-Rechazo (Invoke-Raid @('create-space', 'TestEspejo', "$d8", "$d12", '--type', 'mirror', '--confirm', 'BORRAR', '--confirm-serial', $s8, '--confirm-serial', $s12, '--confirm-serial', 'SOBRA')) 'espejo con una serie de mas'
    Expect-Rechazo (Invoke-Raid @('create-space', 'TestEspejo', "$d8", '--type', 'mirror', '--confirm', 'BORRAR', '--confirm-serial', $s8)) 'espejo con un solo disco'
    if ($boot) {
        Expect-Rechazo (Invoke-Raid @('create-space', 'TestEspejo', "$d8", "$($boot.Number)", '--type', 'mirror', '--confirm', 'BORRAR', '--confirm-serial', $s8, '--confirm-serial', (Get-Serie $boot.Number))) 'espejo con el disco de sistema'
    }
    Check (-not (Get-PoolOrNull 'TestEspejo')) 'los rechazos no crearon ningun pool'

    Expect-Ok (Invoke-Raid @('create-space', 'TestEspejo', "$d8", "$d12", '--type', 'mirror', '--confirm', 'BORRAR', '--confirm-serial', $s8, '--confirm-serial', $s12)) 'create-space espejo'
    $vd = Get-VirtualDisk -FriendlyName 'TestEspejo' -ErrorAction SilentlyContinue
    Check ($null -ne $vd) 'espejo: existe el disco virtual'
    if ($vd) {
        Check ($vd.ResiliencySettingName -eq 'Mirror' -and $vd.NumberOfDataCopies -eq 2) 'espejo: Mirror con 2 copias'
        Write-Host "  Tamano $($vd.Size) bytes, FootprintOnPool $($vd.FootprintOnPool) bytes"
        Check ($vd.FootprintOnPool -gt $vd.Size) 'espejo: el footprint en el pool es mayor que el tamano'
    }
    $letra = Get-VdiskLetter 'TestEspejo'
    Check ([bool]$letra -and ((Get-Volume -DriveLetter $letra -ErrorAction SilentlyContinue).FileSystem -eq 'NTFS')) 'espejo: volumen NTFS con letra'
    Test-Escritura $letra 'espejo'
    $r = Invoke-Raid @('list')
    Check ($r.Code -eq 0 -and $r.Out -match 'TestEspejo') 'raid list muestra el pool y el disco virtual'

    # Borrar: con serie equivocada no borra; con las series de los miembros, si.
    Expect-Rechazo (Invoke-Raid @('delete-space', 'TestEspejo', '--confirm', 'BORRAR', '--confirm-serial', 'XXXX')) 'delete-space con serie equivocada'
    Check ($null -ne (Get-PoolOrNull 'TestEspejo')) 'delete-space rechazado: el pool sigue'
    Expect-Rechazo (Invoke-Raid @('delete-space', 'TestEspejo', '--confirm', 'BORRAR', '--confirm-serial', (Get-SerieFisica $d8))) 'delete-space con la serie de un solo miembro'
    Expect-Ok (Invoke-Raid @('delete-space', 'TestEspejo', '--confirm', 'BORRAR', '--confirm-serial', (Get-SerieFisica $d8), '--confirm-serial', (Get-SerieFisica $d12))) 'delete-space con las series de los miembros'
    Start-Sleep -Seconds 3
    Check (-not (Get-PoolOrNull 'TestEspejo')) 'delete-space: el pool ya no existe'
    Check (-not (Get-VirtualDisk -FriendlyName 'TestEspejo' -ErrorAction SilentlyContinue)) 'delete-space: el disco virtual ya no existe'
    Clear-TestDisk $d8; Clear-TestDisk $d12; Clear-TestDisk $d6
    Start-Sleep -Seconds 3
    Check ((Get-PhysicalDisk | Where-Object { $_.DeviceId -eq "$d8" }).CanPool) 'delete-space: el disco 8 GB vuelve a CanPool'

    # =============================================================== paridad 8/12/6
    Write-Host '=== paridad 8/12/6 ==='
    $script:pools += 'TestParidad'
    Expect-Rechazo (Invoke-Raid @('create-space', 'TestParidad', "$d8", "$d12", '--type', 'parity', '--confirm', 'BORRAR', '--confirm-serial', $s8, '--confirm-serial', $s12)) 'paridad con 2 discos'
    Expect-Ok (Invoke-Raid @('create-space', 'TestParidad', "$d8", "$d12", "$d6", '--type', 'parity', '--confirm', 'BORRAR', '--confirm-serial', $s8, '--confirm-serial', $s12, '--confirm-serial', $s6)) 'create-space paridad'
    $vd = Get-VirtualDisk -FriendlyName 'TestParidad' -ErrorAction SilentlyContinue
    Check ($null -ne $vd) 'paridad: existe el disco virtual'
    if ($vd) { Check ($vd.ResiliencySettingName -eq 'Parity' -and $vd.NumberOfColumns -eq 3) 'paridad: Parity con 3 columnas' }
    Test-Escritura (Get-VdiskLetter 'TestParidad') 'paridad'
    Expect-Ok (Invoke-Raid @('delete-space', 'TestParidad', '--confirm', 'BORRAR', '--confirm-serial', (Get-SerieFisica $d8), '--confirm-serial', (Get-SerieFisica $d12), '--confirm-serial', (Get-SerieFisica $d6))) 'delete-space paridad'
    Start-Sleep -Seconds 3
    Check (-not (Get-PoolOrNull 'TestParidad')) 'paridad: el pool ya no existe'
    Clear-TestDisk $d8; Clear-TestDisk $d12; Clear-TestDisk $d6
    Start-Sleep -Seconds 3

    # =============================================================== simple fino
    Write-Host '=== simple fino (thin) ==='
    $script:pools += 'TestFino'
    Expect-Ok (Invoke-Raid @('create-space', 'TestFino', "$d12", '--type', 'simple', '--thin', '--size', '20G', '--confirm', 'BORRAR', '--confirm-serial', $s12)) 'create-space simple thin de 20 GB sobre un disco de 12 GB'
    $vd = Get-VirtualDisk -FriendlyName 'TestFino' -ErrorAction SilentlyContinue
    Check ($null -ne $vd) 'fino: existe el disco virtual'
    if ($vd) { Check ($vd.ProvisioningType -eq 'Thin' -and $vd.ResiliencySettingName -eq 'Simple') 'fino: Simple con aprovisionamiento Thin' }
    Test-Escritura (Get-VdiskLetter 'TestFino') 'fino'
    Expect-Ok (Invoke-Raid @('delete-space', 'TestFino', '--confirm', 'BORRAR', '--confirm-serial', (Get-SerieFisica $d12))) 'delete-space fino'
    Start-Sleep -Seconds 3
    Check (-not (Get-PoolOrNull 'TestFino')) 'fino: el pool ya no existe'
    Clear-TestDisk $d8; Clear-TestDisk $d12; Clear-TestDisk $d6
    Start-Sleep -Seconds 3

    # =============================================================== dinamico stripe
    Write-Host '=== dinamico stripe 8+12 ==='
    $conf = @('--confirm', 'BORRAR', '--confirm-serial', $s8, '--confirm-serial', $s12)
    if ($script:isHome) {
        Expect-Rechazo (Invoke-Raid (@('create-dynamic', 'stripe', "$d8", "$d12") + $conf)) 'dinamico en Windows Home se rechaza'
    }
    else {
        Expect-Rechazo (Invoke-Raid @('create-dynamic', 'stripe', "$d8", "$d12", '--confirm', 'BORRAR', '--confirm-serial', $s8)) 'dinamico con la serie de un solo disco'
        Expect-Ok (Invoke-Raid (@('create-dynamic', 'stripe', "$d8", "$d12") + $conf)) 'create-dynamic stripe'
        Start-Sleep -Seconds 5
        $dp = (Invoke-Diskpart @('list disk')) -join "`n"
        Write-Host $dp
        Check ($dp -match "Disk $d8\s.*\*") 'dinamico: diskpart marca el disco 8 GB como Dyn'
        Check ($dp -match "Disk $d12\s.*\*") 'dinamico: diskpart marca el disco 12 GB como Dyn'
        $vol = Get-Volume | Where-Object { $_.DriveLetter -and $_.FileSystem -eq 'NTFS' -and $_.Size -gt 15GB -and $_.Size -lt 17GB } | Select-Object -First 1
        Check ($null -ne $vol) 'dinamico: hay un volumen NTFS de unos 16 GB (stripe 8+8 menos margen)'
        if ($vol) { Test-Escritura ([string]$vol.DriveLetter) 'dinamico stripe' }
        $r = Invoke-Raid @('list')
        Check ($r.Code -eq 0 -and $r.Out -match "$d8" -and $r.Out -match "$d12") 'raid list muestra los discos dinamicos'
        $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
        try { $o = & $Exe part clean "$d8" --confirm BORRAR --confirm-serial $s8 2>&1 | Out-String; $oc = $LASTEXITCODE } finally { $ErrorActionPreference = $old }
        Check ($oc -eq 2) "part clean sobre un disco dinamico se rechaza (codigo $oc)"
    }
}
finally {
    foreach ($p in $script:pools) { try { Remove-PoolDePrueba $p } catch { Write-Warning "No pude borrar el pool ${p}: $_" } }
    foreach ($n in @($d8, $d12, $d6)) {
        if ($null -ne $n) { try { Clear-TestDisk $n } catch { Write-Warning "No pude limpiar el disco ${n}: $_" } }
    }
    Remove-TestVhds
}

Write-Host ''
if ($script:failures.Count -eq 0) { Write-Host "TODO OK: $($script:checks) verificaciones." -ForegroundColor Green; exit 0 }
Write-Host "FALLARON $($script:failures.Count) de $($script:checks) verificaciones:" -ForegroundColor Red
$script:failures | ForEach-Object { Write-Host "  - $_" -ForegroundColor Red }
exit 1
