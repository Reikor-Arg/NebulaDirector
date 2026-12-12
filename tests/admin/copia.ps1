<#
Prueba de Copia que necesita admin: Instantánea VSS, owner, SACL y un archivo abierto con FileShare.None.

  Ejecutar desde una consola elevada:   pwsh -File tests\admin\copia.ps1     (o powershell.exe)
  Publica el exe, arma un árbol en F:\tmp\TrueCopyClone\admin-copia\origen, lo copia CON Instantánea
  (modo consola: copy <origen> <destino> --conflicts auto) y verifica el resultado.
  Necesita que la App (modo consola) y VssSnapshotProvider estén integrados en la rama.
  Nunca toca nada fuera de F:\tmp\TrueCopyClone\.
#>
param(
    [string]$Repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path,
    [string]$Exe = ([IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\src\TrueCopyClone.App\bin\Release\net10.0-windows\win-x64\publish\TrueCopyClone.exe'))),
    [switch]$KeepFiles
)

$ErrorActionPreference = 'Stop'
$Base    = 'F:\tmp\TrueCopyClone\admin-copia'
$Src     = Join-Path $Base 'origen'
$Dst     = Join-Path $Base 'destino'
$Publish = Join-Path $Base 'publish'
$Log     = Join-Path $Base 'salida.txt'
$script:Fallas = New-Object System.Collections.Generic.List[string]

function Assert-Dentro([string]$Path) {
    $full = [IO.Path]::GetFullPath($Path)
    if (-not $full.StartsWith('F:\tmp\TrueCopyClone\', [StringComparison]::OrdinalIgnoreCase)) { throw "Ruta fuera de F:\tmp\TrueCopyClone\: $full" }
}
function Check([string]$Nombre, [bool]$Ok, [string]$Detalle = '') {
    if ($Ok) { Write-Host "  OK    $Nombre" -ForegroundColor Green }
    else { Write-Host "  FALLA $Nombre  $Detalle" -ForegroundColor Red; $script:Fallas.Add($Nombre) }
}

$id = [Security.Principal.WindowsIdentity]::GetCurrent()
if (-not ([Security.Principal.WindowsPrincipal]$id).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host 'Este script necesita una consola de administrador.' -ForegroundColor Red; exit 2
}

Assert-Dentro $Base
if (Test-Path $Base) { Remove-Item $Base -Recurse -Force }
New-Item -ItemType Directory -Path $Src, $Dst | Out-Null

# --- 1. Publicar el exe ---
if (Test-Path $Exe) { Write-Host "1) Usando el exe publicado: $Exe" }
else {
    Write-Host '1) Publicando el exe...'
    dotnet publish (Join-Path $Repo 'src\TrueCopyClone.App') -c Release -r win-x64 --self-contained `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o $Publish | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'dotnet publish falló' }
    $Exe = Join-Path $Publish 'TrueCopyClone.exe'
}

# --- 2. Armar el árbol de prueba ---
Write-Host '2) Armando el árbol de prueba en' $Src
New-Item -ItemType Directory -Path (Join-Path $Src 'carpeta\hondo') | Out-Null
Set-Content -Path (Join-Path $Src 'normal.txt') -Value 'archivo normal' -NoNewline
Set-Content -Path (Join-Path $Src 'carpeta\hondo\otro.txt') -Value 'archivo hondo' -NoNewline

# Owner distinto del usuario actual y SACL (auditoría)
$conSeguridad = Join-Path $Src 'seguridad.txt'
Set-Content -Path $conSeguridad -Value 'con owner y SACL' -NoNewline
$acl = Get-Acl $conSeguridad
# SIDs bien conocidos (el nombre de la cuenta cambia con el idioma de Windows): Users, Everyone, Guests.
$sidUsuarios = New-Object Security.Principal.SecurityIdentifier('S-1-5-32-545')
$sidTodos = New-Object Security.Principal.SecurityIdentifier('S-1-1-0')
$sidInvitados = New-Object Security.Principal.SecurityIdentifier('S-1-5-32-546')
$acl.SetOwner($sidUsuarios)
$acl.AddAuditRule((New-Object Security.AccessControl.FileSystemAuditRule($sidTodos, 'Delete', 'Success')))
$acl.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule($sidInvitados, 'ReadAndExecute', 'Allow')))
Set-Acl -Path $conSeguridad -AclObject $acl

# ADS y enlace duro
Set-Content -Path (Join-Path $Src 'ads.txt') -Value 'principal' -NoNewline
Set-Content -Path (Join-Path $Src 'ads.txt') -Stream 'extra' -Value 'contenido del stream' -NoNewline
Set-Content -Path (Join-Path $Src 'duro-a.txt') -Value 'enlazado' -NoNewline
New-Item -ItemType HardLink -Path (Join-Path $Src 'duro-b.txt') -Target (Join-Path $Src 'duro-a.txt') | Out-Null

# Archivo bloqueado: abierto con FileShare.None mientras se copia (solo una Instantánea lo puede leer)
$bloqueado = Join-Path $Src 'bloqueado.txt'
Set-Content -Path $bloqueado -Value 'abierto por otro proceso' -NoNewline
$lock = [IO.File]::Open($bloqueado, [IO.FileMode]::Open, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)

$ownerOrigen = (Get-Acl $conSeguridad).Owner
$saclOrigen  = (Get-Acl $conSeguridad -Audit).GetSecurityDescriptorSddlForm('Audit')
$daclOrigen  = (Get-Acl $conSeguridad).GetSecurityDescriptorSddlForm('Access')

# --- 3. Copiar CON Instantánea (sin --no-snapshot) ---
Write-Host '3) Copiando con Instantánea VSS...'
try {
    $p = Start-Process -FilePath $Exe -ArgumentList @('copy', "`"$Src`"", "`"$Dst`"", '--conflicts', 'auto') `
        -Wait -PassThru -NoNewWindow -RedirectStandardOutput $Log -RedirectStandardError (Join-Path $Base 'error.txt')
    $codigo = $p.ExitCode
}
finally { $lock.Dispose() }
Check 'código de salida 0 (todo OK)' ($codigo -eq 0) "salió con $codigo; ver $Log"

# --- 4. Verificar ---
Write-Host '4) Verificando el Destino...'
Check 'archivo bloqueado copiado desde la Instantánea' `
    ((Test-Path (Join-Path $Dst 'bloqueado.txt')) -and ((Get-Content (Join-Path $Dst 'bloqueado.txt') -Raw) -eq 'abierto por otro proceso'))
Check 'archivo normal' ((Get-Content (Join-Path $Dst 'normal.txt') -Raw) -eq 'archivo normal')
Check 'archivo en subcarpeta' ((Get-Content (Join-Path $Dst 'carpeta\hondo\otro.txt') -Raw) -eq 'archivo hondo')

$d = Join-Path $Dst 'seguridad.txt'
Check 'owner copiado' ((Get-Acl $d).Owner -eq $ownerOrigen) "origen=$ownerOrigen destino=$((Get-Acl $d).Owner)"
Check 'SACL copiada'  ((Get-Acl $d -Audit).GetSecurityDescriptorSddlForm('Audit') -eq $saclOrigen)
Check 'DACL copiada'  ((Get-Acl $d).GetSecurityDescriptorSddlForm('Access') -eq $daclOrigen)

Check 'ADS copiado' ((Get-Content (Join-Path $Dst 'ads.txt') -Stream 'extra' -Raw) -eq 'contenido del stream')
$enlaces = @(fsutil hardlink list (Join-Path $Dst 'duro-a.txt')).Count
Check 'enlace duro conservado (2 nombres, un solo archivo)' ($enlaces -eq 2) "nombres: $enlaces"

Check 'no quedó la carpeta de diario' (-not (Test-Path (Join-Path $Dst '.TrueCopyClone')))
$shadows = @(Get-CimInstance Win32_ShadowCopy | Where-Object { $_.InstallDate -gt (Get-Date).AddMinutes(-10) })
Check 'la Instantánea se borró al terminar' ($shadows.Count -eq 0) "quedaron $($shadows.Count) instantáneas recientes"

# --- 5. Limpieza ---
if (-not $KeepFiles) {
    Assert-Dentro $Base
    Get-ChildItem $Base -Recurse -Force -File -ErrorAction SilentlyContinue | ForEach-Object { try { $_.Attributes = 'Normal' } catch {} }
    Remove-Item $Base -Recurse -Force -ErrorAction SilentlyContinue
}

if ($script:Fallas.Count -gt 0) { Write-Host "`n$($script:Fallas.Count) fallas." -ForegroundColor Red; exit 1 }
Write-Host "`nTodo bien." -ForegroundColor Green
exit 0
