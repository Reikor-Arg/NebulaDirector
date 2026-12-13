<#
  Arma la version de Nebula Director para Windows x64: tests, build Release, ofuscacion, publish (ReadyToRun + un solo exe
  comprimido), instalador (Inno Setup), zip portable y SHA256SUMS.txt.
  Uso:  powershell -ExecutionPolicy Bypass -File tools\release.ps1 [-Version 1.0.0] [-Salida <carpeta>] [-SinTests] [-SinOfuscar]
                                                                  [-Firmar -Pfx <archivo.pfx> -PfxClave <texto>]
  Parte del ultimo commit (git archive HEAD): lo que no este commiteado no entra.
  Herramientas (se bajan una vez de NuGet y se descomprimen en -Herramientas, sin instalar nada en el sistema):
    Obfuscar 3.0.2 (MIT) e Inno Setup 7.1.1 (paquete Tools.InnoSetup).
  Firma (DESACTIVADA por defecto): con -Firmar firma NebulaDirector.exe, el instalador y el desinstalador con signtool.exe
  (Windows SDK, debe estar en el PATH o en -SignTool) y el certificado -Pfx. El certificado todavia no esta definido.
#>
param(
    [string]$Version = '',
    [string]$Salida = '',
    [string]$Herramientas = 'F:\tmp\NebulaDirector\tools',
    [string]$Trabajo = 'F:\tmp\NebulaDirector\build',
    [switch]$SinTests,
    [switch]$SinOfuscar,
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
if (-not $Salida) { $Salida = "F:\tmp\NebulaDirector\release\$Version" }
$ObfuscarVer = '3.0.2'; $InnoVer = '7.1.1'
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
$obfDir = Join-Path $Herramientas 'obfuscar'; $innoDir = Join-Path $Herramientas 'inno'
Bajar 'Obfuscar' $ObfuscarVer $obfDir
Bajar 'Tools.InnoSetup' $InnoVer $innoDir
$Obfuscar = Join-Path $obfDir 'tools\Obfuscar.Console.exe'
$Iscc = Join-Path $innoDir 'tools\ISCC.exe'
foreach ($f in $Obfuscar, $Iscc) { if (-not (Test-Path $f)) { throw "Falta $f" } }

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
$Core = Join-Path $Src 'src\NebulaDirector.Core'
$props = @('-c', 'Release', '-r', 'win-x64', '--self-contained', '-p:PublishReadyToRun=true', "-p:Version=$Version", '-p:DebugType=none')
Correr 'dotnet' @('restore', (Join-Path $App 'NebulaDirector.App.csproj'), '-r', 'win-x64', '-p:PublishReadyToRun=true')
Correr 'dotnet' (@('build', (Join-Path $App 'NebulaDirector.App.csproj'), '--no-restore', '--nologo') + $props)

# --- Ofuscacion (antes de ReadyToRun: el compilado nativo se genera sobre el IL ya ofuscado) ---
$bin = Join-Path $App 'bin\Release\net10.0-windows\win-x64'
$objApp = Join-Path $App 'obj\Release\net10.0-windows\win-x64\NebulaDirector.dll'
if (-not $SinOfuscar) {
    Paso 'Obfuscar'
    $outObf = Join-Path $W 'ofuscado'
    New-Item -ItemType Directory -Force $outObf | Out-Null
    # Omitidos: tipos que se (de)serializan con System.Text.Json (nombres de propiedad persistidos en disco) y Textos (nombres de recursos).
    # RenameFields=false: renombrar campos de las estructuras de P/Invoke hace fallar la compilacion ReadyToRun (Code generation failed en Win32.*).
    # Los metodos sinteticos de los 'record' (Equals, ToString, Clone...) no se renombran: renombrarlos rompe la carga de tipos.
    $skipM = 'Equals', 'GetHashCode', 'ToString', 'PrintMembers', 'Deconstruct', 'op_Equality', 'op_Inequality', '&lt;Clone&gt;$', 'get_EqualityContract', 'EqualityContract',
        'Dispose', 'DisposeAsync', 'Report', 'Compare', 'CompareTo', 'GetEnumerator', 'MoveNext', 'Reset', 'Close', 'Flush', 'Read', 'Write', 'Seek', 'SetLength', 'Invoke', 'GetObjectData'
    $skipXml = ($skipM | ForEach-Object { "    <SkipMethod type=`"*`" name=`"$_`" />" }) -join "`n"
    $cfg = @"
<?xml version='1.0'?>
<Obfuscator>
  <Var name="InPath" value="$bin" />
  <Var name="OutPath" value="$outObf" />
  <Var name="KeepPublicApi" value="false" />
  <Var name="HidePrivateApi" value="true" />
  <Var name="RenameProperties" value="false" />
  <Var name="RenameEvents" value="false" />
  <Var name="RenameFields" value="false" />
  <Var name="HideStrings" value="true" />
  <Var name="SkipEnums" value="true" />
  <Var name="OptimizeMethods" value="true" />
  <Var name="SuppressIldasm" value="true" />
  <Var name="ReuseNames" value="true" />
  <Var name="UseUnicodeNames" value="false" />
  <AssemblySearchPath path="$bin" />
  <Module file="$bin\NebulaDirector.Core.dll">
    <SkipType name="NebulaDirector.Core.DiskOps.ShrinkStateStore" />
    <SkipType name="NebulaDirector.Core.DiskOps.AppliedTweak" />
$skipXml
  </Module>
  <Module file="$bin\NebulaDirector.dll">
    <SkipType name="NebulaDirector.App.ConfigApp" />
    <SkipType name="NebulaDirector.App.Textos" />
$skipXml
  </Module>
</Obfuscator>
"@
    $cfgPath = Join-Path $W 'obfuscar.xml'
    [IO.File]::WriteAllText($cfgPath, $cfg, (New-Object Text.UTF8Encoding $false))
    Correr $Obfuscar @($cfgPath)
    foreach ($n in 'NebulaDirector.dll', 'NebulaDirector.Core.dll') {
        if (-not (Test-Path (Join-Path $outObf $n))) { throw "Obfuscar no genero $n" }
    }
    # Reemplazo en todos los lugares de donde publish toma los ensamblados
    $o = Join-Path $outObf 'NebulaDirector.dll'; $oc = Join-Path $outObf 'NebulaDirector.Core.dll'
    Copy-Item $o $objApp -Force; Copy-Item $o (Join-Path $bin 'NebulaDirector.dll') -Force
    Get-ChildItem $Core -Recurse -Filter 'NebulaDirector.Core.dll' | Where-Object { $_.FullName -notmatch '\\ref(int)?\\' } | ForEach-Object { Copy-Item $oc $_.FullName -Force }
    Copy-Item $oc (Join-Path $bin 'NebulaDirector.Core.dll') -Force
    # El mapa de nombres queda en la carpeta de trabajo (privado: sirve para entender trazas de error), nunca en la salida publica.
}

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
# LICENSE en UTF-8 con BOM para que el asistente muestre bien los acentos
$lic = Join-Path $W 'LICENSE.txt'
[IO.File]::WriteAllText($lic, [IO.File]::ReadAllText((Join-Path $Src 'LICENSE'), [Text.Encoding]::UTF8), (New-Object Text.UTF8Encoding $true))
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
