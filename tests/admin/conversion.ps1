# SPDX-License-Identifier: GPL-3.0-or-later
<#
 Prueba de punta a punta de la conversion en el mismo disco (NebulaDirector convert ...) con un VHDX. REQUIERE ADMIN.
 - Si OpenZFS no esta instalado, el propio convert lo instala (no lo desinstala al final).
 - Solo toca discos con BusType "File Backed Virtual" (o el de -Disco, que no puede ser de arranque ni de sistema).
 - Casos: (0) --confirm-serial equivocada: rechazada sin tocar nada; (1) falla a proposito ANTES de borrar el NTFS (se ocupan todas
   las letras libres con subst, asi el paso "crear el pool" no encuentra letra temporal): hay que ver la particion A entera, con su
   letra, sus hashes iguales, sin particiones ni pools de sobra y sin diario; (2) convert --to zfs completo: hashes iguales, la letra
   original ahora es ZFS, el pool ocupa toda la particion, lz4, scrub sin errores y sin diario.
 - Verifica el EFECTO de cada paso (particiones, zpool, Win32_LogicalDisk, hashes), no solo el codigo de salida.
 Uso: powershell -ExecutionPolicy Bypass -File tests\admin\conversion.ps1 -Exe D:\ruta\NebulaDirector.exe [-Disco 7]
