# Nebula Director — diseño y contrato entre módulos

Vocabulario: ver `GLOSSARY.md` (Origen, Destino, Copia, Clon, Clon de sistema, Verificación, Chequeo de salud, Instantánea, Conflicto, Informe). Usar esos términos en UI, código y comentarios.

## Producto
- Un solo `.exe` portable (`dotnet publish -r win-x64 --self-contained -p:PublishSingleFile=true`), .NET 10, `net10.0-windows`, manifest `requireAdministrator`.
- Sin argumentos: ventana (WinForms). Con argumentos: modo consola (`AttachConsole(ATTACH_PARENT_PROCESS)`).
- Interfaz en español e inglés (recursos `.resx`, idioma por defecto el del sistema, selector en la ventana).
- Software libre, GPL v3 o posterior (texto en `LICENSE`, SPDX `GPL-3.0-or-later`). Repo `Reikor-Arg/NebulaDirector`. Comentarios y mensajes en español rioplatense.
- Sin firma de IA en ningún archivo, comentario ni commit.

## Estructura
```
NebulaDirector.sln
src/NebulaDirector.Core/        biblioteca (todo el motor)
  Contracts/                   interfaces y modelos de este documento (los crea la fase 1, nadie más los cambia sin avisar)
  Native/                      P/Invoke compartido (kernel32, advapi32, DeviceIoControl, estructuras)
  Hashing/                     XxHash128 (System.IO.Hashing) + lectura sin caché
  Health/                      SMART
  Snapshots/                   VSS
  Disks/                       enumerar discos y particiones
  Copy/                        motor de Copia
  Clone/                       motor de Clon y Clon de sistema
  Reporting/                   Informe HTML
src/NebulaDirector.App/         exe: WinForms + modo consola + localización
tests/NebulaDirector.Tests/     xUnit
tests/admin/                   scripts PowerShell de prueba que necesitan admin (VHDX)
```

## Contrato (namespace `NebulaDirector.Core.Contracts`)
```csharp
public enum ReportStatus { Ok, Identical, Skipped, Failed }
public sealed record ReportEntry(string Item, ReportStatus Status, string? Reason);
public sealed class Report {
    public string Operation { get; init; }            // "Copia" | "Clon" | "Clon de sistema"
    public string Source { get; init; } public string Destination { get; init; }
    public DateTime StartedUtc { get; init; } public DateTime FinishedUtc { get; set; }
    public bool Aborted { get; set; } public string? AbortReason { get; set; }
    public List<DiskHealth> Health { get; } = new();
    public List<ReportEntry> Entries { get; } = new();  // thread-safe al agregar (lock)
    public long BytesCopied { get; set; } public long BytesVerified { get; set; }
}
public interface IReportWriter { string WriteHtml(Report report, string directory); } // devuelve ruta

public sealed record ProgressInfo(string Phase, string? CurrentItem, long BytesDone, long BytesTotal,
                                  long ItemsDone, long ItemsTotal, double BytesPerSecond);
public enum LogLevel { Info, Warning, Error }
public interface IProgressSink { void Report(ProgressInfo p); void Log(LogLevel level, string message); }

// Salud
public enum HealthStatus { Ok, Warning, Bad, Unknown }
public sealed record DiskHealth(int DiskNumber, string Model, string? Serial, HealthStatus Status, IReadOnlyList<string> Findings);
public interface IHealthChecker { DiskHealth Check(int diskNumber); }

// Discos
public enum PartitionStyleKind { Mbr, Gpt, Raw }
public sealed record PartitionInfo(int Number, long Offset, long Length, Guid? GptType, Guid? GptId, byte? MbrType,
                                   bool IsActive, string? DriveLetter, string? FileSystem, string? VolumePath);
public sealed record DiskInfo(int Number, string Model, string? Serial, long SizeBytes, int LogicalSectorSize,
                              int PhysicalSectorSize, PartitionStyleKind Style, bool IsBoot, bool IsSystem,
                              IReadOnlyList<PartitionInfo> Partitions);
public interface IDiskEnumerator { IReadOnlyList<DiskInfo> GetDisks(); int GetDiskNumberForPath(string path); }

// Instantánea
public interface ISnapshot : IDisposable {      // Dispose borra la instantánea
    string OriginalVolume { get; }              // "D:\"
    string DeviceObject { get; }                // "\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopyN"
    string MapPath(string originalPath);        // "D:\x\y" -> "\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopyN\x\y"
}
public interface ISnapshotProvider { ISnapshot Create(string volumeRoot); }

// Copia
public enum ConflictMode { Ask, Automatic }
public enum ConflictAction { Overwrite, Skip, CreateNumbered }
public sealed record ConflictInfo(string RelativePath, long SourceSize, DateTime SourceModifiedUtc, long DestinationSize, DateTime DestinationModifiedUtc);
public sealed record ConflictDecision(ConflictAction Action, bool ApplyToAll);
public interface IConflictResolver { ConflictDecision Resolve(ConflictInfo info); }
public sealed record CopyOptions(string Source, string Destination, ConflictMode ConflictMode,
                                 bool UseSnapshot = true, int ReadRetries = 3, int WriteRetries = 3);
public interface ICopyEngine { Task<Report> RunAsync(CopyOptions options, IConflictResolver resolver, IProgressSink progress, CancellationToken ct); }

// Clon
public sealed record CloneOptions(int SourceDisk, int DestinationDisk, PartitionStyleKind? ConvertTo);
public sealed record PlannedPartition(PartitionInfo Source, long NewOffset, long NewLength, string Method, bool Grow, bool Shrink);
// Method: "Bloques" (sectores usados) | "Raw" (todos los sectores) | "Archivos" (copia a nivel archivo, para achicar)
public sealed record ClonePlan(CloneOptions Options, DiskInfo Source, DiskInfo Destination, bool IsSystemClone,
                               PartitionStyleKind TargetStyle, IReadOnlyList<PlannedPartition> Partitions,
                               IReadOnlyList<string> Warnings);
public interface ICloneEngine {
    ClonePlan Plan(CloneOptions options);   // valida y explica; lanza InvalidOperationException con mensaje claro si no se puede
    Task<Report> RunAsync(ClonePlan plan, IProgressSink progress, CancellationToken ct);
}
```

