# SPDX-License-Identifier: GPL-3.0-or-later
<#
  Arma la version de Nebula Director para Windows x64: tests, build Release, publish (ReadyToRun + un solo exe
  comprimido), instalador (Inno Setup), zip portable y SHA256SUMS.txt.
  Uso:  powershell -ExecutionPolicy Bypass -File tools\release.ps1 [-Version 1.0.0] [-Salida <carpeta>] [-SinTests]
                                                                  [-Firmar -Pfx <archivo.pfx> -PfxClave <texto>]
  Parte del ultimo commit (git archive HEAD): lo que no este commiteado no entra.
  Herramientas (se bajan una vez de NuGet y se descomprimen en -Herramientas, sin instalar nada en el sistema):
    Inno Setup 7.1.1 (paquete Tools.InnoSetup). Sin ofuscacion: el codigo es abierto (GPL v3).
  En GitHub Actions (.github/workflows/release.yml) se hace lo mismo; este script sirve para compilar en local.
  Firma (DESACTIVADA por defecto): con -Firmar firma NebulaDirector.exe, el instalador y el desinstalador con signtool.exe
  (Windows SDK, debe estar en el PATH o en -SignTool) y el certificado -Pfx. El certificado todavia no esta definido.
#>
param(
    [string]$Version = '',
    [string]$Salida = '',
    [string]$Herramientas = 'F:\tmp\NebulaDirector\tools',
    [string]$Trabajo = 'D:\Claude\2.NebulaDirector\tmp\NebulaDirector\build',
    [switch]$SinTests,
    [switch]$Firmar,
    [string]$Pfx = '',
    [string]$PfxClave = '',
    [string]$SignTool = 'signtool.exe',
    [string]$UrlSello = 'http://timestamp.digicert.com'
)
$ErrorActionPreference = 'Stop'
$Repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if (-not $Version) {
    $Version = ([xml](Get-Content (Join-Path $Repo 'src\NebulaDirector.App\NebulaDirector.App.csproj'))).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
}
if (-not $Salida) { $Salida = "D:\Claude\2.NebulaDirector\tmp\NebulaDirector\release\$Version" }
$InnoVer = '7.1.1'
function Paso([string]$t) { Write-Host "`n=== $t ===" -ForegroundColor Cyan }
function Correr([string]$exe, [string[]]$a) {
    $ea = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
    & $exe @a 2>&1 | ForEach-Object { "$_" } | Out-Host
    $ErrorActionPreference = $ea
    if ($LASTEXITCODE -ne 0) { throw "$exe fallo (codigo $LASTEXITCODE)" }
}
if ($Firmar -and (-not $Pfx -or -not (Test-Path $Pfx))) { throw '-Firmar necesita -Pfx con el certificado (todavia no esta definido).' }

# --- Herramientas ---
Paso 'Herramientas'
function Bajar([string]$id, [string]$ver, [string]$dest) {
    if (Test-Path $dest) { return }
    $zip = Join-Path $Herramientas "dl\$id.$ver.nupkg"
    New-Item -ItemType Directory -Force (Split-Path $zip) | Out-Null
    Invoke-WebRequest "https://www.nuget.org/api/v2/package/$id/$ver" -OutFile $zip -UseBasicParsing
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, $dest)
}
$innoDir = Join-Path $Herramientas 'inno'
Bajar 'Tools.InnoSetup' $InnoVer $innoDir
$Iscc = Join-Path $innoDir 'tools\ISCC.exe'
if (-not (Test-Path $Iscc)) { throw "Falta $Iscc" }

# --- Copia limpia del ultimo commit ---
Paso 'Copia limpia (git archive HEAD)'
$W = Join-Path $Trabajo $Version
if (Test-Path $W) { Remove-Item $W -Recurse -Force }
$Src = Join-Path $W 'src'
New-Item -ItemType Directory -Force $Src | Out-Null
$tar = Join-Path $W 'repo.tar'
Correr 'git' @('-C', $Repo, 'archive', '--format=tar', "--output=$tar", 'HEAD')
Correr (Join-Path $env:SystemRoot 'System32\tar.exe') @('-xf', $tar, '-C', $Src)
Remove-Item $tar
if (Test-Path (Join-Path $Src 'CLAUDE.md')) { throw 'CLAUDE.md no deberia estar en el commit' }

