# SPDX-License-Identifier: GPL-3.0-or-later
<#
  Corre todas las pruebas de administrador: cada tests\admin\*.ps1 (infra primero, el resto en orden alfabético).
  Ejecutar desde una consola elevada:  powershell -ExecutionPolicy Bypass -File tests\admin\correr-todo.ps1
  Hace dotnet publish single-file self-contained Release win-x64 y escribe todo en F:\tmp\DiskSavior\admin-log.txt.
  Sigue aunque un script falle; al final deja el resumen en F:\tmp\DiskSavior\admin-fin.txt.
#>
$ErrorActionPreference = 'Continue'
$Repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$Exe  = [IO.Path]::GetFullPath((Join-Path $Repo 'src\NebulaDirector.App\bin\Release\net10.0-windows\win-x64\publish\NebulaDirector.exe'))
$Dir  = 'F:\tmp\DiskSavior'
$Log  = Join-Path $Dir 'admin-log.txt'
$Fin  = Join-Path $Dir 'admin-fin.txt'
New-Item -ItemType Directory -Force -Path $Dir | Out-Null
if (Test-Path $Fin) { Remove-Item $Fin -Force }

$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host 'Hace falta correr como administrador.' -ForegroundColor Red
    exit 2
}

Start-Transcript -Path $Log -Force | Out-Null
$resultado = New-Object System.Collections.Generic.List[string]
try {
    Write-Host '=== dotnet publish (single-file, self-contained, Release, win-x64) ==='
    & dotnet publish (Join-Path $Repo 'src\NebulaDirector.App') -c Release -r win-x64 --self-contained `
        -p:PublishSingleFile=true 2>&1 | Out-Host
    $okPublish = ($LASTEXITCODE -eq 0)
    $resultado.Add($(if ($okPublish) { 'publish: OK' } else { 'publish: FALLÓ' }))

    # Todos los tests\admin\*.ps1 menos este, en orden alfabético; infra siempre primero.
    $scripts = Get-ChildItem -Path $PSScriptRoot -Filter '*.ps1' -File | Where-Object { $_.Name -ne 'correr-todo.ps1' } |
        Sort-Object @{ Expression = { $_.BaseName -ne 'infra' } }, @{ Expression = { $_.BaseName } } | ForEach-Object { $_.BaseName }
    foreach ($nombre in $scripts) {
        Write-Host ''
        Write-Host "=== $nombre.ps1 ==="
        if (-not $okPublish -and $nombre -ne 'infra') {
            Write-Host 'Se omite: el publish falló.'
            $resultado.Add("${nombre}.ps1: FALLÓ (sin exe publicado)")
            continue
        }
        $ok = $false
        try {
            & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot "$nombre.ps1") @(if ($nombre -ne 'infra') { '-Exe', $Exe }) 2>&1 | Out-Host
            $ok = ($LASTEXITCODE -eq 0)
        }
        catch { Write-Host "Excepción: $_" -ForegroundColor Red }
        $resultado.Add($(if ($ok) { "${nombre}.ps1: OK" } else { "${nombre}.ps1: FALLÓ" }))
    }
}
finally {
    Write-Host ''
    Write-Host '=== RESUMEN ==='
    $resultado | ForEach-Object { Write-Host $_ }
    Stop-Transcript | Out-Null
    $resultado | Set-Content -Path $Fin -Encoding UTF8
}
