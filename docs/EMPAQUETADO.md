# Empaquetado de Nebula Director (Windows x64)

El código es abierto (GPL v3): no se ofusca. Las versiones oficiales las compila GitHub Actions desde el código público (`.github/workflows/release.yml`, al subir una etiqueta `v*`) y se publican en las Releases de GitHub y en https://nebuladirector.com.

## Compilar en local

Todo sale de un solo comando, sobre el último commit:

```
powershell -ExecutionPolicy Bypass -File tools\release.ps1            # sin firma
powershell -ExecutionPolicy Bypass -File tools\release.ps1 -Firmar -Pfx <cert.pfx> -PfxClave <clave>   # con un certificado propio
```

Salida en `F:\tmp\NebulaDirector\release\<versión>\` (se cambia con `-Salida`): `NebulaDirector-Setup-<v>-x64.exe`, `NebulaDirector-Portable-<v>-x64.zip` y `SHA256SUMS.txt`.

Pasos del script: bajar Inno Setup (una vez, de NuGet, sin instalar nada en el sistema) → copia limpia del commit (`git archive HEAD`) → `dotnet test` → build Release win-x64 → publish (ReadyToRun + un solo exe comprimido) → instalador Inno Setup → zip portable → SHA-256.

## Qué se aplica

| Opción | Decisión | Razón |
|---|---|---|
| NativeAOT | Descartada | Windows Forms no es compatible con NativeAOT/recorte: el SDK corta con `NETSDK1175`. Además `System.Management` (WMI) usa reflexión y COM. |
| ReadyToRun | Aplicada | El exe lleva código nativo además del IL (arranque más rápido). |
| Single-file comprimido | Aplicada | `PublishSingleFile` + `EnableCompressionInSingleFile`: un solo exe de unos 55 MB. No usa `IncludeAllContentForSelfExtract`. |
| Ofuscación | No | El código es abierto y la firma de SignPath exige builds verificables desde el código. |
| Firma Authenticode | Preparada | En GitHub Actions con SignPath Foundation (ver `CODE_SIGNING_POLICY.md`), desactivada hasta que SignPath apruebe el proyecto. En local, `-Firmar -Pfx ...` con `signtool`. |

## Instalador

`installer\NebulaDirector.iss` (Inno Setup): instala en `Program Files\Nebula Director`, acceso directo en el menú Inicio, acceso en el escritorio opcional (tarea, desmarcada), desinstalador, página de licencia (la GPL v3, `LICENSE`), idioma español o inglés, ícono propio. Requiere Windows 10 1607 o Windows Server 2016 (10.0.14393) o más nuevo, x64. En Server 2016 con .NET Framework menor a 4.7.2 muestra un aviso (no bloquea; en modo silencioso no pregunta). El desinstalador no borra los datos del programa (`%ProgramData%\NebulaDirector\estado`, `%LocalAppData%\NebulaDirector\config.json`, informes en Documentos): los diarios de clon sirven para retomar.

Ícono: `src\NebulaDirector.App\Recursos\nebula.ico`, es el `ApplicationIcon` del exe y el del instalador.

Instalación silenciosa: `NebulaDirector-Setup-1.0.0-x64.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART`.

## Firma

Sin firma, SmartScreen avisa de "editor desconocido" al primer uso. El paso de firma con SignPath en `release.yml` está desactivado (`if: false`) hasta que SignPath Foundation apruebe el proyecto; al activarlo hay que cargar en GitHub el secret `SIGNPATH_API_TOKEN` y las variables `SIGNPATH_ORGANIZATION_ID`, `SIGNPATH_PROJECT_SLUG`, `SIGNPATH_SIGNING_POLICY_SLUG`.
