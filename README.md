# Nebula Director

[Español](README.es.md) | English

Free and open source disk manager for Windows: file-by-file **Copy with real Verification**, whole-disk **Clone** (data or system), partitions, SMART health, surface test, ZFS, RAID, Dev Drive/ReFS and in-place NTFS conversion, with a modern window and a full command line.

Licensed under the GNU GPL v3 or later. Official site and downloads: https://nebuladirector.com

![Main window](https://nebuladirector.com/images/capturas/principal-es.webp)

| Health | Clone | ZFS |
|---|---|---|
| ![Health](https://nebuladirector.com/images/capturas/salud-es-640.webp) | ![Clone](https://nebuladirector.com/images/capturas/clon.webp) | ![ZFS](https://nebuladirector.com/images/capturas/zfs-es-560.webp) |

(The screenshots show the Spanish interface; the program is also available in English.)

## What it does

- **Copy** with real verification: after writing, it re-reads the destination bypassing the Windows cache and compares every file with an XxHash128 hash computed while reading the source. Handles very long paths, junctions, permissions (DACL/SACL), alternate data streams, files in use (VSS snapshots) and resumes interrupted copies.
- **Clone** of whole disks, including the system disk, with verification.
- Partition manager, shrink Windows live, SMART health panel, surface test.
- ZFS (OpenZFS for Windows, downloaded on request), RAID (ZFS, Storage Spaces, dynamic disks), Dev Drive / ReFS, and NTFS conversion without losing data.
- Final report for every operation. Spanish and English.

The full feature list is in [docs/FUNCIONES.md](docs/FUNCIONES.md) (Spanish).

## Download

Get the installer or the portable zip from https://nebuladirector.com or from the [GitHub Releases](https://github.com/Reikor-Arg/NebulaDirector/releases). Every release is built by GitHub Actions from this source code and ships a `SHA256SUMS.txt` to verify the files.

Requirements: Windows 10 1607 / Windows Server 2016 or newer, x64. The program asks for administrator rights (it works on disks). Nothing else to install: .NET is included.

## Build from source

Requirements: Windows x64, [.NET 10 SDK](https://dotnet.microsoft.com/download).

```
git clone https://github.com/Reikor-Arg/NebulaDirector.git
cd NebulaDirector
dotnet build NebulaDirector.sln -c Release
dotnet test NebulaDirector.sln -c Release
```

Installer, portable zip and checksums (needs PowerShell; downloads Inno Setup into a tools folder, installs nothing):

```
powershell -ExecutionPolicy Bypass -File tools\release.ps1
```

See [docs/EMPAQUETADO.md](docs/EMPAQUETADO.md) (Spanish). Design notes are in [docs/DISENO.md](docs/DISENO.md) and [GLOSSARY.md](GLOSSARY.md). The tests in `tests/admin` and `tests/vm` change real disks and are meant to run in a virtual machine only.

## Privacy

The program does not send any information to other networked systems unless you ask for it. The only connection is the download of the OpenZFS driver when you choose ZFS, and the links you open yourself. See [CODE_SIGNING_POLICY.md](CODE_SIGNING_POLICY.md).

## Reporting bugs and getting help

- Bugs and questions: https://nebuladirector.com/soporte/ (or open an [issue](https://github.com/Reikor-Arg/NebulaDirector/issues)).
- Security vulnerabilities: see [SECURITY.md](SECURITY.md). Please do not open public issues for them.

## Donations

The program is and will remain free. If you want to support the project, donations are voluntary: https://nebuladirector.com

## License

Copyright (c) Nebula Director contributors. Free software under the [GNU General Public License v3.0 or later](LICENSE) (`GPL-3.0-or-later`). It comes with no warranty. Third-party components: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

Disk tools can erase data when you tell them to. Review every plan before confirming and keep backups. A RAID is not a backup.
