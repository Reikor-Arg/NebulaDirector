# SPDX-License-Identifier: GPL-3.0-or-later
<#
 Prueba de "Achicar Windows y crear particion" (NebulaDirector part shrink-info / shrink-system). REQUIERE ADMIN y SE CORRE SOLO EN LA VM
 (guardia: aborta si el equipo no es virtual). Nunca en el host.
 Tres fases, porque la verificacion de arranque necesita reiniciar el invitado entre medio:
   1) -Fase Achicar    : guarda hashes de archivos de control en C:, corre shrink-info, achica C: unos GB (sin bajar de lo seguro:
                         nunca por debajo de SizeMin de Windows + 1 GB ni de lo usado + 2 GB) y crea una particion NTFS "ACHICAR" (Z:)
                         en el hueco con --confirm BORRAR --confirm-serial. Verifica tamanos, el volumen nuevo, los hashes de C: y chkdsk en linea.
   2) (desde el HOST) reiniciar el invitado y comprobar que Windows arranca:
        vmrun -T ws reset <vmx> soft ; esperar ; vmrun -T ws checkToolsState <vmx>  (debe decir "running")
        vmrun -T ws -gu <usuario> -gp <clave> runProgramInGuest <vmx> C:\Windows\System32\hostname.exe  (mismo nombre que antes)
   3) -Fase Verificar  : despues del reinicio comprueba hostname, hashes de C:, particion Z: y que C: mantiene el tamano achicado.
   4) -Fase Restaurar  : borra la particion Z: (solo si es la que creo la fase 1: etiqueta y tamano guardados), agranda C: al maximo
                         y verifica los hashes.
 Estado entre fases: C:\nd-achicar-estado.json. Archivos de control: C:\nd-achicar-control\.
 Uso: powershell -ExecutionPolicy Bypass -File achicar-sistema.ps1 -Exe C:\pruebas\NebulaDirector.exe -Fase Achicar [-LiberarGB 4]
