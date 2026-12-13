# Empaquetado de Nebula Director (Windows x64)

Todo sale de un solo comando, sobre el último commit:

```
powershell -ExecutionPolicy Bypass -File tools\release.ps1            # sin firma
powershell -ExecutionPolicy Bypass -File tools\release.ps1 -Firmar -Pfx <cert.pfx> -PfxClave <clave>   # con firma (certificado a definir)
```

Salida en `F:\tmp\NebulaDirector\release\<versión>\`: `NebulaDirector-Setup-<v>-x64.exe`, `NebulaDirector-Portable-<v>-x64.zip` y `SHA256SUMS.txt`.

Pasos del script: bajar herramientas (una vez, de NuGet, sin instalar nada en el sistema) → copia limpia del commit (`git archive HEAD`) → `dotnet test` (binarios normales, sin ofuscar) → build Release win-x64 → Obfuscar sobre `NebulaDirector.Core.dll` y `NebulaDirector.dll` → publish (ReadyToRun + un solo exe comprimido) → instalador Inno Setup → zip portable → SHA-256.

Herramientas (en `F:\tmp\NebulaDirector\tools\`): Obfuscar 3.0.2 (MIT) e Inno Setup 7.1.1 (paquete NuGet `Tools.InnoSetup`). Ninguna se instala en el sistema.

## Protección del código: qué se aplicó y por qué

| Opción | Decisión | Razón |
|---|---|---|
| NativeAOT | Descartada | Windows Forms no es compatible con NativeAOT/recorte: el SDK corta con `NETSDK1175` (comprobado con `PublishAot=true`). Además `System.Management` (WMI) usa reflexión y COM. |
| ReadyToRun | Aplicada | El exe lleva código nativo además del IL (arranque más rápido). No es protección fuerte: el IL sigue dentro. |
| Ofuscación con Obfuscar | Aplicada | Renombra tipos, métodos y parámetros a nombres sin sentido (`A`, `a`, `B`...) y oculta los textos literales del código (`HideStrings`). Se aplica ANTES de ReadyToRun, así el nativo se genera sobre el IL ya ofuscado. |
| Single-file comprimido | Aplicada | `PublishSingleFile` + `EnableCompressionInSingleFile`: un solo exe de unos 55 MB (antes 109 MB sin comprimir). No usa `IncludeAllContentForSelfExtract` (extraería todo a una carpeta temporal en cada arranque). |
| Firma Authenticode | Preparada, desactivada | `-Firmar -Pfx ...`: firma el exe, el instalador y el desinstalador con `signtool`. Falta el certificado. |

Qué NO se ofusca y por qué:
- Nombres de campos (`RenameFields=false`): renombrarlos rompe la compilación ReadyToRun de las estructuras de P/Invoke (`Code generation failed` en `Win32.*`).
- Propiedades y eventos: se persisten con `System.Text.Json` y se enlazan por nombre en Windows Forms.
- Enumeraciones (`SkipEnums`): se guardan por nombre en los diarios de clon y conversión y se leen con `Enum.Parse`.
- `ConfigApp`, `ShrinkStateStore`, `AppliedTweak` (JSON en disco) y `Textos` (nombres de recursos).
- Métodos sintéticos de los `record` (`Equals`, `ToString`, `Clone`...) y los que implementan interfaces de .NET (`Dispose`, `Report`, `Compare`, `Read`, `Write`...): Obfuscar los renombra mal y falla la carga del tipo (`TypeLoadException`, visto en `ConversionJournal.Dispose`); solo apareció en la suite de la VM, no en `--help`/`disks`.
- Recursos `.resx` (los textos es/en siguen en claro dentro del ensamblado) y todo lo de .NET / Windows Forms / System.Management.

## Qué protege y qué no (honesto)

Protege contra: abrir el exe en un decompilador (ILSpy, dnSpy, dotPeek) y leer código con nombres y textos legibles. Los tipos y métodos propios quedan con nombres sin sentido, los textos literales del código no se ven a simple vista y el exe va comprimido.

NO protege contra un analista con tiempo:
- Un programa .NET siempre contiene el IL (también con ReadyToRun) y el IL se puede decompilar. La estructura de las clases, el flujo de control y las llamadas a la API de Windows y a WMI siguen siendo visibles; solo se pierden los nombres.
- `HideStrings` de Obfuscar es básico: los textos se descifran al ejecutar y un depurador o un volcado de memoria los muestra.
- Se ven los nombres de campos, propiedades, enumeraciones y los textos de recursos (la interfaz completa).
- No hay antidepuración ni virtualización del código. Un ofuscador comercial agrega más capas pero tampoco lo hace imposible.
- El exe comprimido se descomprime al ejecutarse: se puede volcar de memoria.

La protección real de una licencia propietaria sigue siendo el EULA (`LICENSE`); la ofuscación sube el costo de leer el código, no lo impide.

El mapa de nombres (`Mapping.txt`) queda en la carpeta de trabajo `F:\tmp\NebulaDirector\build\<v>\ofuscado\` y nunca en la salida: sirve para entender una traza de error de un cliente.

## Instalador

`installer\NebulaDirector.iss` (Inno Setup): instala en `Program Files\Nebula Director`, acceso directo en el menú Inicio, acceso en el escritorio opcional (tarea, desmarcada), desinstalador, página de EULA (`LICENSE`, ES/EN), idioma español o inglés, ícono propio. Requiere Windows 10 1607 o Windows Server 2016 (10.0.14393) o más nuevo, x64. En Server 2016 con .NET Framework menor a 4.7.2 muestra un aviso (no bloquea; en modo silencioso no pregunta). El desinstalador no borra los datos del programa (`%ProgramData%\NebulaDirector\estado`, `%LocalAppData%\NebulaDirector\config.json`, informes en Documentos): los diarios de clon sirven para retomar.

Ícono: `src\NebulaDirector.App\Recursos\nebula.ico`, generado desde `NebulaDirectorWeb\public\images\logo.svg` (16 a 256 px); es el `ApplicationIcon` del exe y el del instalador.

Instalación silenciosa: `NebulaDirector-Setup-1.0.0-x64.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART`.

## Firma (pendiente)

Todo está cableado en `tools\release.ps1 -Firmar`: `signtool sign /fd SHA256 /tr <sello> /td SHA256` sobre `NebulaDirector.exe`, el instalador y el desinstalador (`SignTool=firmar` + `SignedUninstaller=yes`). Falta definir el certificado de firma de código y tener `signtool.exe` (Windows SDK) en el PATH. Sin firma, SmartScreen avisa de "editor desconocido" al primer uso. La firma del exe single-file se hace después del empaquetado; no está probada porque no hay certificado.