## Reglas comunes
- Requiere admin. Habilitar `SeBackupPrivilege`, `SeRestorePrivilege`, `SeSecurityPrivilege`, `SeManageVolumePrivilege` al arrancar (`Native/Privileges`).
- Rutas largas: siempre prefijo `\\?\` (o `\\?\UNC\`). Nunca depender de MAX_PATH. `longPathAware` en el manifest.
- **Verificación**: después de escribir cada archivo/bloque: `FlushFileBuffers`, cerrar, reabrir el Destino con `FILE_FLAG_NO_BUFFERING` (buffers alineados con `NativeMemory.AlignedAlloc` al tamaño de sector físico, largo múltiplo de sector; el último tramo se lee redondeado y se recorta), calcular XxHash128 y comparar con el hash del Origen calculado mientras se leía. Distinto = error de escritura.
- **Error de lectura del Origen**: reintentar `ReadRetries` veces; si sigue, `ReportEntry(Failed, motivo)` y seguir.
- **Error de escritura o Verificación distinta en el Destino**: reintentar `WriteRetries` veces; si sigue, abortar todo (`Report.Aborted = true`, `AbortReason`).
- El Chequeo de salud SMART lo hace la App antes de llamar a los motores (avisa y pregunta). Los motores no preguntan nada salvo Conflictos vía `IConflictResolver`.
- Informe HTML en `%USERPROFILE%\Documents\NebulaDirector\Informes\informe-AAAAMMDD-HHMMSS.html`.

## Copia
- Origen leído desde una Instantánea VSS del volumen del Origen (`UseSnapshot`). WMI solo crea Instantáneas persistentes: cada una se anota en `%ProgramData%\NebulaDirector\estado\vss-propias.tsv` (id, PID, inicio del proceso) y al crear una nueva se borran las anotadas cuyo proceso ya no existe; nunca las ajenas.
- Enumeración propia (`FindFirstFileExW` con `FIND_FIRST_EX_LARGE_FETCH`), sin seguir puntos de reanálisis.
- Puntos de reanálisis name-surrogate (symlinks, junctions; bit `0x20000000` del tag en `dwReserved0`): se copian como tales (`FSCTL_GET_REPARSE_POINT` → `FSCTL_SET_REPARSE_POINT`, abrir con `FILE_FLAG_OPEN_REPARSE_POINT`). Nunca se siguen. Los demás tags (nube, WOF, dedup…) se tratan como archivo o carpeta común (datos, ADS, hijos).
- Seguridad del Destino: una carpeta o archivo del Destino con atributo de reanálisis que no creó la corrida es Conflicto (no se entra ni se escribe a través). El Destino se abre siempre con `FILE_FLAG_OPEN_REPARSE_POINT` y con `GetFinalPathNameByHandle` se comprueba que el handle quedó bajo la raíz real del Destino (si no, ese ítem es `Failed`). Si el proceso es admin, las carpetas que crea la corrida nacen con DACL protegida admin+SYSTEM hasta la fase "Carpetas". Reemplazar un archivo = borrar el nombre y crear de nuevo (nunca truncar: corrompería otros enlaces duros). `SeBackup`/`SeRestore` siguen habilitados todo el proceso (token), no solo alrededor de cada operación.
- Enlaces duros: si `nNumberOfLinks > 1`, mapa FileId(origen) → ruta destino; el segundo y siguientes se crean con `CreateHardLinkW` (si no, `node_modules` de pnpm multiplica el tamaño).
- Metadatos: fechas (creación, modificación, acceso, cambio), atributos, seguridad completa (owner, group, DACL, SACL vía `GetFileSecurityW`/`SetFileSecurityW` con privilegios), ADS (`FindFirstStreamW`, cada stream copiado y verificado), compresión NTFS (`FSCTL_SET_COMPRESSION`), sparse (`FSCTL_SET_SPARSE` + `FSCTL_QUERY_ALLOCATED_RANGES`, solo se escriben los rangos con datos). Carpetas: mismos metadatos, fechas al final (después de llenarlas).
- Archivos cifrados EFS: se copian con `ReadEncryptedFileRaw`/`WriteEncryptedFileRaw`; si falla, `Failed` con motivo. El Destino se flushea reabriéndolo (`FlushFileBuffers`), pero la Verificación del cifrado relee con `ReadEncryptedFileRaw`, que no admite `FILE_FLAG_NO_BUFFERING`: pasa por la caché del sistema.
- Excluir siempre, solo en la raíz del Origen: `System Volume Information`, `$RECYCLE.BIN`, `pagefile.sys`, `hiberfil.sys`, `swapfile.sys`, y la carpeta `.NebulaDirector` del Destino.
- Conflictos: si existe en el Destino → calcular XxHash128 de ambos; igual = `Identical` (saltear sin preguntar). Distinto: `ConflictMode.Automatic` → `CreateNumbered` ("nombre (1).ext", "(2)"…); `Ask` → `IConflictResolver` (respetar `ApplyToAll`).
- Retomar: diario append-only en `<Destino>\.NebulaDirector\diario.tsv` (ruta relativa, tamaño, fecha mod. del Origen, hash, estado). Al relanzar: lo que figura verificado y no cambió en el Origen (tamaño + fecha) se saltea; lo que cambió se vuelve a copiar. Al terminar sin aborto se borra el diario (el Informe queda en Documentos).
- Chequear espacio libre antes de empezar (contando enlaces duros una sola vez).
- Paralelismo: lectura/escritura de archivos grandes con buffers de 4 MiB, varios archivos chicos en paralelo (configurable, por defecto 4).

## Clon (datos y sistema)
- `Plan`: nunca permite como Destino el disco de arranque/sistema (`IsBoot`/`IsSystem`) ni Origen == Destino. Detecta Clon de sistema si el Origen es el disco con `IsBoot`/`IsSystem` o contiene `\Windows\System32\winload.*`.
- Tabla del Destino = la del Origen salvo `ConvertTo`. GPT→MBR solo si el disco ≤ 2 TiB y entran las particiones (MSR se descarta; EFI se reemplaza por partición de sistema activa NTFS 500 MB). MBR→GPT: se crean EFI (FAT32 260 MB) y MSR (16 MB).
- GUIDs nuevos (disco y particiones GPT) / firma MBR nueva en el Destino para que Windows no lo ponga offline por colisión.
- Partición NTFS con letra o volumen: se lee de una Instantánea del volumen (`DeviceObject` abierto en crudo), solo los clústeres usados (`FSCTL_GET_VOLUME_BITMAP`), más siempre el sector de arranque y la copia de respaldo. Particiones sin volumen montable (EFI, MSR, Recovery, otras): Raw desde `\\.\PhysicalDriveN`.
- Destino más grande: crece la partición de datos más grande; las que estén detrás (p. ej. Recovery) se corren al final del disco. Después de escribir: `FSCTL_EXTEND_VOLUME` (o `Resize-Partition`) sobre el volumen.
- Destino más chico: si una partición NTFS no entra pero sus datos usados sí, esa partición usa Method "Archivos": se crea la partición del tamaño que entra, se formatea NTFS y se copia con el motor de Copia (mismos metadatos, enlaces duros, nombres cortos 8.3 con `SetFileShortNameW`). Si los datos no entran: `Plan` lanza error claro.
- Escritura: limpiar e inicializar el Destino con el estilo final vía WMI `MSFT_Disk` (Clear/Initialize: así Windows escribe su código de arranque MBR), `IOCTL_DISK_SET_DRIVE_LAYOUT_EX` con offsets exactos, poner el disco offline, escribir en crudo `\\.\PhysicalDriveN` (`FILE_FLAG_NO_BUFFERING | FILE_FLAG_WRITE_THROUGH`), Verificación de cada bloque, volver a online, extender.
- Clon de sistema: además, asignar letras temporales a la partición Windows y a la EFI/sistema del Destino y correr `bcdboot <W>:\Windows /s <S>: /f UEFI` (GPT) o `/f BIOS` (MBR, partición activa). Quitar letras temporales al terminar.
- Retomar: diario en `%ProgramData%\NebulaDirector\estado\clon-<serieDestino>.tsv` con los rangos ya escritos y verificados (solo vale si el plan es el mismo).
- Confirmación "BORRAR": la hace la App, no el motor.

## App (ventana y consola)
- Pestañas: Copia | Clon. Selectores de Origen/Destino (carpeta o disco en Copia; discos en Clon con modelo, tamaño, letras). En Clon el disco de arranque no aparece como Destino.
- Antes de empezar: Chequeo de salud de ambos discos; si alguno no es `Ok`, mostrar los hallazgos y preguntar si sigue.
- Copia: elegir modo de Conflictos (Preguntar / Automático). Diálogo de Conflicto con Pisar / Saltear / Crear copia (n) + "aplicar a todos".
- Clon: mostrar el `ClonePlan` (particiones, qué crece/achica, conversión, advertencias) y exigir escribir `BORRAR` (en inglés `ERASE`).
- Progreso: barra, bytes, velocidad, tiempo restante, ítem actual, log. Cancelar.
- Al terminar: resumen y botón para abrir el Informe.
- Consola: `NebulaDirector copy <origen> <destino> [--conflicts ask|auto] [--no-snapshot]`, `NebulaDirector clone <discoOrigen> <discoDestino> [--convert mbr|gpt] --confirm BORRAR --confirm-serial <serie del Destino>` (la serie se compara sin distinguir mayúsculas ni espacios en los extremos; si el Destino no tiene serie vale su UniqueId; si falta o no coincide no se borra nada y el error muestra el disco elegido), `NebulaDirector disks`, `NebulaDirector health <disco>`. Código de salida 0 = todo OK, 1 = hubo fallas, 2 = abortado.

## Gestor de discos (decisiones 2026-12)
Nebula Director pasa de "Copia + Clon" a gestor de discos con Salud, ZFS y RAID. Plan completo y fases: `F:\tmp\DiskSavior\plan-gestor.md`.
- Interfaz estilo gestor de particiones: WinForms con tema propio (Segoe UI Variable, glifos de Segoe Fluent Icons/MDL2 de Windows, sin íconos de terceros), tema claro. La lógica de pantalla vive en `App/Estado/` y se prueba sin WinForms.
- Operaciones de disco al momento, sin cola: cada una pide su confirmación y se aplica. Las destructivas piden `BORRAR` (en inglés `ERASE`); en consola `--confirm BORRAR --confirm-serial <serie>`.
- Patrón común: cada módulo tiene `Plan(...)` puro y testeable y `Apply`/`RunAsync` que revalida la Identidad del disco (modelo, serie, UniqueId, tamaño), el offset de la partición y el GUID del volumen justo antes de tocar. Seams: `IProcessRunner` (sale de `DiskTools.Run`; el exe siempre con ruta absoluta, nunca por PATH) e `IStorageApi` (WMI/diskpart).
- Nunca se opera sobre: disco de arranque o de sistema, pagefile, discos dinámicos, miembros de un Espacio de almacenamiento ni de un pool ZFS.
- Contratos nuevos en `Core/Contracts`: `Layout.cs` (DiskView, PartitionView, marcas, espacios sin asignar), `DiskOps.cs` (DiskOpRequest, PartitionRef, DiskOpPlan, IDiskOps), `HealthDetail.cs` (atributos SMART, log NVMe 0x02, IHealthInspector; `IHealthChecker` no cambia), `Surface.cs` (prueba de superficie y chkdsk), `Zfs.cs`, `Raid.cs`, `Conversion.cs`.
- Salud estilo CrystalDiskInfo: atributos SMART ATA por `root\wmi` (`MSStorageDriver_FailurePredictData` + `Thresholds`) y log NVMe 0x02 completo.
- Prueba de superficie: solo lectura de `\.\PhysicalDriveN` sin caché; ante un error se biseca hasta el sector. chkdsk: `/scan`, `/spotfix` o `/f /r`.
- ZFS: OpenZFS for Windows (tag fijo `zfswin-2.4.4p1`), que se instala la primera vez que se elige ZFS (SHA-256 fijo en el código y comparado con el digest de la API, firma Authenticode con firmante fijo, descarga a `ProgramData\NebulaDirector\tmp` con ACL admin/SYSTEM). OpenZFS es CDDL: se descarga, no se redistribuye. Se maneja con `zpool`/`zfs` (ruta del registro de instalación, salida `-Hp`). Las particiones miembro se resuelven por GUID antes de cada comando porque la numeración `HarddiskXPartitionY` cambia al reiniciar (issue #220). Alternativa nativa a elección: Dev Drive / ReFS.
- RAID: pools ZFS (stripe, mirror, raidz1-3), Espacios de almacenamiento (WMI `MSFT_StoragePool`/`CreateVirtualDisk`, Simple/Mirror/Parity, solo discos `CanPool`) y discos dinámicos por diskpart (la edición se lee de `EditionID`; Core = Home, que no los trae). Ceph queda fuera.
- Conversión en el mismo disco (NTFS a ZFS, Dev Drive o ReFS): achicar NTFS, crear B al final, Copia con Verificación (en ZFS además export/import + rehash + scrub, porque el ARC puede contestar la relectura), borrar el NTFS, crear C adelante y, si la validación en VM lo confirmó, `zpool add C` + `zpool remove B`; si no, copiar B a C, borrar B, agrandar C y `zpool online -e`. El Plan rechaza si el uso pasa de ~45 % (solo en el camino de doble copia). Diario `%ProgramData%\NebulaDirector\estado\conversion-<serie>.tsv` para retomar. Nunca sobre disco de sistema, BitLocker ni pagefile.
- Conversión, endurecida tras la revisión (2026-12): (1) el rollback solo corre si A sigue en su offset con su GUID (GPT) o número (MBR) y un largo entre lo achicado y lo original; `K deleteStarted` se anota antes de borrar A y, si al retomar A ya no está, se da por borrada (nunca se revierte, no se vuelve a pedir BORRAR). (2) Después de la Copia, A queda en solo lectura (`diskpart: attributes volume set readonly`, se saca al revertir) y la Verificación guarda una huella del árbol (ruta, tamaño y fecha); antes de borrar se vuelve a calcular y si cambió no se borra. Copia y Verificación leen `\?\Volume{GUID}\` de A, anotado en el diario y comparado con la letra del plan. (3) `TreeVerifier` cuenta como diferencia una carpeta que no puede listar y solo saltea enlaces y junctions (WOF, dedup y nube se verifican como archivos). (4) Retomar es idempotente en ZFS: `zpool status -P` antes de `add` (si ya es hoja, no repite), `remove` (en curso: solo espera; ya no es hoja: hecho) y `scrub` (en curso: solo espera). (5) El disco se ubica por serie/UniqueId, no por número; `IConversion.ListPending()` lista los diarios y la GUI retoma con `OperacionConversion(conversion, informes, plan, preguntar)` aunque A ya no exista. (8) El diario no es de fiar: al leerlo se recalcula la huella con los campos P y debe coincidir con la línea PLAN, `tempOffset`/`frontOffset` y largos tienen que caer dentro de lo que ocupaba A, GPT exige GUID y MBR número y largo, y solo se adopta una partición existente si quedó anotada la intención (`tempCreating`/`frontCreating`) y está sin formato; el pool, la letra y la etiqueta del diario se revalidan. La carpeta del diario sale de una sola función (`ConversionPlanner.JournalDirectory`). (9) `VdevResolver` revalida la identidad del disco antes de cada comando y exige que la partición esté en el disco del plan. (10) Tras `zfs set driveletter` se comprueba la propiedad y que la letra esté montada; si no, export + import y se vuelve a mirar, y si sigue sin cambiar falla claro. (11) El aviso de ZFS dice que los EFS quedan descifrados y que 8.3 y ADS de carpeta no se conservan.
- Pool ZFS persistente: tras reiniciar OpenZFS for Windows no auto-importa (la numeración HarddiskXPartitionY cambia). Al terminar la conversión, `IZfs.PersistAsync` hace `zpool set cachefile= <pool>` (valor por defecto) y anota el pool en `%ProgramData%\NebulaDirector\estado\pools-zfs.txt` (`ZfsKnownPools`); `IZfs.ImportKnownPoolsAsync` importa los conocidos que no estén importados (usa `zpool import` sin argumentos para ver cuáles se pueden y luego `zpool import <pool>`). Nebula Director debe llamarlo al arrancar. Validado en VM (Windows 11 Pro): `cachefile=` vacío lo acepta OpenZFS for Windows, `attributes volume set readonly` funciona con A montada y en uso, Win32_ShadowCopy.Create acepta `\\?\Volume{GUID}\` (la Copia por GUID necesitó corregir MapPath), y tras reiniciar el pool vuelve solo (y, si no, lo importa la app al arrancar). Un Espacio Fixed puede quedar más chico que el pedido (simple sobre 8+12+6 GB: pedí 17 a 20 GB, Windows creó 12 GB): la app avisa.
- `CopyOptions.DestinationProfile` (Auto por defecto, o Ntfs, Zfs, ReFS, Generic): Auto lo detecta del volumen del Destino (GetVolumeInformation: nombre del sistema de archivos y banderas). Lo que ese sistema no soporta (EFS, compresión NTFS, ADS, nombres 8.3) es una nota en el ítem y no un `Failed`. Validado en VM: ZFS soporta ADS de archivo, enlaces duros, junctions, sparse, ACL y owner; NO soporta ADS de carpeta, EFS, 8.3 ni el atributo comprimido. Si con perfil Ntfs el Destino rechaza algo con ERROR_INVALID_FUNCTION/ERROR_NOT_SUPPORTED, es `Failed` de ese ítem y la corrida sigue. La tabla está en `Core/Copy/DestinationProfiles.cs`.
- Consola: un archivo por comando en `App/Consola/Comandos/` y una línea por comando en `RegistroComandos.cs`. Textos por prefijo de clave: `discos.`, `salud.`, `zfs.`, `raid.` buscan primero en `TextosDiscos/Salud/Zfs/Raid.resx` y, si no está, en `Textos.resx`.
- Pruebas de admin: `tests/admin/correr-todo.ps1` y `tests/vm/correr-en-vm.ps1` corren todos los `tests/admin/*.ps1` (infra primero, el resto en orden alfabético); sumar una prueba = sumar un archivo.