#>
param(
    [string]$Exe = ([IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\src\NebulaDirector.App\bin\Release\net10.0-windows\win-x64\publish\NebulaDirector.exe'))),
    [string]$Work = 'F:\tmp\DiskSavior\conversion',
    [int]$Disco = -1,              # un disco extra ya existente (por ejemplo el de la VM, de 6 GB o mas); sin esto se crea un VHDX
    [switch]$ConDevDrive           # caso 3: convert --to devdrive sobre un VHDX expandable de 64 GB (Windows 11)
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
$script:substs = @()

function Check([bool]$Ok, [string]$Caso) {
    $script:checks++
    if ($Ok) { Write-Host "  [OK] $Caso" } else { Write-Host "  [FALLA] $Caso" -ForegroundColor Red; $script:failures += $Caso }
}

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
    $d = Get-Disk -Number $Number
    if ($d.IsBoot -or $d.IsSystem) { throw "GUARDIA: el disco $Number es de arranque o de sistema. Aborto." }
    if ($d.BusType -ne 'File Backed Virtual' -and $Disco -ne $Number) {
        throw "GUARDIA: el disco $Number tiene BusType '$($d.BusType)' y no es -Disco. Aborto."
    }
}

function New-TestDisk([string]$Name, [int]$SizeMB, [switch]$SoloVhdx) {
    if ($Disco -ge 0 -and -not $SoloVhdx) {
        Assert-Seguro $Disco
        Invoke-Diskpart @("select disk $Disco", 'online disk noerr', 'attributes disk clear readonly noerr', 'clean') | Out-Null
        Start-Sleep -Seconds 2
        return $Disco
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

function Get-Diario([string]$Serie) {
    $safe = ($Serie -replace '[^A-Za-z0-9_-]', '_')
    return Join-Path $env:ProgramData "NebulaDirector\estado\conversion-$safe.tsv"
}

# Corre "NebulaDirector convert ..." y devuelve @{ Code; Out }.
function Invoke-Convert([string[]]$ConvArgs) {
    Write-Host ">> convert $($ConvArgs -join ' ')"
    $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
    try { $out = & $Exe convert @ConvArgs 2>&1 | Out-String; $code = $LASTEXITCODE } finally { $ErrorActionPreference = $old }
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

function Invoke-Zpool([string[]]$ZpoolArgs) {
    $zpool = Join-Path (Get-ZfsDir) 'zpool.exe'
    $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
    try { $out = & $zpool @ZpoolArgs 2>&1 | Out-String; $code = $LASTEXITCODE } finally { $ErrorActionPreference = $old }
    return @{ Code = $code; Out = $out }
}

function Get-Hashes([string]$Dir) {
    $h = @{}
    # Se ignoran las carpetas del sistema de NTFS (System Volume Information, $RECYCLE.BIN): no son datos y no se pueden leer.
    Get-ChildItem -LiteralPath $Dir -File -Recurse -Force -ErrorAction SilentlyContinue | Where-Object { $_.FullName -notmatch '\\(System Volume Information|\$RECYCLE\.BIN)(\\|$)' } | ForEach-Object {
        $h[$_.FullName.Substring($Dir.Length)] = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
    }
    return $h
}
function Same-Hashes($A, $B) {
    if ($A.Count -ne $B.Count) { return $false }
    foreach ($k in $A.Keys) { if (-not $B.ContainsKey($k) -or $B[$k] -ne $A[$k]) { return $false } }
    return $true
}

# Ocupa con subst todas las letras libres (menos las indicadas): el convert no encuentra letra temporal para el pool.
function Block-Letters([string[]]$Keep) {
    $used = @((Get-PSDrive -PSProvider FileSystem).Name)
    $dir = Join-Path $Work 'subst'
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    foreach ($c in [char[]]'DEFGHIJKLMNOPQRSTUVWXYZ') {
        $s = [string]$c
        if ($used -contains $s -or $Keep -contains $s) { continue }
        & subst.exe "${s}:" $dir | Out-Null
        if ($LASTEXITCODE -eq 0) { $script:substs += $s }
    }
}
function Release-Letters {
    foreach ($s in $script:substs) { & subst.exe "${s}:" /d | Out-Null }
    $script:substs = @()
}

$diario = $null
try {
    Write-Host '=== preparacion: disco GPT con una particion NTFS y datos ==='
    $d = New-TestDisk 'conv.vhdx' 6144
    Initialize-Disk -Number $d -PartitionStyle GPT
    $pA = New-Partition -DiskNumber $d -UseMaximumSize -AssignDriveLetter   # todo el disco: el pool final debe ocupar ~todo el disco
    Format-Volume -Partition $pA -FileSystem NTFS -NewFileSystemLabel 'ConvTest' -Confirm:$false | Out-Null
    $pA = Get-Partition -DiskNumber $d -PartitionNumber $pA.PartitionNumber
    $letra = [string]$pA.DriveLetter
    $sizeA = [int64]$pA.Size
    $sizeDisco = [int64](Get-Disk -Number $d).Size
    $guidA = $pA.Guid
    $numA = [int]$pA.PartitionNumber
    $serie = Get-Serie $d
    $diario = Get-Diario $serie
    Check ($letra -match '^[A-Z]$') "la particion NTFS tiene letra ($letra)"

    $datos = "${letra}:\datos"
    New-Item -ItemType Directory -Force -Path "$datos\sub\profundo" | Out-Null
    $rnd = New-Object Random 7
    for ($i = 0; $i -lt 40; $i++) {
        $b = New-Object byte[] (($rnd.Next(1, 600)) * 1024)
        $rnd.NextBytes($b)
        $carpeta = if ($i % 3 -eq 0) { "$datos\sub\profundo" } elseif ($i % 3 -eq 1) { "$datos\sub" } else { $datos }
        [IO.File]::WriteAllBytes((Join-Path $carpeta "archivo$i.bin"), $b)
    }
    $grande = New-Object byte[] (300MB); $rnd.NextBytes($grande)
    [IO.File]::WriteAllBytes("$datos\grande.bin", $grande); $grande = $null
    [IO.File]::WriteAllText("$datos\acentos-ñandú.txt", 'contenido con acentos: áéíóú ñ', [Text.Encoding]::UTF8)
    $h0 = Get-Hashes "${letra}:\"
    Check ($h0.Count -ge 42) "se escribieron $($h0.Count) archivos con hash"

    # --- 0. serie equivocada: rechazada antes de tocar nada ---
    Write-Host '=== caso 0: serie equivocada ==='
    $r = Invoke-Convert @("${d}:$numA", '--to', 'zfs', '--confirm', 'BORRAR', '--confirm-serial', 'SERIE-EQUIVOCADA')
    Check ($r.Code -eq 2) 'convert con la serie equivocada: rechazado (codigo 2)'
    Check ([int64](Get-Partition -DiskNumber $d -PartitionNumber $numA).Size -eq $sizeA) 'la particion no cambio de tamano'
    Check (-not (Test-Path $diario)) 'no se creo diario'
    $r = Invoke-Convert @("${d}:$numA", '--to', 'zfs')
    Check ($r.Code -eq 2) 'convert sin --confirm: rechazado'

    # --- 1. falla a proposito antes de borrar el NTFS ---
    Write-Host '=== caso 1: falla antes de borrar A (sin letras libres para el pool) ==='
    Block-Letters @($letra)
    Check ($script:substs.Count -ge 3) "se ocuparon $($script:substs.Count) letras con subst"
    $r = Invoke-Convert @("${d}:$numA", '--to', 'zfs', '--confirm', 'BORRAR', '--confirm-serial', $serie)
    Release-Letters
    Check ($r.Code -eq 2) "el convert fallo y quedo abortado (codigo $($r.Code))"
    Start-Sleep -Seconds 3
    $parts = @(Get-Partition -DiskNumber $d | Where-Object { $_.Type -ne 'Reserved' })
    Check ($parts.Count -eq 1) "queda UNA sola particion de datos (hay $($parts.Count)): se borro la temporal"
    $pA2 = Get-Partition -DiskNumber $d -PartitionNumber $numA
    Check ($pA2.Guid -eq $guidA) 'es la misma particion (mismo GUID)'
    Check ([string]$pA2.DriveLetter -eq $letra) "conserva la letra ${letra}:"
    Check ([math]::Abs([int64]$pA2.Size - $sizeA) -le 1MB) "volvio al tamano original ($($pA2.Size) de $sizeA)"
    $vol = Get-Volume -DriveLetter $letra
    Check ($vol.FileSystem -eq 'NTFS' -and $vol.FileSystemLabel -eq 'ConvTest') 'sigue siendo NTFS con su etiqueta'
    Check (Same-Hashes $h0 (Get-Hashes "${letra}:\")) 'los datos originales estan intactos (hashes iguales)'
    if (Get-ZfsDir) { Check (-not (Invoke-Zpool @('list', '-H', '-o', 'name')).Out.Trim()) 'no quedo ningun pool' }
    Check (-not (Test-Path $diario)) 'el diario se borro (todo revertido)'
    $dpv = (Invoke-Diskpart @("select volume $letra", 'detail volume')) -join "`n"
    Check ($dpv -match '(Read-only|Solo lectura)\s*:\s*No') 'el revert quito el atributo solo lectura del volumen (diskpart detail volume)'
    try { Set-Content -Path "${letra}:\ro-prueba.txt" -Value 'x' -ErrorAction Stop; Remove-Item "${letra}:\ro-prueba.txt"; Check $true 'se puede escribir en A tras el revert' } catch { Check $false "no se puede escribir en A: $_" }

    # --- 2. conversion completa a ZFS ---
    Write-Host '=== caso 2: convert --to zfs ==='
    $r = Invoke-Convert @("${d}:$numA", '--to', 'zfs', '--confirm', 'BORRAR', '--confirm-serial', $serie)
    Check ($r.Code -eq 0) "convert --to zfs (codigo $($r.Code))"
    Start-Sleep -Seconds 3
    $ld = Get-CimInstance Win32_LogicalDisk -Filter "DeviceID='${letra}:'"
    Check ($null -ne $ld -and $ld.FileSystem -eq 'ZFS') "la letra ${letra}: ahora es un volumen ZFS"
    Check (Same-Hashes $h0 (Get-Hashes "${letra}:\")) 'hashes iguales en el pool (todos los archivos)'
    $parts = @(Get-Partition -DiskNumber $d | Where-Object { $_.Type -ne 'Reserved' })
    Check ($parts.Count -eq 1) "queda UNA sola particion de datos (hay $($parts.Count))"
    $pc = $parts[0]
    Check ($pc.Guid -ne $guidA) 'la particion es nueva (no la NTFS original)'
    Check ([math]::Abs([int64]$pc.Size - $sizeA) -le 2MB) "la particion ocupa lo que ocupaba la NTFS ($($pc.Size) de $sizeA)"
    $pool = "Pool$letra"
    $l = Invoke-Zpool @('list', '-Hp')
    Check ($l.Out -match "^$pool\s" -and $l.Out -match 'ONLINE') "el pool $pool esta ONLINE"
    $poolSize = [int64](($l.Out -split "`t")[1])
    Check ($poolSize -ge ([int64]$pc.Size * 0.95)) "el pool ocupa toda la particion (pool $poolSize, particion $($pc.Size))"
    Check ($poolSize -ge ($sizeDisco * 0.95)) "el pool ocupa ~todo el disco (pool $poolSize, disco $sizeDisco)"
    $zfsExe = Join-Path (Get-ZfsDir) 'zfs.exe'
    $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'; try { $comp = & $zfsExe get -Hp compression $pool 2>&1 | Out-String } finally { $ErrorActionPreference = $old }
    Check ($comp -match 'lz4\s+local') 'compression=lz4'
    $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'; try { $dl = & $zfsExe get -Hp driveletter $pool 2>&1 | Out-String } finally { $ErrorActionPreference = $old }
    Check ($dl -match "driveletter\s+$letra") "driveletter=$letra"
    $st = (Invoke-Zpool @('status', $pool)).Out
    Check ($st -match 'scrub repaired 0B .* with 0 errors') 'zpool status: scrub con 0 errores'
    Check ($st -match 'errors: No known data errors') 'zpool status: sin errores de datos'
    Check (-not (Test-Path $diario)) 'el diario se borro al terminar'
    $conj = Get-Disk -Number $d | Get-Partition | Where-Object { $_.Guid -eq $guidA }
    Check ($null -eq $conj) 'la particion NTFS original ya no existe'

    # --- 3. Dev Drive (disco virtual de 64 GB; los discos extra de la VM no llegan a 50 GB) ---
    if ($ConDevDrive) {
        Write-Host '=== caso 3: convert --to devdrive ==='
        $d3 = New-TestDisk 'conv-dd.vhdx' 65536 -SoloVhdx
        Initialize-Disk -Number $d3 -PartitionStyle GPT
        $p3 = New-Partition -DiskNumber $d3 -Size 56GB -AssignDriveLetter
        Format-Volume -Partition $p3 -FileSystem NTFS -NewFileSystemLabel 'ConvDD' -Confirm:$false | Out-Null
        $p3 = Get-Partition -DiskNumber $d3 -PartitionNumber $p3.PartitionNumber
        $l3 = [string]$p3.DriveLetter
        $n3 = [int]$p3.PartitionNumber
        $s3 = Get-Serie $d3
        $diario3 = Get-Diario $s3
        $dd = "${l3}:\datos"
        New-Item -ItemType Directory -Force -Path "$dd\sub" | Out-Null
        $rnd3 = New-Object Random 11
        for ($i = 0; $i -lt 20; $i++) { $b3 = New-Object byte[] (($rnd3.Next(1, 400)) * 1024); $rnd3.NextBytes($b3); [IO.File]::WriteAllBytes("$dd\sub\f$i.bin", $b3) }
        $g3 = New-Object byte[] (200MB); $rnd3.NextBytes($g3); [IO.File]::WriteAllBytes("$dd\grande.bin", $g3); $g3 = $null
        $h3 = Get-Hashes "${l3}:\"
        $r = Invoke-Convert @("${d3}:$n3", '--to', 'devdrive', '--confirm', 'BORRAR', '--confirm-serial', $s3)
        Check ($r.Code -eq 0) "convert --to devdrive (codigo $($r.Code))"
        Start-Sleep -Seconds 3
        $v3 = Get-Volume -DriveLetter $l3 -ErrorAction SilentlyContinue
        Check ($null -ne $v3 -and $v3.FileSystem -eq 'ReFS') "la letra ${l3}: ahora es ReFS"
        $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
        try { $q3 = & fsutil.exe devdrv query "${l3}:" 2>&1 | Out-String; $qc3 = $LASTEXITCODE } finally { $ErrorActionPreference = $old }
        Write-Host $q3.TrimEnd()
        Check ($qc3 -eq 0 -and $q3 -match '(?i)is a (trusted )?developer volume') "fsutil devdrv query ${l3}: lo reconoce como Dev Drive"
        Check (Same-Hashes $h3 (Get-Hashes "${l3}:\")) 'hashes iguales en el Dev Drive'
        Check (-not (Test-Path $diario3)) 'el diario se borro al terminar (Dev Drive)'
    }
}
catch {
    Write-Host "EXCEPCION: $_" -ForegroundColor Red
    $script:failures += "excepcion: $_"
}
finally {
    Release-Letters
    try { if ((Get-ZfsDir) -and (Invoke-Zpool @('list', '-H', '-o', 'name')).Out -match "Pool") { foreach ($n in ((Invoke-Zpool @('list', '-H', '-o', 'name')).Out -split "`r?`n" | Where-Object { $_ -match '^Pool[A-Z]' })) { Invoke-Zpool @('destroy', '-f', $n) | Out-Null } } } catch { Write-Warning "No pude destruir el pool: $_" }
    Remove-TestVhds
    if ($Disco -ge 0) { try { Invoke-Diskpart @("select disk $Disco", 'online disk noerr', 'clean') | Out-Null } catch { } }
    if ($diario -and (Test-Path $diario)) { Remove-Item $diario -Force -ErrorAction SilentlyContinue }
}

Write-Host ''
Write-Host "Comprobaciones: $script:checks, fallas: $($script:failures.Count)"
if ($script:failures.Count) { $script:failures | ForEach-Object { Write-Host "  - $_" -ForegroundColor Red }; exit 1 }
Write-Host 'TODO OK'
exit 0
