# SPDX-License-Identifier: GPL-3.0-or-later
<#
  Corre las pruebas de admin (tests\admin) dentro de la VM VMware (Windows 11) sin mostrar nada en el host.
  Uso:  powershell -ExecutionPolicy Bypass -File tests\vm\correr-en-vm.ps1 [-SinPublicar] [-Restaurar] [-CrearSnapshot]
    -SinPublicar    no hace dotnet publish; usa el exe ya publicado.
    -Restaurar      vuelve al snapshot 'limpia' antes de correr.
    -Vmx/-Resultados/-Cred  apuntan a otra VM (p. ej. la de Windows Server en vm-server, vmx tcc-ws2025.vmx).
    -Exe            usa ese NebulaDirector.exe en vez del publish del repo (con -SinPublicar).
    -CrearSnapshot  crea el snapshot 'limpia' (VM recien instalada) y sale.
  Credenciales: F:\tmp\DiskSavior\vm\credenciales.txt (usuario=..., contrasena=...). Nunca van al repo.
  La VM siempre arranca con 'nogui'. Los logs vuelven a F:\tmp\DiskSavior\vm\resultados\.
  En el invitado: F: = disco extra de 6 GB (los scripts escriben en F:\tmp\DiskSavior\); el resto de los discos extra queda sin tocar.
#>
param(
    [string]$Vmx = 'F:\tmp\DiskSavior\vm\vm\tcc-win11.vmx',
    [string]$Cred = 'F:\tmp\DiskSavior\vm\credenciales.txt',
    [string]$Resultados = 'D:\Claude\2.NebulaDirector\tmp\DiskSavior\vm\resultados',
    [switch]$SinPublicar, [switch]$Restaurar, [switch]$CrearSnapshot,
    [string]$Exe = '',      # exe ya publicado (p. ej. de un git archive); vacio = el publish del repo
    [string[]]$Solo = @()   # nombres de scripts de tests\admin (sin .ps1) a correr; vacio = todos
)
$ErrorActionPreference = 'Stop'
$Repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
if (-not $Exe) { $Exe = Join-Path $Repo 'src\NebulaDirector.App\bin\Release\net10.0-windows\win-x64\publish\NebulaDirector.exe' }
$VmRun = 'C:\Program Files (x86)\VMware\VMware Workstation\vmrun.exe'
$kv = @{}; Get-Content $Cred | ForEach-Object { if ($_ -match '^(\w+)=(.*)$') { $kv[$Matches[1]] = $Matches[2].Trim() } }
$gu = $kv['usuario']; $gp = $kv['contrasena']
if (-not $gu -or -not $gp) { throw "Credenciales incompletas en $Cred" }

function Vm([string[]]$a) { $o = & $VmRun -T ws @a 2>&1; if ($LASTEXITCODE -ne 0) { $m = for ($i = 0; $i -lt $a.Length; $i++) { if ($a[$i] -eq '-gp') { $i++; continue }; $a[$i] }; throw "vmrun $($m -join ' ') fallo: $o" }; $o }
# La contrasena viaja con -gp en la linea de comandos: es la VM de prueba, sin datos reales.
function VmG([string[]]$a) { Vm (@('-gu', $gu, '-gp', $gp) + $a) }
function Corriendo { ((& $VmRun -T ws list) -join "`n") -like "*$Vmx*" }
function EsperarTools { } # checkToolsState puede decir 'installed' con Tools andando: se confia en Esperar-Invitado
function Esperar-Invitado { # espera a que el login de invitado funcione
    $t = [Diagnostics.Stopwatch]::StartNew()
    while ($t.Elapsed.TotalSeconds -lt 600) {
        & $VmRun -T ws -gu $gu -gp $gp directoryExistsInGuest $Vmx 'C:\Windows' 2>&1 | Out-Null
        if ($LASTEXITCODE -eq 0) { return }
        Start-Sleep 10
    }
    throw 'No pude iniciar sesion en el invitado.'
}

if ($CrearSnapshot) {
    if (-not (Corriendo)) { Vm @('start', $Vmx, 'nogui') | Out-Null; EsperarTools; Esperar-Invitado }
    Vm @('snapshot', $Vmx, 'limpia') | Out-Null
    Write-Host "Snapshot 'limpia' creado."; return
}

if ($Restaurar) {
    if (Corriendo) { Vm @('stop', $Vmx, 'hard') | Out-Null }
    Vm @('revertToSnapshot', $Vmx, 'limpia') | Out-Null
}
if (-not (Corriendo)) { Vm @('start', $Vmx, 'nogui') | Out-Null }
EsperarTools; Esperar-Invitado