#>
param(
    [Parameter(Mandatory)][string]$Exe,
    [Parameter(Mandatory)][ValidateSet('Achicar', 'Verificar', 'Restaurar')][string]$Fase,
    [int]$LiberarGB = 4,
    [char]$LetraNueva = 'Y'
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2

$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Hace falta correr como administrador.' }
$modelo = (Get-CimInstance Win32_ComputerSystem).Model
if ($modelo -notmatch 'VMware|Virtual|KVM|QEMU') { throw "GUARDIA: este equipo no es una VM (modelo '$modelo'). Aborto." }
if (-not (Test-Path $Exe)) { throw "No encuentro el exe: $Exe" }

$Estado = 'C:\nd-achicar-estado.json'
$Control = 'C:\nd-achicar-control'
$Etiqueta = 'ACHICAR'
$sysLetter = $env:SystemDrive.TrimEnd(':')
$script:fallas = @()
$script:checks = 0

function Check([string]$Nombre, [bool]$Cond, [string]$Detalle = '') {
    $script:checks++
    if ($Cond) { Write-Host "[OK] $Nombre" } else { Write-Host "[FALLA] $Nombre $Detalle"; $script:fallas += $Nombre }
}

function Hashes {
    Get-ChildItem $Control -File | Sort-Object Name | ForEach-Object { '{0}:{1}' -f $_.Name, (Get-FileHash $_.FullName -Algorithm SHA256).Hash }
}

function Salir {
    Write-Host ("Verificaciones: {0}, fallas: {1}" -f $script:checks, $script:fallas.Count)
    if ($script:fallas.Count -gt 0) { Write-Host ('FALLARON: ' + ($script:fallas -join '; ')); exit 1 }
    Write-Host "TODO OK ($Fase)"; exit 0
}

function SerieDelDisco($disk) {
    $s = "$($disk.SerialNumber)".Trim()
    if ($s) { return $s }
    return "$($disk.UniqueId)".Trim()
}

$part = Get-Partition -DriveLetter $sysLetter
$disk = Get-Disk -Number $part.DiskNumber
if (-not ($disk.IsBoot -or $disk.IsSystem)) { throw 'El disco de C: no figura como de sistema: algo raro, aborto.' }

if ($Fase -eq 'Achicar') {
    if (Test-Path $Estado) { throw "Ya hay un estado de una corrida anterior ($Estado): corre -Fase Restaurar o borralo a mano." }
    if (Get-Partition -DriveLetter $LetraNueva -ErrorAction SilentlyContinue) { throw "La letra ${LetraNueva}: ya esta en uso." }

    # Archivos de control con contenido propio (no dependen de nada del sistema).
    New-Item -ItemType Directory -Force -Path $Control | Out-Null
    $rng = New-Object Random 42
    1..5 | ForEach-Object {
        $b = New-Object byte[] (8MB); $rng.NextBytes($b)
        [IO.File]::WriteAllBytes((Join-Path $Control "control$_.bin"), $b)
    }
    $antes = Hashes

    Write-Host '--- shrink-info ---'
    & $Exe part shrink-info
    Check 'shrink-info termina bien' ($LASTEXITCODE -eq 0) "codigo $LASTEXITCODE"

    $sz = Get-PartitionSupportedSize -DriveLetter $sysLetter
    $vol = Get-Volume -DriveLetter $sysLetter
    $usado = $vol.Size - $vol.SizeRemaining
    $actual = $part.Size
    $piso = [Math]::Max($sz.SizeMin + 1GB, $usado + 2GB)
    $objetivo = $actual - [int64]$LiberarGB * 1GB
    if ($objetivo -lt $piso) { $objetivo = $piso }
    $objetivoMB = [int64][Math]::Ceiling($objetivo / 1MB)
    $libera = $actual - $objetivoMB * 1MB
    if ($libera -lt 1GB) { Write-Host "No hay espacio seguro para liberar (actual $actual, piso $piso)."; Salir }

    @{ SizeOriginal = $actual; SizeNuevo = $objetivoMB * 1MB; Libera = $libera; Hostname = $env:COMPUTERNAME; Hashes = $antes; DiscoNumber = $part.DiskNumber } |
        ConvertTo-Json | Set-Content -Path $Estado -Encoding ASCII   # antes de tocar: la fase Restaurar lo necesita aunque algo falle

    Write-Host "--- shrink-system a ${objetivoMB}M, libera $([int64]($libera / 1MB)) MB ---"
    $serie = SerieDelDisco $disk
    & $Exe part shrink-system --to "${objetivoMB}M" --create-fs ntfs --label $Etiqueta --letter $LetraNueva --confirm BORRAR --confirm-serial $serie
    Check 'shrink-system termina bien' ($LASTEXITCODE -eq 0) "codigo $LASTEXITCODE"

    Start-Sleep -Seconds 5
    $c2 = Get-Partition -DriveLetter $sysLetter
    Check 'C: quedo del tamano pedido (tolerancia 2 MB)' ([Math]::Abs($c2.Size - $objetivoMB * 1MB) -le 2MB) "tiene $($c2.Size)"
    $z = Get-Partition -DriveLetter $LetraNueva -ErrorAction SilentlyContinue
    Check "existe ${LetraNueva}:" ($null -ne $z)
    if ($z) {
        $zv = Get-Volume -DriveLetter $LetraNueva
        Check 'la nueva es NTFS con la etiqueta pedida' ($zv.FileSystem -eq 'NTFS' -and $zv.FileSystemLabel -eq $Etiqueta)
        Check 'la nueva ocupa el espacio liberado (tolerancia 64 MB)' ([Math]::Abs($z.Size - $libera) -le 64MB) "tiene $($z.Size), esperado $libera"
        Check 'la nueva esta en el mismo disco' ($z.DiskNumber -eq $part.DiskNumber)
        Set-Content -Path "${LetraNueva}:\prueba.txt" -Value 'nd-achicar' -Encoding ASCII
        Check 'se puede escribir en la nueva' ((Get-Content "${LetraNueva}:\prueba.txt") -eq 'nd-achicar')
    }
    Check 'los datos de C: siguen iguales' (((Hashes) -join '|') -eq ($antes -join '|'))
    $scan = Repair-Volume -DriveLetter $sysLetter -Scan
    Check 'chkdsk en linea de C: sin errores' ($scan -eq 'NoErrorsFound') "resultado $scan"
    Write-Host 'Ahora reinicia el invitado desde el host y corre -Fase Verificar.'
    Salir
}

if (-not (Test-Path $Estado)) { throw "No hay estado ($Estado): primero -Fase Achicar." }
$est = Get-Content $Estado -Raw | ConvertFrom-Json

if ($Fase -eq 'Verificar') {
    Check 'Windows arranco y el hostname es el mismo' ($env:COMPUTERNAME -eq $est.Hostname)
    Check 'C: mantiene el tamano achicado (tolerancia 2 MB)' ([Math]::Abs($part.Size - [int64]$est.SizeNuevo) -le 2MB) "tiene $($part.Size)"
    Check 'los datos de C: siguen iguales tras reiniciar' (((Hashes) -join '|') -eq (@($est.Hashes) -join '|'))
    $z = Get-Partition -DriveLetter $LetraNueva -ErrorAction SilentlyContinue
    Check "${LetraNueva}: sigue ahi y con su archivo" ($null -ne $z -and (Test-Path "${LetraNueva}:\prueba.txt"))
    Salir
}

if ($Fase -eq 'Restaurar') {
    $z = Get-Partition -DriveLetter $LetraNueva -ErrorAction SilentlyContinue
    if ($z) {
        $zv = Get-Volume -DriveLetter $LetraNueva
        # Solo se borra la particion que creo la fase 1: misma etiqueta, mismo disco y tamano del hueco.
        if ($zv.FileSystemLabel -ne $Etiqueta -or $z.DiskNumber -ne [int]$est.DiscoNumber -or [Math]::Abs($z.Size - [int64]$est.Libera) -gt 64MB) {
            throw "GUARDIA: ${LetraNueva}: no es la particion que creo la prueba. No borro nada."
        }
        Remove-Partition -DriveLetter $LetraNueva -Confirm:$false
        Start-Sleep -Seconds 3
    }
    Check "${LetraNueva}: ya no existe" ($null -eq (Get-Partition -DriveLetter $LetraNueva -ErrorAction SilentlyContinue))
    $max = (Get-PartitionSupportedSize -DriveLetter $sysLetter).SizeMax
    Resize-Partition -DriveLetter $sysLetter -Size $max
    Start-Sleep -Seconds 3
    $c3 = Get-Partition -DriveLetter $sysLetter
    Check 'C: volvio al tamano original (tolerancia 2 MB)' ([Math]::Abs($c3.Size - [int64]$est.SizeOriginal) -le 2MB) "tiene $($c3.Size), original $($est.SizeOriginal)"
    Check 'los datos de C: siguen iguales' (((Hashes) -join '|') -eq (@($est.Hashes) -join '|'))
    if ($script:fallas.Count -eq 0) {
        Remove-Item $Control -Recurse -Force
        Remove-Item $Estado -Force
    }
    Salir
}
