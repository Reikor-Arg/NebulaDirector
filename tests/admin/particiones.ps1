# SPDX-License-Identifier: GPL-3.0-or-later
<#
 Prueba de punta a punta de las operaciones de disco (NebulaDirector part ...) con discos virtuales VHDX. REQUIERE ADMIN.
 - Windows 11 Home no tiene New-VHD: los VHDX se crean y montan con diskpart.
 - Solo toca discos con BusType "File Backed Virtual" (o los de -Discos, que no pueden ser de arranque ni de sistema).
 - Verifica el EFECTO de cada operacion con Get-Disk / Get-Partition / Get-Volume, no solo el codigo de salida.
 - Casos: init, create (NTFS/exFAT/FAT32), label, letter, resize (achicar y agrandar con un archivo de control),
   format y delete con confirmacion (sin ella, con serie equivocada y correcta), rechazo del disco de sistema,
   clean, convert de disco vacio MBR<->GPT, active (MBR), ReFS (en Home se espera el rechazo) y Dev Drive (con -ConDevDrive, necesita Windows 11).
 - NO prueba mbr2gpt (necesita un disco de sistema MBR en una VM con BIOS): se prueba aparte.
 Uso: powershell -ExecutionPolicy Bypass -File tests\admin\particiones.ps1 -Exe D:\ruta\NebulaDirector.exe [-Discos 7,8] [-ConDevDrive]