# --- Tests contra los binarios normales ---
if (-not $SinTests) {
    Paso 'dotnet test (binarios normales)'
    Correr 'dotnet' @('test', (Join-Path $Src 'NebulaDirector.sln'), '-c', 'Release', '--nologo')
}

# --- Build ---
Paso 'Build Release win-x64'
$App = Join-Path $Src 'src\NebulaDirector.App'
$props = @('-c', 'Release', '-r', 'win-x64', '--self-contained', '-p:PublishReadyToRun=true', "-p:Version=$Version", '-p:DebugType=none')
Correr 'dotnet' @('restore', (Join-Path $App 'NebulaDirector.App.csproj'), '-r', 'win-x64', '-p:PublishReadyToRun=true')
Correr 'dotnet' (@('build', (Join-Path $App 'NebulaDirector.App.csproj'), '--no-restore', '--nologo') + $props)

# --- Publish: un solo exe, ReadyToRun, comprimido ---
Paso 'Publish (ReadyToRun + single-file comprimido)'
$pub = Join-Path $W 'publish'
Correr 'dotnet' (@('publish', (Join-Path $App 'NebulaDirector.App.csproj'), '--no-build', '--no-restore', '--nologo', '-o', $pub,
    '-p:PublishSingleFile=true', '-p:EnableCompressionInSingleFile=true') + $props)
$exe = Join-Path $pub 'NebulaDirector.exe'
if (-not (Test-Path $exe)) { throw 'No se genero NebulaDirector.exe' }

function Firmar-Archivo([string]$f) {
    if (-not $Firmar) { return }
    Correr $SignTool @('sign', '/f', $Pfx, '/p', $PfxClave, '/fd', 'SHA256', '/tr', $UrlSello, '/td', 'SHA256', $f)
}
Firmar-Archivo $exe

# --- Instalador ---
Paso 'Instalador (Inno Setup)'
New-Item -ItemType Directory -Force $Salida | Out-Null
foreach ($f in Get-ChildItem $Salida -File) { Remove-Item $f.FullName -Force }
# LICENSE (GPL v3) con saltos de linea CRLF para que el asistente la muestre bien
$lic = Join-Path $W 'LICENSE.txt'
[IO.File]::WriteAllText($lic, ([IO.File]::ReadAllText((Join-Path $Src 'LICENSE'), [Text.Encoding]::UTF8) -replace "`r?`n", "`r`n"), (New-Object Text.UTF8Encoding $true))
$isccArgs = @('/Qp', "/DAppVersion=$Version", "/DOrigen=$pub", "/DSalida=$Salida", "/DRaiz=$Src", "/DLicencia=$lic")
if ($Firmar) {
    $isccArgs += '/DFirmar=1'
    $isccArgs += "/Sfirmar=`"$SignTool`" sign /f `"$Pfx`" /p `"$PfxClave`" /fd SHA256 /tr $UrlSello /td SHA256 `$f"
}
Correr $Iscc ($isccArgs + (Join-Path $Src 'installer\NebulaDirector.iss'))
$setup = Join-Path $Salida "NebulaDirector-Setup-$Version-x64.exe"
if (-not (Test-Path $setup)) { throw 'No se genero el instalador' }

# --- Portable ---
Paso 'Portable (zip)'
$stage = Join-Path $W 'portable'
New-Item -ItemType Directory -Force $stage | Out-Null
Copy-Item $exe $stage; Copy-Item (Join-Path $Src 'LICENSE') $stage; Copy-Item (Join-Path $Src 'THIRD-PARTY-NOTICES.md') $stage
$zip = Join-Path $Salida "NebulaDirector-Portable-$Version-x64.zip"
Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip -CompressionLevel Optimal

# --- SHA-256 ---
Paso 'SHA256SUMS.txt'
$lineas = foreach ($f in $setup, $zip) { $h = (Get-FileHash $f -Algorithm SHA256).Hash.ToLower(); "$h *$(Split-Path $f -Leaf)" }
[IO.File]::WriteAllText((Join-Path $Salida 'SHA256SUMS.txt'), (($lineas -join "`n") + "`n"), (New-Object Text.UTF8Encoding $false))
Get-ChildItem $Salida | ForEach-Object { '{0,-45} {1,12:N0} bytes' -f $_.Name, $_.Length }
Get-Content (Join-Path $Salida 'SHA256SUMS.txt')
Write-Host "`nListo: $Salida  (exe suelto: $exe)" -ForegroundColor Green
