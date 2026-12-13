# Nebula Director

Español | [English](README.md)

Gestor de discos gratuito y de código abierto para Windows: **Copia** archivo por archivo con **Verificación** real, **Clon** de discos completos (datos o sistema), particiones, salud SMART, prueba de superficie, ZFS, RAID, Dev Drive/ReFS y conversión de NTFS en el mismo disco, con una ventana moderna y una consola completa.

Licencia GNU GPL v3 o posterior. Sitio oficial y descargas: https://nebuladirector.com

![Ventana principal](https://nebuladirector.com/images/capturas/principal-es.webp)

| Salud | Clon | ZFS |
|---|---|---|
| ![Salud](https://nebuladirector.com/images/capturas/salud-es-640.webp) | ![Clon](https://nebuladirector.com/images/capturas/clon.webp) | ![ZFS](https://nebuladirector.com/images/capturas/zfs-es-560.webp) |

## Qué hace

- **Copia** con verificación real: después de escribir, relee el destino salteando la caché de Windows y compara cada archivo con una huella XxHash128 calculada mientras leía el original. Maneja rutas larguísimas, enlaces, permisos (DACL/SACL), flujos alternativos, archivos en uso (instantáneas VSS) y retoma copias interrumpidas.
- **Clon** de discos completos, incluido el del sistema, con verificación.
- Gestor de particiones, achicar Windows en caliente, panel de salud SMART, prueba de superficie.
- ZFS (OpenZFS para Windows, se descarga a pedido), RAID (ZFS, Espacios de almacenamiento, discos dinámicos), Dev Drive / ReFS y conversión de NTFS sin perder datos.
- Informe final de cada operación. Español e inglés.

La lista completa de funciones está en [docs/FUNCIONES.md](docs/FUNCIONES.md).

## Descarga

Instalador o zip portable en https://nebuladirector.com o en las [Releases de GitHub](https://github.com/Reikor-Arg/NebulaDirector/releases). Cada versión la compila GitHub Actions desde este código y trae un `SHA256SUMS.txt` para verificar los archivos.

Requisitos: Windows 10 1607 / Windows Server 2016 o más nuevo, x64. El programa pide permisos de administrador (trabaja sobre discos). No hay que instalar nada más: .NET viene incluido.

## Compilar desde el código

Requisitos: Windows x64 y el [SDK de .NET 10](https://dotnet.microsoft.com/download).

```
git clone https://github.com/Reikor-Arg/NebulaDirector.git
cd NebulaDirector
dotnet build NebulaDirector.sln -c Release
dotnet test NebulaDirector.sln -c Release
```

Instalador, zip portable y sumas de control (usa PowerShell; baja Inno Setup a una carpeta de herramientas, no instala nada):

```
powershell -ExecutionPolicy Bypass -File tools\release.ps1
```

Ver [docs/EMPAQUETADO.md](docs/EMPAQUETADO.md). El diseño está en [docs/DISENO.md](docs/DISENO.md) y el vocabulario en [GLOSSARY.md](GLOSSARY.md). Las pruebas de `tests/admin` y `tests/vm` modifican discos de verdad: hay que correrlas solo en una máquina virtual.

## Privacidad

El programa no envía información a otros sistemas de red salvo que lo pidas. La única conexión es la descarga del driver OpenZFS cuando elegís ZFS y los enlaces que abrís vos. Ver [CODE_SIGNING_POLICY.md](CODE_SIGNING_POLICY.md).

## Reportar errores y pedir ayuda

- Errores y consultas: https://nebuladirector.com/soporte/ (o abrí un [issue](https://github.com/Reikor-Arg/NebulaDirector/issues)).
- Vulnerabilidades: ver [SECURITY.md](SECURITY.md). No las publiques como issue.

## Donaciones

El programa es y seguirá siendo gratuito. Si querés apoyar el proyecto, las donaciones son voluntarias: https://nebuladirector.com

## Licencia

Copyright (c) Nebula Director contributors. Software libre bajo la [GNU General Public License v3.0 o posterior](LICENSE) (`GPL-3.0-or-later`). Se ofrece sin garantía. Componentes de terceros: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

Las herramientas de discos pueden borrar datos cuando se lo ordenás. Revisá cada plan antes de confirmar y mantené respaldos. Un RAID no reemplaza un respaldo.