#>
param(
    [string]$Exe = ([IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\src\NebulaDirector.App\bin\Release\net10.0-windows\win-x64\publish\NebulaDirector.exe'))),
    [string]$Work = 'F:\tmp\DiskSavior\vhd',
    [int[]]$Discos = @(),          # discos extra ya existentes (por ejemplo los de la VM); sin esto se crean VHDX
    [switch]$ConDevDrive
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
$script:edition = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion').EditionID
# ReFS comun solo se puede formatear en Enterprise, Pro for Workstations y Server: en Home y Pro se espera el rechazo (Dev Drive si anda en Pro).
$script:isHome = ($script:edition -notmatch 'Enterprise|Workstation|Server')

function Invoke-Diskpart([string[]]$Lines) {
    $f = Join-Path $env:TEMP ('nd-dp-' + [guid]::NewGuid().ToString('N') + '.txt')
    Set-Content -Path $f -Value $Lines -Encoding ASCII
    try {
        $out = & diskpart.exe /s $f
        if ($LASTEXITCODE -ne 0) { throw "diskpart fallo ($LASTEXITCODE): $($out -join "`n")" }
        return $out
    } finally { Remove-Item $f -ErrorAction SilentlyContinue }
}

# Guardia obligatoria: nunca se toca un disco de arranque o de sistema, y solo virtuales (salvo los pasados en -Discos).
function Assert-Seguro([int]$Number) {
    $d = Get-Disk -Number $Number
    if ($d.IsBoot -or $d.IsSystem) { throw "GUARDIA: el disco $Number es de arranque o de sistema. Aborto." }
    if ($d.BusType -ne 'File Backed Virtual' -and $Discos -notcontains $Number) {
        throw "GUARDIA: el disco $Number tiene BusType '$($d.BusType)' y no esta en -Discos. Aborto."
    }
}

# Disco RAW nuevo: un VHDX expandable (sin inicializar) o el siguiente de -Discos (se limpia a RAW).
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

function Get-FreeLetter([string[]]$Not = @()) {
    $used = @((Get-PSDrive -PSProvider FileSystem).Name) + $Not
    foreach ($c in [char[]]'ZYXWVUTSRQPONMLKJIHGFED') { if ($used -notcontains [string]$c) { return [string]$c } }
    throw 'No quedan letras.'
}

function Get-Serie([int]$Disk) {
    $d = Get-Disk -Number $Disk
    if ($d.SerialNumber -and $d.SerialNumber.Trim()) { return $d.SerialNumber.Trim() }
    return $d.UniqueId.Trim()
}

# Corre "NebulaDirector part ..." y devuelve @{ Code; Out }. El codigo de salida se verifica aparte.
function Invoke-Part([string[]]$PartArgs) {
    Write-Host ">> part $($PartArgs -join ' ')"
    # PS 5.1 con ErrorActionPreference=Stop vuelve excepcion el stderr redirigido: se baja a Continue solo aca.
    $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
    try { $out = & $Exe part @PartArgs 2>&1 | Out-String; $code = $LASTEXITCODE } finally { $ErrorActionPreference = $old }
    Write-Host $out.TrimEnd()
    return @{ Code = $code; Out = $out }
}

function Check([bool]$Ok, [string]$Caso) {
    $script:checks++
    if ($Ok) { Write-Host "  [OK] $Caso" } else { Write-Host "  [FALLA] $Caso" -ForegroundColor Red; $script:failures += $Caso }
}

function Expect-Ok([hashtable]$R, [string]$Caso) { Check ($R.Code -eq 0) "$Caso (codigo $($R.Code))" }
function Expect-Rechazo([hashtable]$R, [string]$Caso) { Check ($R.Code -eq 2) "$Caso (rechazado, codigo $($R.Code))" }

# En GPT, `part init` crea primero una MSR (tipo Reserved, ~16 MB): las particiones de datos se identifican
# por orden de offset (sin contar la Reserved), nunca por su numero de Windows. Idx es 1-based.
function Get-Data([int]$Disk) {
    return @(Get-Partition -DiskNumber $Disk -ErrorAction SilentlyContinue | Where-Object { $_.Type -ne 'Reserved' } | Sort-Object Offset)
}
function Pn([int]$Disk, [int]$Idx) { return @(Get-Data $Disk)[$Idx - 1].PartitionNumber }
function Get-Part([int]$Disk, [int]$Idx) { return (Get-Partition -DiskNumber $Disk -PartitionNumber (Pn $Disk $Idx)) }
function Wait-Partitions([int]$Disk, [int]$Count) {
    for ($i = 0; $i -lt 30; $i++) {
        if (@(Get-Data $Disk).Count -eq $Count) { return }
        Start-Sleep -Seconds 1
    }
}
function Get-Vol([int]$Disk, [int]$Idx) {
    Start-Sleep -Seconds 2
    return (Get-Part $Disk $Idx | Get-Volume)
}

try {
    # =============================================================== init + create
    Write-Host '=== init y create ==='
    $d = New-TestDisk 'part-a.vhdx' 2000
    $serie = Get-Serie $d
    Check ((Get-Disk -Number $d).PartitionStyle -eq 'RAW') "el disco $d arranca RAW"

    Expect-Ok (Invoke-Part @('init', "$d", '--style', 'gpt')) 'init gpt'
    Check ((Get-Disk -Number $d).PartitionStyle -eq 'GPT') 'init: el disco quedo GPT'
    Expect-Rechazo (Invoke-Part @('init', "$d", '--style', 'mbr')) 'init de un disco ya inicializado'

    $l1 = Get-FreeLetter
    Expect-Ok (Invoke-Part @('create', "$d", '--length', '300M', '--fs', 'ntfs', '--label', 'T1', '--letter', $l1)) 'create NTFS con letra'
    Wait-Partitions $d 1
    $v = Get-Vol $d 1
    Check ($v.FileSystem -eq 'NTFS' -and $v.FileSystemLabel -eq 'T1') 'create: NTFS con etiqueta T1'
    Check ((Get-Part $d 1).DriveLetter -eq [char]$l1) "create: letra $l1"
    Check ([math]::Abs((Get-Part $d 1).Size - 300MB) -lt 2MB) 'create: tamano 300 MB'

    Expect-Ok (Invoke-Part @('create', "$d", '--length', '200M', '--fs', 'exfat', '--label', 'T2')) 'create exFAT sin letra'
    Wait-Partitions $d 2
    $v = Get-Vol $d 2
    Check ($v.FileSystem -eq 'exFAT' -and $v.FileSystemLabel -eq 'T2') 'create: exFAT con etiqueta T2'

    Expect-Ok (Invoke-Part @('create', "$d", '--length', '100M', '--fs', 'fat32', '--label', 'T3')) 'create FAT32'
    Wait-Partitions $d 3
    Check ((Get-Vol $d 3).FileSystem -eq 'FAT32') 'create: FAT32'

    Expect-Rechazo (Invoke-Part @('create', "$d", '--offset', '1M', '--length', '10M', '--fs', 'ntfs')) 'create encima de una particion existente'
    Check (@(Get-Data $d).Count -eq 3) 'create rechazado: siguen 3 particiones'

    # =============================================================== label y letter
    Write-Host '=== label y letter ==='
    Expect-Ok (Invoke-Part @('label', "$d", "$(Pn $d 1)", '--label', 'NUEVO')) 'label'
    Check ((Get-Vol $d 1).FileSystemLabel -eq 'NUEVO') 'label: Get-Volume ve NUEVO'
    Expect-Rechazo (Invoke-Part @('label', "$d", "$(Pn $d 1)", '--label', ('x' * 40))) 'label demasiado larga'

    $l2 = Get-FreeLetter @($l1)
    Expect-Ok (Invoke-Part @('letter', "$d", "$(Pn $d 1)", '--letter', $l2)) 'letter cambiar'
    Start-Sleep -Seconds 2
    Check ((Get-Part $d 1).DriveLetter -eq [char]$l2) "letter: ahora $l2"
    Expect-Rechazo (Invoke-Part @('letter', "$d", "$(Pn $d 1)", '--letter', 'C')) 'letter con una letra en uso'
    Expect-Ok (Invoke-Part @('letter', "$d", "$(Pn $d 1)", '--remove')) 'letter quitar'
    Start-Sleep -Seconds 2
    $dl = (Get-Part $d 1).DriveLetter
    Check (-not $dl -or $dl -eq [char]0) 'letter: la particion quedo sin letra'
    Expect-Ok (Invoke-Part @('letter', "$d", "$(Pn $d 1)", '--letter', $l1)) 'letter devolver la original'

    # =============================================================== resize con archivo de control
    Write-Host '=== resize ==='
    Start-Sleep -Seconds 2
    $control = "${l1}:\control.bin"
    $bytes = New-Object byte[] 5000000
    (New-Object Random 42).NextBytes($bytes)
    [IO.File]::WriteAllBytes($control, $bytes)
    $h0 = (Get-FileHash $control -Algorithm SHA256).Hash
    Expect-Ok (Invoke-Part @('resize', "$d", "$(Pn $d 1)", '--size', '200M')) 'resize achicar a 200M'
    Start-Sleep -Seconds 2
    Check ([math]::Abs((Get-Part $d 1).Size - 200MB) -lt 2MB) 'resize: la particion mide 200 MB'
    Check ((Test-Path $control) -and ((Get-FileHash $control -Algorithm SHA256).Hash -eq $h0)) 'resize: el archivo de control sigue igual'
    Expect-Ok (Invoke-Part @('resize', "$d", "$(Pn $d 1)", '--size', '280M')) 'resize agrandar a 280M'
    Start-Sleep -Seconds 2
    Check ([math]::Abs((Get-Part $d 1).Size - 280MB) -lt 2MB) 'resize: la particion mide 280 MB'
    Check ((Get-FileHash $control -Algorithm SHA256).Hash -eq $h0) 'resize: el archivo de control sigue igual tras agrandar'
    Expect-Rechazo (Invoke-Part @('resize', "$d", "$(Pn $d 1)", '--size', '2M')) 'resize por debajo del minimo que admite Windows'

    # =============================================================== format y delete: la confirmacion de verdad protege
    Write-Host '=== format y delete con confirmacion ==='
    Expect-Rechazo (Invoke-Part @('format', "$d", "$(Pn $d 1)", '--fs', 'ntfs')) 'format sin --confirm'
    Check (Test-Path $control) 'format sin confirmar: los datos siguen'
    Expect-Rechazo (Invoke-Part @('format', "$d", "$(Pn $d 1)", '--fs', 'ntfs', '--confirm', 'BORRAR', '--confirm-serial', 'SERIE-EQUIVOCADA')) 'format con serie equivocada'
    Check (Test-Path $control) 'format con serie equivocada: los datos siguen'
    Expect-Rechazo (Invoke-Part @('delete', "$d", "$(Pn $d 1)", '--confirm', 'borrar', '--confirm-serial', $serie)) 'delete con la palabra en minusculas'
    Check (@(Get-Data $d).Count -eq 3) 'delete sin confirmar bien: siguen 3 particiones'

    Expect-Ok (Invoke-Part @('format', "$d", "$(Pn $d 1)", '--fs', 'ntfs', '--label', 'LIMPIA', '--confirm', 'BORRAR', '--confirm-serial', $serie)) 'format con confirmacion'
    Start-Sleep -Seconds 2
    Check ((Get-Vol $d 1).FileSystemLabel -eq 'LIMPIA') 'format: etiqueta LIMPIA'
    Check (-not (Test-Path $control)) 'format: el archivo de control ya no esta'

    Expect-Ok (Invoke-Part @('delete', "$d", "$(Pn $d 3)", '--confirm', 'ERASE', '--confirm-serial', $serie)) 'delete con confirmacion'
    Start-Sleep -Seconds 2
    Check (@(Get-Data $d).Count -eq 2) 'delete: quedan 2 particiones'

    # =============================================================== ReFS
    Write-Host '=== ReFS ==='
    if ($script:isHome) {
        Expect-Rechazo (Invoke-Part @('format', "$d", "$(Pn $d 2)", '--fs', 'refs', '--confirm', 'BORRAR', '--confirm-serial', $serie)) 'ReFS comun (Home o Pro) se rechaza'
    } else {
        # ReFS comun no formatea por debajo de ~2 GB (validado en Server 2025): disco aparte con una particion de 3 GB.
        $dr = New-TestDisk 'part-refs.vhdx' 4096
        $serieR = Get-Serie $dr
        Expect-Ok (Invoke-Part @('init', "$dr", '--style', 'gpt')) 'init gpt (ReFS)'
        Expect-Ok (Invoke-Part @('create', "$dr", '--length', '3G')) 'create 3G sin formato (ReFS)'
        Wait-Partitions $dr 1
        Expect-Ok (Invoke-Part @('format', "$dr", "$(Pn $dr 1)", '--fs', 'refs', '--label', 'REFS', '--confirm', 'BORRAR', '--confirm-serial', $serieR)) 'format ReFS'
        Start-Sleep -Seconds 2
        Check ((Get-Vol $dr 1).FileSystem -eq 'ReFS') 'format: ReFS'
    }

    # =============================================================== rechazo del disco de sistema
    Write-Host '=== disco de sistema ==='
    $sys = (Get-Disk | Where-Object { $_.IsSystem -or $_.IsBoot } | Select-Object -First 1).Number
    $antes = @(Get-Partition -DiskNumber $sys).Count
    Expect-Rechazo (Invoke-Part @('clean', "$sys", '--confirm', 'BORRAR', '--confirm-serial', (Get-Serie $sys))) 'clean del disco de sistema'
    Expect-Rechazo (Invoke-Part @('delete', "$sys", '1', '--confirm', 'BORRAR', '--confirm-serial', (Get-Serie $sys))) 'delete en el disco de sistema'
    Check (@(Get-Partition -DiskNumber $sys).Count -eq $antes) 'el disco de sistema no cambio'

    # =============================================================== clean, convert, active
    Write-Host '=== clean, convert y active ==='
    Expect-Ok (Invoke-Part @('clean', "$d", '--confirm', 'BORRAR', '--confirm-serial', $serie)) 'clean'
    Start-Sleep -Seconds 2
    Check ((Get-Disk -Number $d).PartitionStyle -eq 'RAW') 'clean: el disco quedo RAW'

    Expect-Ok (Invoke-Part @('init', "$d", '--style', 'mbr')) 'init mbr'
    Check ((Get-Disk -Number $d).PartitionStyle -eq 'MBR') 'init: MBR'
    Expect-Ok (Invoke-Part @('create', "$d", '--length', '200M', '--fs', 'ntfs', '--label', 'ACT1')) 'create en MBR (1)'
    Wait-Partitions $d 1
    Expect-Ok (Invoke-Part @('create', "$d", '--length', '200M', '--fs', 'ntfs', '--label', 'ACT2')) 'create en MBR (2)'
    Wait-Partitions $d 2
    Expect-Ok (Invoke-Part @('active', "$d", '2')) 'active en MBR'
    Start-Sleep -Seconds 2
    Check ((Get-Partition -DiskNumber $d -PartitionNumber 2).IsActive) 'active: la particion 2 quedo activa'
    Expect-Rechazo (Invoke-Part @('convert', "$d", '--to', 'gpt')) 'convert MBR con datos de un disco que no es de sistema'

    Expect-Ok (Invoke-Part @('clean', "$d", '--confirm', 'BORRAR', '--confirm-serial', $serie)) 'clean antes de convertir'
    Expect-Ok (Invoke-Part @('init', "$d", '--style', 'mbr')) 'init mbr (2)'
    Expect-Ok (Invoke-Part @('convert', "$d", '--to', 'gpt')) 'convert disco vacio MBR a GPT'
    Check ((Get-Disk -Number $d).PartitionStyle -eq 'GPT') 'convert: GPT'
    Expect-Ok (Invoke-Part @('convert', "$d", '--to', 'mbr')) 'convert disco vacio GPT a MBR'
    Check ((Get-Disk -Number $d).PartitionStyle -eq 'MBR') 'convert: MBR'
    Expect-Rechazo (Invoke-Part @('init', "$d", '--style', 'gpt')) 'init sobre un disco ya inicializado'

    # =============================================================== Dev Drive (Windows 11, disco de 64 GB expandable)
    if ($ConDevDrive) {
        Write-Host '=== Dev Drive ==='
        $dd = New-TestDisk 'part-devdrive.vhdx' 65536
        $serieDd = Get-Serie $dd
        Expect-Ok (Invoke-Part @('init', "$dd", '--style', 'gpt')) 'init gpt (Dev Drive)'
        Expect-Ok (Invoke-Part @('create', "$dd", '--length', '55G')) 'create 55G sin formato'
        Wait-Partitions $dd 1
        $ld = Get-FreeLetter
        Expect-Ok (Invoke-Part @('letter', "$dd", "$(Pn $dd 1)", '--letter', $ld)) 'letter para el Dev Drive'
        Expect-Ok (Invoke-Part @('format', "$dd", "$(Pn $dd 1)", '--fs', 'refs', '--devdrive', '--label', 'DEVDRIVE', '--confirm', 'BORRAR', '--confirm-serial', $serieDd)) 'format Dev Drive'
        Start-Sleep -Seconds 3
        Check ((Get-Vol $dd 1).FileSystem -eq 'ReFS') 'Dev Drive: ReFS'
        $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
        try { $q = & fsutil.exe devdrv query "${ld}:" 2>&1 | Out-String; $qc = $LASTEXITCODE } finally { $ErrorActionPreference = $old }
        Write-Host $q.TrimEnd()
        Check ($qc -eq 0 -and $q -match '(?i)is a (trusted )?developer volume') "Dev Drive: fsutil devdrv query ${ld}: lo reconoce"
        Expect-Rechazo (Invoke-Part @('format', "$dd", "$(Pn $dd 1)", '--fs', 'ntfs', '--devdrive', '--confirm', 'BORRAR', '--confirm-serial', $serieDd)) 'Dev Drive con NTFS se rechaza'
    }
}
finally {
    Remove-TestVhds
}

Write-Host ''
if ($script:failures.Count -eq 0) { Write-Host "TODO OK: $($script:checks) verificaciones." -ForegroundColor Green; exit 0 }
Write-Host "FALLARON $($script:failures.Count) de $($script:checks) verificaciones:" -ForegroundColor Red
$script:failures | ForEach-Object { Write-Host "  - $_" -ForegroundColor Red }
exit 1