if (-not $SinPublicar) {
    Write-Host '=== dotnet publish ==='
    & dotnet publish (Join-Path $Repo 'src\NebulaDirector.App') -c Release -r win-x64 --self-contained `
        -p:PublishSingleFile=true 2>&1 | Out-Host
    if ($LASTEXITCODE -ne 0) { throw 'dotnet publish fallo' }
}
if (-not (Test-Path $Exe)) { throw "No existe el exe: $Exe" }

# Preparacion del invitado: F: = disco extra de 6 GB (NTFS), carpetas de trabajo
$prep = Join-Path $env:TEMP 'nd-prep-invitado.ps1'
@'
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force C:\pruebas, C:\pruebas\logs | Out-Null
$cd = Get-CimInstance Win32_Volume -Filter "DriveLetter='F:' AND DriveType=5"
if ($cd) { $cd | Set-CimInstance -Property @{ DriveLetter = 'Z:' } }   # el CD de VMware Tools se queda con la F:
if (-not (Test-Path F:\)) {
    $d = Get-Disk | Where-Object { $_.BusType -ne 'File Backed Virtual' -and $_.Size -ge 5GB -and $_.Size -le 7GB } | Select-Object -First 1
    if (-not $d) { throw 'No encuentro el disco extra de 6 GB' }
    if ($d.IsOffline) { Set-Disk -Number $d.Number -IsOffline $false }
    if ($d.IsReadOnly) { Set-Disk -Number $d.Number -IsReadOnly $false }
    if ($d.PartitionStyle -eq 'RAW') { Initialize-Disk -Number $d.Number -PartitionStyle GPT }
    $p = New-Partition -DiskNumber $d.Number -UseMaximumSize -DriveLetter F
    Format-Volume -DriveLetter F -FileSystem NTFS -NewFileSystemLabel PRUEBAS -Confirm:$false | Out-Null
}
New-Item -ItemType Directory -Force F:\tmp\DiskSavior | Out-Null
'@ | Set-Content $prep -Encoding UTF8
& $VmRun -T ws -gu $gu -gp $gp createDirectoryInGuest $Vmx 'C:\pruebas' 2>&1 | Out-Null   # si ya existe, no importa
VmG @('copyFileFromHostToGuest', $Vmx, $prep, 'C:\pruebas\prep.ps1') | Out-Null
$ps = 'C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe'
VmG @('runProgramInGuest', $Vmx, $ps, '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', 'C:\pruebas\prep.ps1') | Out-Null

# Copiar exe y scripts de admin
foreach ($d in 'C:\pruebas\admin', 'C:\pruebas\trabajo') { & $VmRun -T ws -gu $gu -gp $gp createDirectoryInGuest $Vmx $d 2>&1 | Out-Null }
VmG @('copyFileFromHostToGuest', $Vmx, $Exe, 'C:\pruebas\NebulaDirector.exe') | Out-Null
foreach ($f in Get-ChildItem (Join-Path $Repo 'tests\admin') -File) {
    VmG @('copyFileFromHostToGuest', $Vmx, $f.FullName, "C:\pruebas\admin\$($f.Name)") | Out-Null
}
$soloTxt = Join-Path $env:TEMP 'nd-solo.txt'
Set-Content $soloTxt -Value ($Solo -join ',') -Encoding ASCII   # con -File un arreglo llega como un solo texto con comas
VmG @('copyFileFromHostToGuest', $Vmx, $soloTxt, 'C:\pruebas\solo.txt') | Out-Null

# Orquestador dentro del invitado: mismo bucle que tests\admin\correr-todo.ps1 pero sin publicar (usa el exe copiado)
$orq = Join-Path $env:TEMP 'nd-orquestador.ps1'
@'
$ErrorActionPreference = 'Continue'
$Exe = 'C:\pruebas\NebulaDirector.exe'
$Log = 'C:\pruebas\logs\admin-log.txt'; $Fin = 'C:\pruebas\logs\admin-fin.txt'
Remove-Item $Log, $Fin -Force -ErrorAction SilentlyContinue
Start-Transcript -Path $Log -Force | Out-Null
$res = @()
# Todos los .ps1 copiados a C:\pruebas\admin (menos correr-todo), infra primero, zfs segundo (despues de particiones.ps1 el pool ZFS nuevo no monta su letra en Server 2019, causa sin determinar), raid ultimo y el resto en orden alfabético.
$scripts = Get-ChildItem 'C:\pruebas\admin' -Filter '*.ps1' -File | Where-Object { $_.Name -notin 'correr-todo.ps1', 'achicar-sistema.ps1' } |   # achicar-sistema es de tres fases con reinicio: va aparte
    Sort-Object @{ Expression = { $_.BaseName -ne 'infra' } }, @{ Expression = { $_.BaseName -ne 'zfs' } }, @{ Expression = { $_.BaseName -eq 'raid' } }, @{ Expression = { $_.BaseName } } | ForEach-Object { $_.BaseName }
$solo = @((Get-Content 'C:\pruebas\solo.txt' -ErrorAction SilentlyContinue) -split ',' | ForEach-Object { $_.Trim() } | Where-Object { $_ })
if ($solo.Count) { $scripts = @($scripts | Where-Object { $solo -contains $_ }) }
# Discos extra de la VM por tamano (8 y 12 GB): los usan zfs (los dos) y conversion (el de 12). El de 6 GB es F: y no se toca.
function DiscoPorGB([double]$gb) { (Get-Disk | Where-Object { $_.BusType -ne 'File Backed Virtual' -and [math]::Abs($_.Size / 1GB - $gb) -lt 0.5 } | Select-Object -First 1).Number }
# Dev Drive solo existe desde Windows 11 22H2 (22621) y Windows Server 2025 (26100): en versiones anteriores el programa lo rechaza y no se prueba.
$cv = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
$conDevDrive = [int]$cv.CurrentBuildNumber -ge $(if ($cv.InstallationType -like 'Server*') { 26100 } else { 22621 })
Write-Host "Dev Drive en esta version de Windows: $conDevDrive (build $($cv.CurrentBuildNumber))"
foreach ($n in $scripts) {
    Write-Host ''; Write-Host "=== $n.ps1 ==="
    $ok = $false
    try {
        $args2 = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "C:\pruebas\admin\$n.ps1")
        if ($n -eq 'infra') { $args2 += @('-Volume', 'C:\') } else { $args2 += @('-Exe', $Exe) }
        # Los VHDX van a C: (F: es de 6 GB). Un script que corre en un disco extra recibe el numero por tamano.
        if ($n -eq 'clon') { $args2 += @('-Work', 'F:\tmp\DiskSavior\vhd') }
        if ($n -eq 'particiones') { $args2 += @('-Work', "C:\pruebas\vhd\$n") }
        if ($n -eq 'particiones' -and $conDevDrive) { $args2 += '-ConDevDrive' }
        # -File no convierte "8,12" en un arreglo (lo lee como 812): zfs se lanza con -Command.
        if ($n -eq 'zfs') {
            $args2 = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-Command', "& 'C:\pruebas\admin\zfs.ps1' -Exe '$Exe' -Discos $(DiscoPorGB 8),$(DiscoPorGB 12); exit `$LASTEXITCODE")
        }
        # raid va ULTIMO: usa los tres discos extra reales (8, 12 y 6 GB; los Espacios no aceptan discos VHDX) y deja sin F:.
        if ($n -eq 'raid') {
            $args2 = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-Command', "& 'C:\pruebas\admin\raid.ps1' -Exe '$Exe' -Work 'C:\pruebas\vhd\raid' -Discos $(DiscoPorGB 8),$(DiscoPorGB 12),$(DiscoPorGB 6); exit `$LASTEXITCODE")
        }
        if ($n -eq 'conversion') { $args2 += @('-Disco', (DiscoPorGB 12)); if ($conDevDrive) { $args2 += '-ConDevDrive' }; $args2 += @('-Work', 'C:\pruebas\vhd\conversion') }
        & powershell.exe @args2 2>&1 | Out-Host
        $ok = ($LASTEXITCODE -eq 0)
    } catch { Write-Host "Excepcion: $_" }
    $res += $(if ($ok) { "${n}.ps1: OK" } else { "${n}.ps1: FALLO" })
}
Write-Host ''; Write-Host '=== RESUMEN ==='; $res | ForEach-Object { Write-Host $_ }
Stop-Transcript | Out-Null
$res | Set-Content $Fin -Encoding UTF8
'@ | Set-Content $orq -Encoding UTF8
VmG @('copyFileFromHostToGuest', $Vmx, $orq, 'C:\pruebas\orquestador.ps1') | Out-Null

Write-Host '=== corriendo pruebas en el invitado (puede tardar varios minutos) ==='
VmG @('runProgramInGuest', $Vmx, $ps, '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', 'C:\pruebas\orquestador.ps1') | Out-Null

# Traer logs
New-Item -ItemType Directory -Force $Resultados | Out-Null
$sello = Get-Date -Format 'yyyyMMdd-HHmmss'
$resumen = $null
foreach ($f in 'admin-log.txt', 'admin-fin.txt') {
    $dst = Join-Path $Resultados "$sello-$f"
    & $VmRun -T ws -gu $gu -gp $gp copyFileFromGuestToHost $Vmx "C:\pruebas\logs\$f" $dst 2>&1 | Out-Null
    if ($f -eq 'admin-fin.txt' -and (Test-Path $dst)) { $resumen = Get-Content $dst }
}
Write-Host "Logs en $Resultados (prefijo $sello)"
$resumen | ForEach-Object { Write-Host $_ }
if (-not $resumen -or ($resumen -match 'FALLO')) { exit 1 }
