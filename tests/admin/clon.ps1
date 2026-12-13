# SPDX-License-Identifier: GPL-3.0-or-later
<#
 Prueba de punta a punta del motor de Clon con discos virtuales VHDX. REQUIERE ADMIN.
 - Windows 11 Home no tiene New-VHD: los VHDX se crean y montan con diskpart.
 - Solo toca discos con BusType "File Backed Virtual". Antes de CADA clon se comprueba en origen y destino; si no, aborta.
 - Usa el exe de la App en modo consola:  NebulaDirector clone <origen> <destino> [--convert mbr|gpt] --confirm BORRAR --confirm-serial <serie>
 Casos: (1) destino mas grande GPT->GPT, (2) destino mas chico (Archivos), (3) GPT->MBR, (4) MBR->GPT.
 Uso:   powershell -ExecutionPolicy Bypass -File tests\admin\clon.ps1 -Exe D:\ruta\NebulaDirector.exe
#>
param(
    [string]$Exe = ([IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\src\NebulaDirector.App\bin\Release\net10.0-windows\win-x64\publish\NebulaDirector.exe'))),
    [string]$Work = 'F:\tmp\DiskSavior\vhd'
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2

$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Hace falta correr como administrador.' }
if (-not (Test-Path $Exe)) { throw "No encuentro el exe de la App: $Exe (hacé primero dotnet publish single-file self-contained Release win-x64, o pasalo con -Exe)." }
New-Item -ItemType Directory -Force -Path $Work | Out-Null

$script:vhds = @()      # rutas de los VHDX creados por este script
$script:failures = @()

function Invoke-Diskpart([string[]]$Lines) {
    $f = Join-Path $env:TEMP ('nd-dp-' + [guid]::NewGuid().ToString('N') + '.txt')
    Set-Content -Path $f -Value $Lines -Encoding ASCII
    try {
        $out = & diskpart.exe /s $f
        if ($LASTEXITCODE -ne 0) { throw "diskpart fallo ($LASTEXITCODE): $($out -join "`n")" }
        return $out
    } finally { Remove-Item $f -ErrorAction SilentlyContinue }
}

function New-TestVhd([string]$Name, [int]$SizeMB) {
    $path = Join-Path $Work $Name
    if (Test-Path $path) { throw "Ya existe $path (borralo a mano si es de una corrida anterior)." }
    $before = @(Get-Disk | ForEach-Object Number)
    Invoke-Diskpart @("create vdisk file=`"$path`" maximum=$SizeMB type=expandable", "select vdisk file=`"$path`"", 'attach vdisk') | Out-Null
    $script:vhds += $path
    Start-Sleep -Seconds 2
    $new = @(Get-Disk | Where-Object { $before -notcontains $_.Number })
    if ($new.Count -ne 1) { throw "No pude identificar el disco nuevo de $Name." }
    Assert-Virtual $new[0].Number
    return [int]$new[0].Number
}

# Guardia obligatoria: nunca se toca nada que no sea un disco virtual en archivo.
function Assert-Virtual([int]$Number) {
    $d = Get-Disk -Number $Number
    if ($d.BusType -ne 'File Backed Virtual') { throw "GUARDIA: el disco $Number tiene BusType '$($d.BusType)', no 'File Backed Virtual'. Aborto." }
    if ($d.IsBoot -or $d.IsSystem) { throw "GUARDIA: el disco $Number es de arranque o de sistema. Aborto." }
}

function Remove-TestVhds {
    foreach ($p in $script:vhds) {
        try { Invoke-Diskpart @("select vdisk file=`"$p`"", 'detach vdisk') | Out-Null } catch { Write-Warning "No pude desmontar ${p}: $_" }
        Start-Sleep -Milliseconds 500
        Remove-Item $p -Force -ErrorAction SilentlyContinue
    }
    $script:vhds = @()
}

function Get-FreeLetter {
    $used = (Get-PSDrive -PSProvider FileSystem).Name
    foreach ($c in [char[]]'ZYXWVUTSRQPONMLKJIHGFED') { if ($used -notcontains [string]$c) { return [string]$c } }
    throw 'No quedan letras.'
}

# Origen GPT: EFI 100 + MSR 16 + datos NTFS 1000 + Recovery 300 (MB). Devuelve @{Disk; Letter}
function New-SourceGpt {
    $n = New-TestVhd 'origen-gpt.vhdx' 1600
    $l = Get-FreeLetter
    Invoke-Diskpart @(
        "select disk $n", 'convert gpt',
        'create partition efi size=100', 'format fs=fat32 quick',
        'create partition msr size=16',
        'create partition primary size=1000', 'format fs=ntfs quick label=DATOS', "assign letter=$l",
        'create partition primary size=300', 'set id="de94bba4-06d1-4d40-a16a-bfd50179d6ac"', 'format fs=ntfs quick label=RECUPERACION'
    ) | Out-Null
    return @{ Disk = $n; Letter = $l }
}

# Origen MBR: una particion activa NTFS de 1000 MB.
function New-SourceMbr {
    $n = New-TestVhd 'origen-mbr.vhdx' 1200
    $l = Get-FreeLetter
    Invoke-Diskpart @(
        "select disk $n", 'convert mbr',
        'create partition primary size=1000', 'format fs=ntfs quick label=DATOS', 'active', "assign letter=$l"
    ) | Out-Null
    return @{ Disk = $n; Letter = $l }
}

# Archivos de prueba: tamanios variados, subcarpetas, nombre con acentos y uno vacio. Devuelve hashtable ruta-relativa -> SHA256.
function New-TestData([string]$Letter) {
    $root = "${Letter}:\datos"
    New-Item -ItemType Directory -Force -Path "$root\sub\profunda" | Out-Null
    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    $sizes = @(0, 1, 511, 4096, 65537, 1048576, 5000000, 20000000, 100000000)
    $i = 0
    foreach ($s in $sizes) {
        $dir = @($root, "$root\sub", "$root\sub\profunda")[$i % 3]
        $bytes = New-Object byte[] $s
        if ($s -gt 0) { $rng.GetBytes($bytes) }
        [System.IO.File]::WriteAllBytes("$dir\archivo-$i.bin", $bytes)
        $i++
    }
    [System.IO.File]::WriteAllText("$root\sub\acci$([char]0xF3)n-$([char]0xF1)and$([char]0xFA).txt", 'contenido con acentos')
    $map = @{}
    Get-ChildItem $root -Recurse -File | ForEach-Object {
        $rel = $_.FullName.Substring($root.Length)
        $map[$rel] = (Get-FileHash $_.FullName -Algorithm SHA256).Hash
    }
    return $map
}

function Invoke-Clone([int]$Src, [int]$Dst, [string]$Convert) {
    Assert-Virtual $Src
    Assert-Virtual $Dst
    $dd = Get-Disk -Number $Dst
    $serie = if ($dd.SerialNumber -and $dd.SerialNumber.Trim()) { $dd.SerialNumber.Trim() } else { $dd.UniqueId }
    $argsList = @('clone', "$Src", "$Dst", '--confirm', 'BORRAR', '--confirm-serial', $serie)
    if ($Convert) { $argsList += @('--convert', $Convert) }
    Write-Host ">> $Exe $($argsList -join ' ')"
    & $Exe @argsList
    if ($LASTEXITCODE -ne 0) { throw "El clon termino con codigo $LASTEXITCODE." }
}

# Busca en el destino la particion NTFS que tiene \datos y compara los hashes.
function Test-CloneData([int]$Disk, [hashtable]$Expected, [string]$Caso) {
    Assert-Virtual $Disk
    Start-Sleep -Seconds 3
    $found = $false
    foreach ($p in (Get-Partition -DiskNumber $Disk | Where-Object { $_.Type -notin 'Reserved', 'System' })) {
        $vol = $p | Get-Volume -ErrorAction SilentlyContinue
        if (-not $vol -or $vol.FileSystem -ne 'NTFS') { continue }
        $letter = $p.DriveLetter
        $added = $false
        if (-not $letter -or $letter -eq [char]0) {
            $letter = Get-FreeLetter
            $p | Add-PartitionAccessPath -AccessPath "${letter}:\"
            $added = $true
        }
        try {
            $root = "${letter}:\datos"
            if (-not (Test-Path $root)) { continue }
            $found = $true
            $bad = 0
            foreach ($k in $Expected.Keys) {
                $f = "$root$k"
                if (-not (Test-Path -LiteralPath $f)) { Write-Host "  FALTA $k"; $bad++; continue }
                if ((Get-FileHash -LiteralPath $f -Algorithm SHA256).Hash -ne $Expected[$k]) { Write-Host "  HASH DISTINTO $k"; $bad++ }
            }
            $extra = @(Get-ChildItem $root -Recurse -File).Count
            if ($extra -ne $Expected.Count) { Write-Host "  CANTIDAD: esperaba $($Expected.Count), hay $extra"; $bad++ }
            if ($bad -eq 0) { Write-Host "  [OK] $Caso : $($Expected.Count) archivos con el mismo hash." }
            else { $script:failures += "$Caso : $bad diferencias" }
        } finally {
            if ($added) { $p | Remove-PartitionAccessPath -AccessPath "${letter}:\" -ErrorAction SilentlyContinue }
        }
    }
    if (-not $found) { $script:failures += "$Caso : no encontre la particion con datos en el destino." }
}

try {
    # ---------- Caso 1: destino mas grande, GPT -> GPT (la de datos crece, Recovery va al final)
    Write-Host '=== Caso 1: destino mas grande ==='
    $s = New-SourceGpt
    $hashes = New-TestData $s.Letter
    $d = New-TestVhd 'destino-grande.vhdx' 3000
    Invoke-Clone $s.Disk $d $null
    Test-CloneData $d $hashes 'Caso 1 (mas grande)'
    $parts = Get-Partition -DiskNumber $d | Sort-Object Offset
    $data = $parts | Where-Object { $_.Type -eq 'Basic' } | Sort-Object Size -Descending | Select-Object -First 1
    if ($data.Size -le 1100MB) { $script:failures += "Caso 1: la particion de datos no crecio (size=$($data.Size))." }
    $last = $parts[-1]
    if ($last.GptType -ne '{de94bba4-06d1-4d40-a16a-bfd50179d6ac}') { $script:failures += "Caso 1: Recovery no quedo al final." }

    # ---------- Caso 2: destino mas chico -> Method Archivos
    Write-Host '=== Caso 2: destino mas chico ==='
    $d2 = New-TestVhd 'destino-chico.vhdx' 1280
    Invoke-Clone $s.Disk $d2 $null
    Test-CloneData $d2 $hashes 'Caso 2 (mas chico)'

    # ---------- Caso 3: GPT -> MBR
    Write-Host '=== Caso 3: GPT a MBR ==='
    $d3 = New-TestVhd 'destino-mbr.vhdx' 3000
    Invoke-Clone $s.Disk $d3 'mbr'
    if ((Get-Disk -Number $d3).PartitionStyle -ne 'MBR') { $script:failures += 'Caso 3: el destino no quedo MBR.' }
    Test-CloneData $d3 $hashes 'Caso 3 (GPT a MBR)'

    # ---------- Caso 4: MBR -> GPT
    Write-Host '=== Caso 4: MBR a GPT ==='
    $m = New-SourceMbr
    $hashesM = New-TestData $m.Letter
    $d4 = New-TestVhd 'destino-gpt.vhdx' 3000
    Invoke-Clone $m.Disk $d4 'gpt'
    if ((Get-Disk -Number $d4).PartitionStyle -ne 'GPT') { $script:failures += 'Caso 4: el destino no quedo GPT.' }
    $types = @(Get-Partition -DiskNumber $d4 | ForEach-Object GptType)
    if ($types -notcontains '{c12a7328-f81f-11d2-ba4b-00a0c93ec93b}') { $script:failures += 'Caso 4: falta la EFI.' }
    if ($types -notcontains '{e3c9e316-0b5c-4db8-817d-f92df00215ae}') { $script:failures += 'Caso 4: falta la MSR.' }
    Test-CloneData $d4 $hashesM 'Caso 4 (MBR a GPT)'
}
finally {
    Write-Host '=== Limpieza: desmonto y borro los VHDX ==='
    Remove-TestVhds
}

if ($script:failures.Count -gt 0) {
    Write-Host 'FALLAS:' -ForegroundColor Red
    $script:failures | ForEach-Object { Write-Host " - $_" -ForegroundColor Red }
    exit 1
}
Write-Host 'Todos los casos de Clon pasaron.' -ForegroundColor Green
exit 0
