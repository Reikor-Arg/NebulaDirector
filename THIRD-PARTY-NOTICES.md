# Avisos de terceros / Third-party notices

Nebula Director es software libre bajo la GNU General Public License v3 o posterior (`GPL-3.0-or-later`, ver `LICENSE`). Nebula Director is free software under the GNU GPL v3 or later.

Usa los siguientes componentes de terceros, cada uno con su propia licencia. Todas las licencias de abajo (MIT, Apache 2.0) son compatibles con la GPL v3, así que el conjunto se distribuye bajo la GPL v3. / All licenses below (MIT, Apache 2.0) are compatible with GPLv3.

## Se distribuyen dentro del ejecutable / Shipped inside the executable

| Componente | Versión | Licencia |
|---|---|---|
| .NET runtime y bibliotecas base (Microsoft.NETCore.App, Microsoft.WindowsDesktop.App / Windows Forms), self-contained | 10.x | MIT |
| System.IO.Hashing (XxHash128) | 11.0.1 | MIT |
| System.Management (WMI) | 11.0.1 | MIT |

Los textos de licencia MIT de estos componentes son los publicados por Microsoft / .NET Foundation en https://github.com/dotnet/runtime y https://github.com/dotnet/winforms.

## No se distribuyen: se descargan aparte, solo si el usuario lo elige / Not distributed: downloaded separately on request

| Componente | Versión | Licencia | Nota |
|---|---|---|---|
| OpenZFS for Windows (openzfsonwindows) | tag `zfswin-2.4.4p1` | CDDL 1.0 (OpenZFS) | Se descarga desde su publicación oficial al elegir ZFS; no se redistribuye ni se enlaza con el programa (se usa como programa externo). SHA-256 y firma Authenticode verificados antes de instalar. |

## Solo desarrollo, pruebas y empaquetado (no van en el producto) / Development, tests and packaging only

| Componente | Licencia |
|---|---|
| xunit, xunit.runner.visualstudio | Apache 2.0 |
| Microsoft.NET.Test.Sdk | MIT |
| coverlet.collector | MIT |
| Inno Setup (compila el instalador) | Inno Setup License (permisiva) |

## Verificación

No hay dependencias GPL-incompatibles. WinFsp (GPL con excepción) y Dokany (LGPL) no se usan en esta versión.
