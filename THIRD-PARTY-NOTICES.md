# Avisos de terceros / Third-party notices

Nebula Director es software propietario gratuito (ver `LICENSE`). Usa los siguientes componentes de terceros, cada uno con su propia licencia. Ninguno es GPL ni copyleft fuerte; todos permiten distribución dentro de un producto de código cerrado.

## Se distribuyen dentro del ejecutable

| Componente | Versión | Licencia |
|---|---|---|
| .NET runtime y bibliotecas base (Microsoft.NETCore.App, Microsoft.WindowsDesktop.App / Windows Forms), self-contained | 10.x | MIT |
| System.IO.Hashing (XxHash128) | 11.0.1 | MIT |
| System.Management (WMI) | 11.0.1 | MIT |

Los textos de licencia MIT de estos componentes son los publicados por Microsoft / .NET Foundation en https://github.com/dotnet/runtime y https://github.com/dotnet/winforms.

## No se distribuyen: se descargan aparte, solo si el usuario lo elige

| Componente | Versión | Licencia | Nota |
|---|---|---|---|
| OpenZFS for Windows (openzfsonwindows) | tag `zfswin-2.4.4p1` | CDDL 1.0 (OpenZFS) | Se descarga desde su publicación oficial al elegir ZFS; no se redistribuye. SHA-256 y firma Authenticode verificados antes de instalar. |

## Solo desarrollo y pruebas (no van en el producto)

| Componente | Licencia |
|---|---|
| xunit, xunit.runner.visualstudio | Apache 2.0 |
| Microsoft.NET.Test.Sdk | MIT |
| coverlet.collector | MIT |

## Verificación

No hay dependencias GPL/LGPL/AGPL. WinFsp (GPL) y Dokany (LGPL) no se usan.
