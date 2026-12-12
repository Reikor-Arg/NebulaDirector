# Nebula Director — Unidad de red (diseño)

Estado: borrador de diseño, 2026-12-12, con las decisiones del dueño del mismo día incorporadas. No hay código todavía. Complementa `docs/DISENO.md` (mismas reglas: Identidad del disco revalidada, Verificación real con XxHash128, nada visible en la PC del dueño, todo probado en VMs VMware `nogui`). Los términos nuevos están en la sección 11 y, cuando se apruebe el diseño, pasan a `GLOSSARY.md`.

Lo marcado **[no confirmado]** no lo pude verificar con una fuente o con el código, y se valida en la fase F0 antes de escribir código que dependa de eso. Lo marcado **[visto en el código]** lo leí en el código fuente del proyecto citado (clones en `F:\tmp\NebulaDirector\investigacion-red\`: WinFsp en el tag `v2.2`; Dokany en `master`, commit `1a9f94c` del 2026-12-12, a releer en el tag que se fije).

## 0. Qué es y qué no es

- Varios servidores Windows (10/11 y Server 2016-2025) juntan **todos los discos de todos los servidores en una sola Unidad de red**. Cada servidor la ve como una letra (por defecto `R:`) con carpetas y archivos, y la administra desde Nebula Director (ventana y consola).
- Cada servidor puede tener debajo almacenamiento distinto y mezclado: discos sueltos NTFS, un pool ZFS, Espacios de almacenamiento o RAID dinámico. Se combinan en el mismo clúster.
- Protección por **Réplicas** (por defecto 3, configurable 2-5), al estilo Ceph: si se cae un Nodo o un disco, las copias que faltan se rehacen solas en otros Nodos.
- Compresión (lz4 o zstd) y checksums de extremo a extremo, con **Barrido** periódico y reparación desde las otras Réplicas.
- Enlaces duros y bloqueos de rango de bytes entre servidores **desde la primera versión**.
- Sin Active Directory ni grupo de trabajo: los servidores se unen por IP y una Ficha del clúster.
- Dos modos según la cantidad de servidores:
  - **3 o más**: consenso Raft con mayoría. Nunca hay dos versiones de la verdad.
  - **2 servidores (Espejo de dos servidores)**: sin testigo. Si se corta la red, cada uno sigue solo; al reconectar, el administrador elige qué servidor tiene la versión correcta y lo del otro va a una carpeta de conflictos (sección 6).
- 100 % Windows, sin Linux. .NET 10, GPL v3, el mismo `NebulaDirector.exe`.
- **No es** un respaldo: borrar o pisar un archivo se replica al instante en todas las Réplicas.
- **No es** un disco de arranque, ni lugar para `pagefile.sys`, ni admite Instantáneas VSS de `R:`.
- **No tiene** symlinks ni junctions (límite del driver elegido, 2.1).

Honestidad desde el arranque: es, por lejos, lo más grande y lo más riesgoso del proyecto. Ceph tardó años con un equipo grande. Lo que puede perder datos si se hace mal es el Emparejamiento y la Reconstrucción (3.9), y en el Espejo de dos servidores la resolución de una División (6). Ahí van la mayoría de las pruebas.

## 1. Arquitectura

### 1.1 Roles

| Rol | Qué hace | Dónde corre | Cuántos |
|---|---|---|---|
| **Monitor** | Consenso Raft: guarda el **Mapa del clúster** (Nodos, Almacenes, pesos, estados, Tabla de colocación, Época) y los **metadatos** de archivos y carpetas. El líder Raft es también el servidor de metadatos, de Concesiones y de bloqueos de rango. | Servicio `NebulaDirectorRed` | 3 (por defecto) o 5 (desde 5 Nodos). En el Espejo de dos servidores no hay Monitores Raft (sección 6). |
| **Almacén** | Guarda los Objetos de un volumen local (pool ZFS, disco suelto, Espacio de almacenamiento, RAID dinámico). Atiende escrituras y lecturas, hace Barrido y Reconstrucción. | Componente dentro de `NebulaDirectorRed`, uno por volumen local | 0 a N por Nodo (con el armado recomendado, 1: el pool ZFS) |
| **Montaje** | Cliente: presenta la Unidad de red como `R:` (Dokany), parte los archivos en Objetos, comprime, calcula checksums, pide metadatos, Concesiones y bloqueos. | Servicio `NebulaDirectorMontaje` | 1 por Nodo que quiera ver la letra |

Decisiones:
- **Metadatos dentro del grupo Raft de los Monitores** (un solo grupo en F1-F4). Hace atómicos el renombrado entre carpetas, los enlaces duros y los cambios de mapa, y evita un servidor de metadatos aparte. Costo: el líder es el cuello de botella de las operaciones de nombres. Alcanza para decenas de Nodos y decenas de millones de archivos; partirlo por subárbol queda para F5. Descartado: MDS separado con partición dinámica de subárboles como CephFS (demasiado complejo para la primera versión).
- **Un proceso por Nodo con todos sus Almacenes adentro**, no un proceso por disco como los OSD de Ceph. Si el proceso se cae, se caen todos los Almacenes del Nodo, que es lo mismo que la caída del Nodo, y eso el diseño ya lo tolera (el Dominio de falla es el servidor). Un disco que da errores de E/S se marca caído solo él. Descartado: proceso por disco (más aislamiento, el doble de piezas).
- **Montaje en un servicio aparte que no escucha en la red** (7.3): el código que parsea tráfico de red corre con cuenta virtual de mínimo privilegio, y el que monta la letra global corre como LocalSystem pero solo habla por un named pipe local con ACL.
- Un Nodo sin Almacenes es válido: es un servidor que solo ve `R:` (cliente puro).

### 1.2 Qué corre en cada servidor

```
NebulaDirector.exe servicio-red      -> servicio "NebulaDirectorRed"     (NT SERVICE\NebulaDirectorRed, inicio automático)
                                    Monitor (si le toca) + Almacenes + puerto TCP del clúster
NebulaDirector.exe servicio-montaje  -> servicio "NebulaDirectorMontaje" (LocalSystem, inicio automático, depende de NebulaDirectorRed y del driver de Dokany)
                                    monta R: con Dokany; habla solo con NebulaDirectorRed por \\.\pipe\NebulaDirectorRed (ACL: SYSTEM)
```
- Mismo exe que hoy (subcomandos ocultos `servicio-*`), instalado por `NebulaDirector red instalar` en `%ProgramFiles%\NebulaDirector\` junto con la DLL de Dokany parcheada (2.1).
- Estado local en `%ProgramData%\NebulaDirector\red\` (carpeta creada con `SecureDir`, ACL admin + SYSTEM + la cuenta del servicio): WAL de Raft, base de metadatos, claves, configuración.
- Datos de cada Almacén en `<volumen>\NebulaDirectorRed\` (ACL: SYSTEM + `NT SERVICE\NebulaDirectorRed`, sin herencia).
- Riesgo: el exe single-file crece con ASP.NET Core (Kestrel) y SQLite **[no confirmado cuánto; se mide en F0]**. Si pasa de ~200 MB se separa un `NebulaDirectorRed.exe`.

### 1.3 Comunicación

- **Un puerto TCP: 47100** (configurable al crear el clúster; no lo verifiqué contra el registro de IANA). Kestrel con HTTP/2 y **TLS 1.3 con autenticación mutua**. Por ese puerto van:
  - Raft de DotNext (transporte HTTP sobre ASP.NET Core).
  - gRPC (`Grpc.AspNetCore`, Apache 2.0) para control, metadatos, Concesiones, bloqueos y datos. Mensajes de hasta 16 MiB; los Objetos viajan en trozos de 1 MiB por streaming.
- Descartado: protocolo binario propio sobre `SslStream` (multiplexado, control de flujo y versionado a mano; se reconsidera en F5 si gRPC es el cuello de botella medido). Descartado: un puerto distinto para datos.
- El cliente sube el dato una sola vez al **Primario** del Grupo de colocación, y el Primario lo reparte a las demás Réplicas (como Ceph). Descartado: que el cliente mande a todas las Réplicas.
- Latencia: diseñado para LAN (RTT < 1 ms). "Mismo país" (RTT 5-20 ms) funciona pero cada creación de archivo cuesta un viaje al líder más un fsync en la mayoría, y cada escritura espera a la Réplica más lejana: copiar 100.000 archivos chicos con 15 ms de RTT tarda del orden de una hora. Los timeouts de Raft se ajustan al RTT medido (elección = 10 × RTT p99, mínimo 1 s).

### 1.4 Alta de Nodos: IP + Ficha, sin dominio

- No hace falta Active Directory ni que los servidores estén en el mismo grupo de trabajo. Como Ceph: cada servidor se une con la IP de un Nodo existente y una Ficha del clúster.
- **Crear clúster**: el primer Nodo genera una **CA del clúster** (ECDSA P-256, 10 años) y un `ClusterId` (GUID). La clave privada de la CA vive en los Monitores, protegida con DPAPI de máquina y ACL del servicio, y se replica cifrada dentro del estado Raft. Cada Nodo tiene su propio certificado (2 años, renovación automática a los 18 meses) con `NodeId` y `ClusterId` en el SAN URI (`dsred://<ClusterId>/<NodeId>`).
- **Validación**: solo se acepta un certificado encadenado a la CA del clúster (se ignora el almacén de certificados de Windows), con el `ClusterId` correcto y un `NodeId` que no esté en la **lista de revocados**. Descartado: Kerberos/AD (no hay dominio) y clave compartida simple (no permite revocar un Nodo).
- **Unir un Nodo** (Ficha de ingreso):
  1. En un Nodo existente: `NebulaDirector red ficha --validez 1h` (o el Asistente) genera una ficha: `ClusterId`, huella SHA-256 del certificado de la CA, IP:puerto de los Monitores y un secreto de 256 bits. Solo se guarda su hash, de un solo uso, con vencimiento.
  2. En el Nodo nuevo: `NebulaDirector red unir <ficha>` (o `--ip <IP> --ficha <ficha>` si la IP cambió). Genera su par de claves local, se conecta comprobando que la CA coincida con la huella de la ficha, manda un CSR y una prueba HMAC del secreto. El líder valida, consume la ficha y firma el certificado.
  3. La ficha es un secreto: se muestra una vez y no se guarda en ningún Informe ni log.
- El endpoint de alta es lo único que acepta conexiones sin certificado de cliente; limita intentos por IP y solo acepta CSR con prueba HMAC válida.

## 2. Cómo ve Windows la Unidad de red

### 2.1 Driver de sistema de archivos: Dokany con la DLL de modo usuario parcheada (decisión)

El dueño pidió enlaces duros y bloqueos de rango entre servidores desde la primera versión. Revisé el código de los dos drivers en modo usuario:

| | WinFsp (tag v2.2) | Dokany (master 2026-12-12) |
|---|---|---|
| Enlaces duros | **No.** El driver responde `STATUS_NOT_SUPPORTED` a `FileLinkInformation` sin pasarlo al proceso (`src/sys/fileinfo.c`: `case FileLinkInformation: Result = STATUS_NOT_SUPPORTED; /* no hard link support */`), y `NumberOfLinks` está fijo en 1. **[visto en el código]** | **Posible sin tocar el driver.** El driver no trata `FileLinkInformation` aparte: cae en el caso general y lo manda al proceso con el buffer completo (`sys/fileinfo.c`); la DLL de modo usuario lo descarta con `STATUS_INVALID_PARAMETER` (`dokan/setfile.c`, `default`). `DOKAN_FILE_INFORMATION` ya informa la cantidad de enlaces. **[visto en el código]** |
| Bloqueos de rango (`LockFileEx`) | **Solo locales.** `src/sys/lockctl.c` los resuelve en el kernel ("let the FSRTL package handle this one!") y no los manda al proceso, aunque el tipo `LockControl` existe en la lista de transacciones. **[visto en el código]** | **Sí, con opción oficial.** `DOKAN_OPTION_FILELOCK_USER_MODE` manda `IRP_MJ_LOCK_CONTROL` al proceso (callbacks `LockFile`/`UnlockFile`). Pero la DLL no le pasa al callback si es exclusivo o compartido, si debe fallar enseguida, ni la clave, e ignora `UNLOCK_ALL`; el driver sí manda esos datos (`EventContext->Flags = IrpSp->Flags`, `MinorFunction`). **[visto en el código]** |
| Symlinks y junctions | Sí | **No**: `FSCTL_GET_REPARSE_POINT` responde `STATUS_NOT_A_REPARSE_POINT` (`sys/fscontrol.c`). **[visto en el código]** |
| ACL, ADS | Sí (ADS sin renombrar flujos) | Sí (`GetFileSecurity`/`SetFileSecurity`, `FindStreams`) |
| Largo de ruta | 1024 caracteres por transacción en varias operaciones (`FSP_FSCTL_TRANSACT_PATH_SIZEMAX = 1024 * sizeof(WCHAR)`) **[visto en el código]** | Hasta 32.767 caracteres según `dokan.h` **[visto en el código; probar en F0]** |
| Caché por archivo | `DisableCache` por apertura | Lecturas y escrituras van al proceso; el Fast I/O está apagado (`DokanFastIoCheckIfPossible` devuelve `FALSE`) salvo E/S de paginación de archivos mapeados **[visto en el código; comportamiento real a medir en F0]** |
| Licencia | GPLv3 + excepción FLOSS | Driver y biblioteca LGPL, herramientas MIT; DokanNet MIT |
| Versión | WinFsp 2026 (v2.2), 19-nov | v2.3.1.1000, 28-sep; 3.0 en desarrollo con cambio de API/ABI |
| Estabilidad | Muy madura | Historial de pantallazos azules corregidos (v2.1.0: "Few (rare) BSOD fixed"); CI con Driver Verifier y pruebas de conformidad NTFS |

**Decisión: Dokany**, porque es el único de los dos que permite enlaces duros y bloqueos de rango distribuidos **sin un driver de kernel propio**. Se paga con no tener symlinks ni junctions.

Cómo:
- Se instala el **driver oficial firmado** de Dokany de un release fijo (MSI descargado, SHA-256 fijado en el código, firma Authenticode con firmante fijo, `msiexec /qn`), igual que OpenZFS.
- Se usa una **DLL de modo usuario propia** compilada desde el mismo tag (LGPL: se publica el código del parche en el repo, en `third_party/dokany/`, con su licencia). Se carga con ruta absoluta desde `%ProgramFiles%\NebulaDirector\` (nombre `dokan2-nebuladirector.dll`), nunca por PATH. Al arrancar se compara la versión del driver con la de la DLL; si no coinciden, no monta.
- Parche P1: `FileLinkInformation` / `FileLinkInformationEx` → callback nuevo `SetFileLink(nombre, nombreNuevo, reemplazar)`.
- Parche P2: `LockFile` recibe exclusivo/compartido, fallar-enseguida, clave y proceso; `UNLOCK_ALL` y `UNLOCK_ALL_BY_KEY` se pasan al proceso.
- Los dos parches se proponen al proyecto Dokany. Si los aceptan, se vuelve a la DLL oficial.
- Enlace .NET propio y chico (P/Invoke sobre la DLL), no DokanNet: hay que agregar los callbacks nuevos.

Riesgos y descartes:
- **Firma en Windows Server**: Microsoft dice que la firma por attestation solo vale en Windows de escritorio y que Server 2016 en adelante solo carga drivers firmados que pasaron las pruebas HLK. Si el driver oficial de Dokany (o el de WinFsp) es de attestation, **podría no cargar en Server 2016-2025 con Secure Boot**. **[no confirmado; es la primera prueba de F0 en las VMs de Server 2016 y 2025]**. Si falla, se replantea todo el punto 2.
- Descartado: WinFsp. No pasa enlaces ni bloqueos al proceso; agregarlos es cambiar su driver de kernel.
- Descartado: driver de kernel propio o fork de WinFsp. Hace falta certificado EV y, para Server, la certificación HLK de Microsoft. Además, un error es una pantalla azul en todos los servidores.
- Descartado: SMB propio. El puerto 445 ya lo usa el servicio Servidor de Windows; el puerto alternativo del cliente SMB solo existe en Windows 11 24H2 / Server 2025 **[no confirmado]**.
- Descartado: ProjFS. Proyecta un árbol, pero las escrituras quedan en el NTFS local.
- Dokany 3.0 cambia la API: se fija la línea 2.3.x y la migración a 3.0 es una tarea de F5 (o antes si los parches entran ahí).

### 2.2 Semántica de archivos en `R:`

| Función | En `R:` | Detalle |
|---|---|---|
| ACL de Windows | Sí | Guardadas con **principales del clúster por nombre**, no por SID (7.2). El chequeo de acceso lo hace el Montaje con `AccessCheck` y el token de quien abre (Dokany lo deja a cargo del sistema de archivos). |
| ADS | Sí | |
| **Enlaces duros** | **Sí** (parche P1) | Modelo inodo + entradas de carpeta en los metadatos Raft (4.3). `nNumberOfLinks` e `IndexNumber` reales, iguales en todos los Nodos: la Copia de Nebula Director y robocopy los detectan. `FindFirstFileNameW` (listar los nombres de un archivo) **[no confirmado que Dokany lo pase; F0]**. |
| **Bloqueos de rango** | **Sí, entre servidores** (parche P2) | 2.4. |
| Modos de compartir | Sí, entre servidores | 2.3. |
| Symlinks y junctions | **No** | Límite de Dokany. pnpm usa junctions en Windows: en `R:` hay que usar `node-linker=hoisted` **[no probado]**. La Copia hacia `R:` informa cada symlink o junction como no soportado (perfil `Red`). |
| Nombres cortos 8.3 | No | Dokany no tiene callback para eso **[no confirmado]**. |
| Mayúsculas | Insensible y conservadora, como NTFS | Comparación con una tabla de mayúsculas fija guardada en el Mapa. |
| Nombres largos | Componente de 255; ruta hasta 32.767 | Prueba en F0 con una ruta de 32.000 caracteres y con `D:\Claude` (17.267 rutas de 250+). |
| Compresión NTFS, EFS, cuotas, VSS | No | Perfil `Red` de la Copia. Una Copia desde `R:` va con `--no-snapshot`. |
| Fechas | Creación, modificación, cambio | Último acceso no se actualiza. |
| Espacio libre informado | Espacio útil restante (3.4) | El Explorador muestra lo que realmente entra con las Réplicas. |

### 2.3 Acceso simultáneo desde varios servidores

Modelo: **metadatos linealizables** y **datos coherentes por Concesión** (como las capacidades de CephFS o los oplocks de SMB).

- Operaciones de nombres (crear, borrar, renombrar, enlazar, cambiar atributos o ACL): pasan por Raft.
- Datos: el líder da por archivo (por inodo, así vale para todos sus enlaces) una **Concesión**:
  - *Lectura compartida*: varios Nodos pueden cachear lecturas.
  - *Exclusiva*: un solo Nodo tiene el archivo abierto; cachea lecturas, junta escrituras y maneja sus bloqueos de rango localmente.
  - Cuando un segundo Nodo abre para escribir un archivo abierto en otro, el líder **revoca** las Concesiones: los Nodos vacían su caché sucia y desde ahí todos trabajan ese archivo **sin caché**. Lento pero correcto.
  - Las Concesiones viven en memoria del líder con vencimiento (30 s, renovadas por latido). Un líder nuevo abre un **período de gracia** (2.4) antes de dar Concesiones que choquen.
- **Modos de compartir** (`FILE_SHARE_*`): la apertura se registra en el líder; si choca con una de otro Nodo, `STATUS_SHARING_VIOLATION`.
- `FlushFileBuffers` en `R:`: vacía la caché del Nodo y espera la confirmación de todas las Réplicas (3.5).
- Tamaño de archivo: con Concesión exclusiva se actualiza al flush o al cierre; sin caché, cada escritura que agranda el archivo confirma el tamaño en Raft.
- **Expulsión**: si un Nodo pierde su Concesión de sesión (no renueva en 30 s), el líder lo marca expulsado en el Mapa (Época nueva). Los Primarios rechazan escrituras de un Nodo expulsado; el Nodo, al volver, abre sesión nueva y sus manejadores viejos dan error a las aplicaciones. Así un Nodo cortado no puede escribir bajo un bloqueo que ya perdió.

### 2.4 Bloqueos de rango distribuidos

- **Tabla de bloqueos** por inodo en memoria del líder: `(rango, exclusivo/compartido, dueño = Nodo + manejador + proceso + clave)`. No va al log de Raft (sería una entrada por cada `LockFileEx`).
- **Camino rápido**: si el archivo está abierto en un solo Nodo (Concesión exclusiva), los bloqueos se resuelven en ese Nodo sin red. Si otro Nodo abre el archivo, el líder revoca la Concesión y el Nodo le entrega su tabla de bloqueos antes de que el otro pueda abrir.
- **Camino compartido**: `LockFileEx` → el Montaje pide al líder → concede, rechaza (`STATUS_LOCK_NOT_GRANTED` si se pidió fallar enseguida) o encola. Al liberar, el líder avisa al siguiente de la cola.
- **Espera bloqueante**: el callback de Dokany retiene un hilo mientras espera. Se usa un pool de hilos grande (64) y la espera se hace contra un aviso del líder, no por sondeo. Riesgo de quedarse sin hilos con muchas esperas a la vez **[no confirmado si Dokany 2.x permite completar el pedido de forma asíncrona; F0]**.
- **Obligatoriedad** (Windows trata los bloqueos de rango como obligatorios): el Montaje revisa la tabla en cada `ReadFile`/`WriteFile` y responde `STATUS_FILE_LOCK_CONFLICT` si otro dueño tiene el rango. Los Nodos con el archivo abierto reciben del líder los cambios de la tabla de ese archivo. La E/S de archivos mapeados en memoria no respeta bloqueos, igual que en NTFS.
- **Coherencia de datos**: con un bloqueo de otro Nodo activo, el archivo está sin caché. Antes de liberar un bloqueo se confirman las escrituras pendientes. Así el patrón "bloquear, leer, escribir, liberar" de Access, SQLite o un `.pst` ve siempre lo último.
- **Liberación**: al cerrar el manejador (Cleanup), al terminar el proceso (`UNLOCK_ALL`), o por **Expulsión** del Nodo (vencida su Concesión de sesión).
- **Cambio de líder**: el líder nuevo abre un **período de gracia** de 45 s (más que el vencimiento de las Concesiones): solo acepta que los Nodos vuelvan a declarar los bloqueos y Concesiones que ya tenían (como el período de gracia de NFSv4); después concede nuevos.
- Rendimiento: un bloqueo compartido entre Nodos cuesta un viaje al líder (≈ 0,3-1 ms en LAN). Una base Access con muchos bloqueos desde dos servidores va a andar, pero lenta.

### 2.5 Cachés y límites de Windows

- Caché de datos del Montaje: en memoria (por defecto 1 GiB, LRU), solo para archivos con Concesión. Nada en disco local en F1.
- Antivirus: Defender escanea al abrir en cada Nodo, y eso es leer por la red. El Asistente recomienda excluir `<volumen>\NebulaDirectorRed\` de cada Almacén y dejar el escaneo de `R:`.
- `R:` no puede ser disco de arranque, no admite `pagefile.sys`, ni se clona con el Clon de Nebula Director.

### 2.6 Qué consistencia NO da

- No hay atomicidad de escrituras grandes: un `WriteFile` de 100 MB que se corta a la mitad deja la mitad, como en NTFS.
- Lecturas con Concesión de lectura en un Nodo pausado (VM suspendida) pueden ver datos viejos al volver si el reloj monótono del invitado no avanzó durante la pausa (4.4).
- En el Espejo de dos servidores, durante una División cada servidor ve solo sus propios cambios (sección 6).

## 3. Datos

### 3.1 Objetos y Tramos

- Cada archivo (cada inodo) se parte en **Objetos** de 4 MiB por posición: `Objeto = (inodo, índice)`. No es direccionado por contenido: permite sobrescribir en el lugar sin recolectar bloques compartidos. Descartado: direccionamiento por contenido con deduplicación (queda para una versión con Instantáneas).
- Cada Objeto se divide en **Tramos** de 64 KiB: unidad de compresión, de checksum y de escritura en el Almacén. Una escritura de 4 KiB reescribe su Tramo de 64 KiB. Descartado: Tramos de 4 KiB (compresión pobre, índice 16 veces más grande) y de 1 MiB (amplificación de escritura de 256 veces).
- Archivos chicos: un archivo de 1 KiB ocupa un Tramo de 1 KiB (más compresión).

### 3.2 Colocación ponderada por capacidad, Dominio de falla = servidor (decisión del dueño)

- Objeto → **Grupo de colocación (GC)**: `gc = XxHash64(inodo, índice) mod gc_num`, con `gc_num` potencia de 2 (≈ 100 GC por Almacén × cantidad de Almacenes / R). Los GC se pueden partir al crecer (F5).
- GC → Almacenes: **Tabla de colocación explícita** en el Mapa del clúster (unas pocas miles de filas: `gc → [primario, réplica 2, réplica 3]`), versionada por Época. Todos los Nodos la tienen; buscar un Objeto es local.
- **Regla fija: nunca dos Réplicas de un GC en el mismo servidor.** Dentro del servidor, la Réplica va al Almacén con más espacio libre ponderado (probabilidad proporcional al libre, entre los que no pasaron el umbral de llenado). Con el armado recomendado (un pool ZFS por servidor) hay un solo Almacén y esta elección no aplica.
- La tabla la calcula el **Balanceador** del líder, de forma determinística:
  1. Cupo de cada servidor: `cupo_i = min(C_i, U) / (R · U)` de los GC (U de 3.4). Un servidor enorme no recibe más de una Réplica de cada cosa y uno chico no se desborda.
  2. Orden de preferencia por GC: rendezvous hashing con pesos (`puntaje = -peso / ln(h)`, `h = hash(gc, nodo)` en (0,1)): cambiar un servidor mueve solo los GC que le tocaban.
  3. Asignación siguiendo la preferencia sin pasar cupos; corrección que mueve la menor cantidad de GC hasta que ningún servidor quede a más de ±2 % de su cupo.
  4. Cada tabla nueva es una entrada Raft con Época nueva; solo se mueven los GC que cambiaron.
- Por qué tabla explícita y no CRUSH puro: el balance es exacto (CRUSH con pesos desparejos reparte mal: la documentación de Ceph cuenta racks chicos que reciben ~30 % más de lo que les toca y lo corrige con "weight sets" y el módulo balancer), se prueba con propiedades y se controla cuánto se mueve. Descartado: anillo de hash consistente (peor balance) y CRUSH con jerarquía de racks (un solo nivel alcanza).
- **Opción para clústeres chicos: Dominio de falla = disco.** Permite dos Réplicas en el mismo servidor, en discos (Almacenes) distintos. **Menos seguro**: si se cae ese servidor, se pueden perder todas las Réplicas de muchos GC. El Asistente lo muestra en rojo, pide escribir `ENTIENDO` y el estado queda en Advertencia permanente. Se pasa a dominio = servidor cuando haya Nodos suficientes (se reacomoda solo). Con un pool ZFS por servidor no tiene sentido (hay un solo Almacén por servidor).

### 3.3 Almacenes y backends locales

- Unidad de almacenamiento del Nodo: **un Almacén por volumen local**, porque Windows ya abstrae lo que hay debajo. Se declara:
  - Ruta: `\\?\Volume{GUID}\NebulaDirectorRed\` (o el dataset ZFS montado). El GUID se revalida al arrancar, igual que la Identidad del disco; si cambió, el Almacén no arranca y avisa.
  - **Capacidad declarada**: por defecto el 95 % del volumen si está dedicado; si se comparte con otros datos, el cupo que elija el usuario. Peso del Almacén = capacidad declarada en TiB; peso del servidor = suma.
  - Backend detectado con los módulos que ya existen (`Disks`, `Raid`, `Zfs`): `ZFS <layout>`, `NTFS suelto`, `Espacio <Simple|Espejo|Paridad>`, `Dinámico <...>`, `ReFS`, y si tiene redundancia local.
- La redundancia local no reduce las Réplicas de red ni cambia la colocación: si se cae el servidor, se cae con su RAID. Lo que hace es arreglar un disco roto **sin tráfico de red**.
- Se mezclan en el mismo clúster: un servidor con ZFS raidz1 y otro con discos sueltos funcionan juntos; cada uno pesa lo que entra en sus Almacenes.

#### 3.3.1 Armado recomendado por defecto (decisión del dueño)

**En cada servidor un pool ZFS raidz1 (con sus checksums) como único Almacén, y 3 Réplicas por red.**
- Un disco roto lo arregla ZFS dentro del servidor (resilver), sin tráfico de red y sin que el clúster se entere más que por una alerta.
- Aguanta **2 servidores caídos a la vez** sin perder nada. La prioridad del dueño es tolerar servidores caídos.
- Requiere 3 o más discos por servidor para raidz1 (con menos, el Asistente propone mirror).
- **Alternativa nativa** (sin instalar OpenZFS): **Espacio de almacenamiento con Paridad** en cada servidor. Sin checksums locales (los nuestros cubren la detección y la reparación sale de otra Réplica), y la Paridad de Espacios escribe lento **[no medido]**.

Ejemplo pedido: **10 servidores × 4 discos de 1 TB** (40 TB brutos).

| Armado | Útil (sin compresión) | Con lz4 ~1,5× (depende de los datos; fotos y video ~1×) | Disco roto | Tolera a la vez |
|---|---|---|---|---|
| Discos sueltos, un Almacén por disco, R=3 | 40/3 ≈ **13,3 TB** | ≈ 20 TB | Reconstrucción por red (≈ 1 TB repartido entre muchos) | 2 fallas cualesquiera (discos o servidores) |
| **raidz1 local (3 TB por servidor) + R=3** (recomendado) | 30/3 = **10 TB** | ≈ **15 TB** | Lo arregla ZFS en el servidor, sin red | 2 servidores + 1 disco en cada uno de los demás |
| raidz1 local + R=2 | 30/2 = **15 TB** | ≈ 22,5 TB | Sin red | 1 servidor + 1 disco en cada uno de los demás |
| Paridad de Espacios + R=3 (alternativa nativa) | ≈ 10 TB | ≈ 15 TB | Lo arregla Windows en el servidor | Igual que raidz1 + R=3 |

El recomendado da 25 % menos útil que los discos sueltos, a cambio de que los discos rotos (lo más común) no generen tráfico ni ventanas de riesgo en la red, y de aguantar además un disco roto por servidor. El Asistente muestra esta tabla con los números del clúster real y deja elegir.

#### 3.3.2 Compresión y checksums sin trabajo doble (decisión del dueño)

- **Compresión configurable. Por defecto la hace la capa de red una sola vez**: el Montaje comprime, así viaja (ahorra ancho de banda en los dos sentidos) y así se guarda. El Almacén nunca recomprime ni descomprime. El dataset ZFS del Almacén va con `compression=off` (si Nebula Director crea el dataset; si ya existe, lo propone y avisa) y `recordsize=1M`.
- **Opción "compresión en ZFS"**: la capa de red no comprime (ni en la red ni al guardar) y el dataset va con `compression=lz4`. Sirve si la red sobra y se prefiere que la CPU de compresión la gaste el servidor que guarda. Solo se ofrece si todos los Almacenes son ZFS.
- **El checksum de extremo a extremo se calcula siempre**, aunque el backend sea ZFS: cubre la red, la RAM del camino y nuestros propios errores, que ZFS no ve. Cuesta poco (XxHash128).
- Doble checksum por Tramo (32 bytes): `h_dato = XxHash128(dato sin comprimir)` (lo verifica el Montaje después de descomprimir; detecta también un error del compresor) y `h_guardado = XxHash128(bytes guardados)` (el Barrido verifica sin descomprimir).
- Barrido según backend: con ZFS redundante, `zpool scrub` mensual programado por Nebula Director (lee `zpool status` para las alertas) y nuestro Barrido profundo mensual; sin redundancia local, nuestro Barrido profundo semanal. El ligero (sin leer datos), diario en todos.
- ReFS con integrity streams: se desactivan en `NebulaDirectorRed\` (duplican escrituras sin aportar).
- XxHash128 alcanza porque los Nodos son de confianza (TLS mutuo) y nada se direcciona por hash. Descartado: SHA-256 (varias veces más lento sin beneficio acá) y CRC32C (poca detección para petabytes leídos).

### 3.4 Espacio útil: fórmula y ejemplos

Con R Réplicas en servidores distintos, ningún servidor puede guardar más de una copia de cada dato. Si `C_i` es la capacidad del servidor i (suma de sus Almacenes, ya descontada la redundancia local), el máximo de datos U que entra es:

> **U = máximo valor tal que Σᵢ min(Cᵢ, U) ≥ R · U**

- Si ningún servidor pasa de U, queda `U = Σ C / R`.
- Si un servidor es más grande que U, lo que sobra es **Capacidad desaprovechada** = `Σ C − R · U`.
- **Útil con autorreparación** (U₋₁): la misma fórmula sacando el servidor más grande. Es lo que puede estar ocupado para que, si se cae ese servidor, las Réplicas que faltan entren en los demás. Con exactamente R servidores no hay autorreparación: queda Degradado hasta que vuelva o se reemplace.
- **Uso recomendado** = `min(0,85 · U ; 0,95 · U₋₁)`.
- Con compresión, U se cuenta en datos guardados; lo que entra en datos del usuario es U × la relación de compresión real (se muestra la medida, no una supuesta).

Ejemplos (TB, sin compresión):

| Clúster | R | Bruto | U (útil) | Desaprovechado | "Limitado al menor" | U₋₁ (se cae el más grande) | Uso recomendado |
|---|---|---|---|---|---|---|---|
| 3 × (4 discos × 1 TB) | 3 | 12 | 4 | 0 | 4 | sin autorreparación (quedan 2 < 3) | 3,4 |
| 3 × (1 disco × 4 TB) | 3 | 12 | 4 | 0 | 4 | sin autorreparación | 3,4 |
| 4 + 4 + 1 | 3 | 9 | **1** | **6** | 1 | sin autorreparación | 0,85 |
| 4 + 4 + 4 + 1 | 3 | 13 | **4,33** | 0 | 1,33 | 1 (quedan 4+4+1) | **0,95** |
| 1 + 4 × 4 | 3 | 17 | 5,67 | 0 | 1,67 | 4,33 | 4,11 |
| 5 × 4 (el de 1 TB reemplazado) | 3 | 20 | 6,67 | 0 | 6,67 | 5,33 | 5,07 |
| 9 × 4 + 1 | 3 | 37 | **12,33** | 0 | 3,33 | 11 (quedan 8×4+1) | 10,45 |
| 10 × 4 | 3 | 40 | **13,33** | 0 | 13,33 | 12 | 11,33 |
| 10 × raidz1 de 4 × 1 TB (3 TB c/u) | 3 | 30 | 10 | 0 | 10 | 9 | 8,5 |
| 1 + 1 + 10 | 3 | 12 | 1 | 9 | 1 | sin autorreparación | 0,85 |
| 2 servidores: 4 + 4 | 2 | 8 | 4 | 0 | 4 | sin autorreparación | 3,4 |
| 2 servidores: 2 + 4 | 2 | 6 | 2 | 2 | 2 | sin autorreparación | 1,7 |

Lectura:
- **3×(4×1 TB) frente a 3×(1×4 TB)**: mismo útil. En el primero, con discos sueltos, si se rompe un disco sus Réplicas se rehacen en los otros discos del mismo servidor sin esperar un reemplazo, y 4 discos dan unas 4 veces más operaciones por segundo. En el segundo, perder el disco es perder el servidor entero.
- **4+4+4+1**: 4,33 TB útiles, pero si se cae uno de 4 TB solo entra 1 TB con 3 Réplicas. El uso recomendado da 0,95 TB y la ventana lo explica.
- **Ponderada frente a "limitado al menor"**: la ponderada nunca da menos y da mucho más con servidores desparejos (1 + 4×4: 5,67 contra 1,67). Un servidor grande recibe más carga, proporcional a su peso (se compensa con afinidad primaria en F5).

**La ventana y la consola muestran este cálculo (útil, desaprovechado, útil con autorreparación, uso recomendado, fallas que tolera) antes de crear el clúster y antes de cada cambio**, con el antes y el después. Si el cambio deja datos sin lugar (uso actual > U nuevo), no se permite.

### 3.5 Escritura (3 o más servidores)

1. El Montaje parte la escritura en Tramos, comprime (si la compresión es de la capa de red; si no ahorra al menos 1/8 guarda sin comprimir con una marca), calcula `h_dato` y `h_guardado`.
2. Busca el GC en su Tabla de colocación y manda al Primario con su Época, su sesión y un id de operación (reintentos idempotentes).
3. El Primario rechaza si la Época no coincide o la sesión está expulsada, verifica `h_guardado`, asigna la **versión** siguiente del GC, la escribe en su diario y la reenvía en paralelo a las Réplicas del **Conjunto activo**.
4. Cada Réplica verifica `h_guardado`, rechaza Épocas viejas, agrega al diario y hace `FlushFileBuffers` (agrupado: un flush para muchas operaciones).
5. **Se considera escrito** cuando **todas** las Réplicas del Conjunto activo confirmaron en disco, y el Conjunto activo tiene al menos **Mínimo de réplicas** (por defecto `R − 1`, nunca menos de 2).
6. Si el Conjunto activo tiene menos que el mínimo, el GC queda **inactivo**: las escrituras esperan (no se pierden ni se confirman) y, pasados 60 s, Windows recibe `STATUS_IO_TIMEOUT`.
7. El Primario anota hasta qué versión confirmaron todas y lo manda en el siguiente mensaje: las Réplicas liberan las versiones viejas de esos Tramos.

Aviso: un SSD de consumo sin protección contra cortes (PLP) puede mentir sobre el flush. Con R=3 en servidores distintos el riesgo es un corte en los 3 a la vez; el Asistente pregunta si comparten UPS o fase y lo muestra como advertencia.

### 3.6 Formato del Almacén (log estructurado)

- Los Tramos se agregan a **Segmentos** de 256 MiB preasignados en `NebulaDirectorRed\seg\`. Cada registro: cabecera (GC, inodo, índice de Objeto y de Tramo, versión, Época, largos, algoritmo), datos, `h_dato`, `h_guardado` y checksum de la cabecera. Un registro a medio escribir se detecta por checksum y se descarta.
- **Índice** por Almacén en SQLite (modo WAL; `Microsoft.Data.Sqlite` MIT, SQLite dominio público): `(GC, inodo, objeto) → lista de (Tramo, segmento, offset, largo, versión, hashes)`, actualizado en la misma tanda que el flush. Si se pierde, se reconstruye leyendo los Segmentos.
- **Recolector**: compacta Segmentos con más de 40 % de registros viejos, copiando los vivos (con Verificación de `h_guardado`) y borrando el viejo. Por eso el umbral de lleno deja un 5 % de reserva.
- Por qué log estructurado: escrituras atómicas (agregar + flush), compresión de tamaño variable sin problema, checksums pegados al dato, y funciona igual sobre ZFS, NTFS, Espacios o Dinámico. Costo: el Recolector y, sobre ZFS, copia-sobre-escritura encima de copia-sobre-escritura (se mide en F3). Descartado: un archivo por Objeto (millones de archivos, escritura parcial no atómica), RocksDB (dependencia nativa), FASTER (menos probado para esto).

### 3.7 Lectura

- El Montaje pide al Primario del GC. Recibe los Tramos comprimidos, descomprime, verifica `h_dato`.
- Si no coincide: reintenta en otra Réplica, avisa al Primario (que dispara la **Reparación**) y devuelve el dato bueno. Si ninguna Réplica tiene el dato bueno: `STATUS_DATA_ERROR` en esa lectura, alerta crítica y el archivo queda en "Datos dañados".
- Leer de Réplicas que no son el Primario: solo con Concesión de lectura compartida y sin escritores (F5).

### 3.8 Nodo lento o intermitente

- **Lento**: si la latencia p99 de un Almacén pasa 5 veces la mediana durante 5 minutos, alerta y deja de ser Primario (afinidad primaria 0). Como las escrituras esperan a todas las Réplicas, igual las frena: el administrador puede marcarlo fuera.
- **Intermitente**: si se marca caído 3 veces en una hora, queda en **cuarentena** (caído) hasta 30 minutos estable o hasta que el administrador lo libere.

### 3.9 Barrido, Reparación, Reconstrucción y Emparejamiento

- **Barrido ligero** (diario, por GC, con límite de E/S): el Primario compara con cada Réplica la lista `(Tramo, versión, h_guardado)`. No lee datos.
- **Barrido profundo** (semanal o mensual, 3.3.2): cada Réplica lee todos sus Tramos sin caché (`FILE_FLAG_NO_BUFFERING`, como la Verificación de la Copia), verifica `h_guardado` y, 1 de cada 16 pasadas, también `h_dato`.
- **Reparación** de un Tramo: vale la copia que pasa sus dos hashes y tiene la versión confirmada más alta. Con R=2 y dos copias buenas distintas (no debería pasar): el GC queda **Inconsistente** y lo decide el administrador.
- **Caído y fuera** (como Ceph):
  - Un Almacén sin latidos en 20 s queda **caído**; sus GC siguen Degradados si llegan al mínimo.
  - A los 10 minutos pasa a **fuera**: el Balanceador lo saca de la Tabla y se rehacen sus Réplicas (**Reconstrucción**, primero los GC con menos copias).
  - Si vuelve antes: se pone al día con el **Registro del grupo** (solo lo que cambió; se guardan las últimas 3000 operaciones por GC). Si no alcanza, relleno completo del GC.
  - Bandera `sin-fuera` para mantenimiento (con vencimiento obligatorio).
- **Emparejamiento** (lo más delicado): cuando cambia el Conjunto activo de un GC, el Primario nuevo:
  1. Contacta Réplicas de cada intervalo anterior en que el GC pudo estar activo y las **sella** (rechazan escrituras de Épocas anteriores). Si no alcanza al menos una Réplica del último intervalo activo, el GC queda **Incompleto** y **no se activa**.
  2. Toma como verdad el Registro más largo entre las Réplicas del último intervalo activo (contiene todo lo confirmado, porque confirmar exige a todas). Lo no confirmado que figure ahí se adopta (el cliente reintenta con el mismo id y no se duplica).
  3. Las atrasadas se ponen al día; las que tienen entradas que no están en el Registro elegido las deshacen (por eso se guardan las versiones anteriores hasta "confirmado hasta v").
  4. Recién ahí el GC se activa.
- Velocidad de Reconstrucción: por defecto 2 GC a la vez por Almacén y 50 % del enlace. Ejemplo: 10 servidores en 10 GbE, cae uno con 16 TB: se rehace desde 9 a ~1 GB/s total → unas 4,5 h; en 1 GbE → unas 10 h.

### 3.10 Agregar, quitar, reemplazar y agrandar (con Rebalanceo)

- **Agregar servidor o Almacén**: entra con su peso; el Balanceador calcula la tabla nueva y se mueven solo los GC necesarios (≈ `peso_nuevo / peso_total` de los datos). Cada movimiento copia primero y recién borra la Réplica vieja cuando la nueva está completa y verificada. La ventana muestra el Rebalanceo en curso.
- **Quitar (Drenar)**: el servidor o Almacén queda con peso 0; sus GC se copian a otros sin bajar nunca de R copias; cuando no le queda ninguno, se quita (si era Monitor, primero se cambia la membresía Raft, de a uno). Recién ahí se revoca el certificado. Si no hay lugar (uso > U sin él), no se permite.
- **Reemplazar o agrandar un servidor** (caso del dueño: sacar el de 1 TB y poner uno de 4 TB):
  - Con un puesto libre: **primero agregar** el nuevo, Rebalanceo, después drenar el viejo. Nunca se baja de R copias.
  - Sin puesto libre: drenar el viejo (si entra, 3.4), quitarlo, agregar el nuevo, Rebalanceo.
  - Si el viejo ya murió: queda fuera a los 10 min y se rehace; el nuevo se agrega cuando llegue.
  - Ejemplo: 1 + 4×4 (5,67 útil) → reemplazo del de 1 TB → 5 × 4 (6,67) → agregar 5 más → 10 × 4 (13,33). Cada paso muestra el antes y el después.
- **Reemplazar un disco**:
  - Dentro de un pool ZFS o un Espacio: lo hace el backend local (Nebula Director ya tiene `zpool replace` y Espacios); el clúster no mueve nada.
  - Disco suelto como Almacén: Asistente "Reemplazar disco": drena (o marca fuera si ya falló), se cambia el disco, se crea el Almacén nuevo (Identidad del disco nueva, `BORRAR`) y Rebalanceo.
- **Cambiar R**: subir reacomoda (necesita lugar); bajar libera. GC por GC, sin cortar el servicio.

## 4. Metadatos y consenso (3 o más servidores)

### 4.1 Raft: DotNext.Net.Cluster (decisión)

- **DotNext.Net.Cluster 6.x** (MIT, compatible con GPL v3; 6.17.0 en 2026; la línea 6.x apunta a .NET 10 y está en desarrollo activo según su README). Trae Raft con WAL persistente, instalación de snapshots, cambios de membresía de a un miembro, Nodos standby, detector de fallas φ Accrual, Concesión del líder para lecturas linealizables y transporte HTTP sobre ASP.NET Core o TCP con TLS.
- Límites documentados que afectan el diseño:
  - `SimpleStateMachine` mantiene todo en memoria: se usa `IStateMachine` con el estado en SQLite.
  - La eliminación de comandos duplicados es a mano: tabla de ids de operación en el estado.
  - Las Concesiones del líder dependen de que la deriva de relojes esté acotada.
  - En Windows, el `HttpClientHandler` por defecto puede impedir elegir líder con 2 de 3: hay que pasarle uno con timeout de conexión corto.
- Riesgo: biblioteca mantenida por pocas personas **[no verificado cuántas]**. Mitigación: todo detrás de una interfaz `IConsenso` propia, contra la que corre la simulación (9.3). Descartado: Raft propio (se reconsidera solo si DotNext falla en F0); etcd o Consul (no son .NET).

### 4.2 Qué va en el log de Raft

- Mapa del clúster: servidores, Almacenes (capacidad, backend, estado), Tabla de colocación, Época, R, mínimo de réplicas, compresión, Dominio de falla, banderas, versión mínima de funciones, revocados, hashes de Fichas, sesiones expulsadas, **principales del clúster** (7.2), CA cifrada.
- Metadatos: inodos y entradas de carpeta (4.3), atributos, fechas, tamaño, descriptor de seguridad (por hash, con principales por nombre), ADS, "pendiente de borrar".
- Cada comando lleva id de operación (dedupe).
- No van al log: datos de archivos, Concesiones, aperturas, bloqueos de rango (viven en memoria del líder y se rehacen en el período de gracia).
- Números de inodo: el líder reserva rangos de 64 bits; nunca se reusan.

### 4.3 Enlaces duros en los metadatos

- Modelo como NTFS/Unix: **inodo** (datos, tamaño, fechas, atributos, descriptor de seguridad, ADS, cantidad de enlaces) separado de las **entradas de carpeta** (`carpeta padre, nombre → inodo`).
- `CreateHardLink` → parche P1 → comando Raft `ENLAZAR(inodo, carpeta, nombre, reemplazar)`: atómico, sube la cantidad de enlaces. Falla si el destino existe y no se pidió reemplazar, si el inodo es una carpeta (Windows no permite enlazar carpetas) o si pasa de 1024 enlaces (como NTFS).
- Borrar un nombre baja la cantidad de enlaces; el inodo y sus Objetos se borran cuando llega a 0 **y** no queda ningún manejador abierto en ningún Nodo (si un Nodo muere, sus manejadores se cierran por Expulsión). Recién ahí pasa a "pendiente de borrar" y los Almacenes borran los Objetos.
- Renombrar un enlace cambia solo esa entrada. ACL, ADS y fechas son del inodo: se ven iguales por todos los nombres, como en NTFS.
- Concesiones, bloqueos y modos de compartir son por inodo: abrir el mismo archivo por dos nombres choca igual que abrirlo dos veces por el mismo.
- Riesgo de Dokany: su driver arma un bloque de control por nombre, no por inodo; un archivo mapeado en memoria abierto a la vez por dos nombres en el mismo Nodo podría ver datos de paginación distintos **[no confirmado; F0]**.

### 4.4 Snapshots, particiones de red y relojes

- Estado en SQLite por Monitor. Snapshot = copia en línea de la base en el índice aplicado, cada 100.000 entradas o 1 GiB de log; después se compacta el log. Un Monitor atrasado recibe el snapshot por streaming y verifica su XxHash128. Tamaño: ~500 bytes por archivo → 10 millones ≈ 5 GB.
- Con 3 o más servidores: solo el lado con mayoría de Monitores puede cambiar metadatos y el Mapa. El lado en minoría **se congela** (las operaciones esperan y pasado el timeout dan error de E/S). **No hay split-brain.**
- Los Primarios de GC tienen Concesión del Monitor (10 s, renovada por latido); si no la pueden renovar dejan de atender antes de que venza (margen 20 %). El sellado del Emparejamiento impide además que un Primario viejo confirme escrituras.
- Relojes: Raft, Concesiones y bloqueos usan el reloj monótono (`Stopwatch`), no la hora. Supuesto: la velocidad de los relojes no difiere más de 10 %. La hora solo se usa para las fechas de archivo; Nebula Director alerta si los servidores difieren más de 2 s.
- **Recuperación forzada**: si se pierde para siempre la mayoría de los Monitores, `NebulaDirector red forzar-recuperacion --desde <Monitor>` arma un grupo nuevo con el Monitor más avanzado que quede. Puede perder las últimas operaciones de metadatos. Pide escribir `FORZAR` y el `ClusterId`.

## 5. Fallas (3 o más servidores)

### 5.1 Qué pasa en cada caso

| Falla | Qué pasa | ¿Pierde datos? |
|---|---|---|
| Se rompe un disco dentro de un pool ZFS raidz1 o Paridad (armado recomendado) | Lo arregla el backend local; el clúster solo alerta | No |
| Se rompe un disco suelto que es Almacén | Queda caído; se rehace en otros (incluso del mismo servidor) | No |
| Se cae un servidor (R=3, ≥ 4 servidores) | Sus GC quedan Degradados y siguen; a los 10 min se rehacen | No |
| Se caen 2 servidores a la vez (R=3) | GC con una sola copia quedan inactivos para escribir y se leen; Reconstrucción con prioridad | No |
| Se caen R servidores que comparten algún GC antes de rehacer | Esos GC quedan sin copias | **Sí**, los Objetos de esos GC |
| Corte de red que deja Monitores en minoría | El lado en minoría se congela; el otro sigue | No |
| Corte de luz a mitad de escritura | Lo confirmado está en todas las Réplicas; lo no confirmado se deshace o se adopta; registros a medio escribir se descartan | No (salvo discos que mienten sobre el flush) |
| Corte de luz en todos los servidores | Al volver, Raft y Emparejamiento reconstruyen; lo no vaciado de la caché del Montaje se pierde, como en un disco local | Solo lo no confirmado |
| Corrupción silenciosa de un Tramo | La detecta la lectura o el Barrido y se repara | No, si queda una copia buena |
| Almacén lleno | 85 %: alerta; 90 %: no recibe Reconstrucción; 95 %: escrituras esperan y Windows recibe `STATUS_DISK_FULL`; borrar sigue funcionando | No |
| Servidor que vuelve con datos viejos | Entra como Réplica atrasada y se pone al día; no es Primario hasta estar limpio | No |
| Servidor con bloqueos de rango que se corta | Expulsión a los 30 s: sus bloqueos se liberan y sus escrituras se rechazan | No (las aplicaciones de ese servidor reciben error) |
| Servidor revocado que vuelve | El TLS mutuo lo rechaza | No |
| Almacén declarado **perdido** que reaparece | Sus datos se descartan | No (ya se dieron por perdidos) |
| Se cae el líder Raft | Elección en ~1-3 s; período de gracia de 45 s para bloqueos y Concesiones nuevas que choquen | No |
| Se pierden para siempre la mayoría de los Monitores | Congelado hasta la Recuperación forzada | Posiblemente las últimas operaciones de metadatos |

### 5.2 Garantías que da

- Una escritura confirmada (o un `FlushFileBuffers` que volvió OK) está en disco en todas las Réplicas activas, al menos el mínimo de réplicas.
- Mientras quede una Réplica de un GC del último intervalo activo, no se pierde nada confirmado.
- Cada byte leído se verificó con su hash original; nunca se devuelve un dato que no coincide.
- Operaciones de nombres y enlaces duros linealizables en todo el clúster.
- Bloqueos de rango y modos de compartir respetados entre servidores.
- Con dominio de falla = servidor, la caída de un servidor nunca se lleva más de una Réplica de nada.

### 5.3 Garantías que NO da

- No es respaldo: borrados, pisados y ransomware se replican.
- No protege contra la caída de R servidores antes de que termine la Reconstrucción.
- No da symlinks, junctions, 8.3 ni VSS.
- No da consistencia fuerte de lectura si un servidor estuvo pausado más que el margen de la Concesión y su reloj monótono no avanzó.
- No protege contra discos que confirman el flush sin escribir si se corta la luz en todas las Réplicas a la vez.
- No sobrevive a la pérdida de la mayoría de los Monitores sin intervención (que puede perder lo último).
- Con Dominio de falla = disco, la caída de un servidor puede perder datos.

## 6. Espejo de dos servidores (sin testigo; decisión del dueño)

### 6.1 Funcionamiento normal (conectados)

- R = 2 fijo: cada servidor tiene una copia completa. Se recomienda redundancia local debajo (raidz1, mirror o Paridad): mientras el otro está caído es la única protección.
- No hay Raft. Uno de los dos es **coordinador** de metadatos, Concesiones y bloqueos mientras están conectados: el que tenga el `NodeId` menor (fijo, sin elección). El otro le reenvía.
- Escrituras y metadatos se aplican en los dos antes de confirmar (replicación síncrona). Con los dos conectados, la semántica es la misma que con 3 o más servidores.
- Cada servidor guarda un **Diario de cambios** de metadatos con número de secuencia propio.

### 6.2 División: cada uno sigue solo

- Si un servidor no ve al otro durante 10 s (latidos perdidos por red o por caída, no se puede distinguir), entra en **modo aislado**:
  - Sigue atendiendo `R:` completo, lectura y escritura, con una sola copia.
  - Se vuelve coordinador de sí mismo (bloqueos y Concesiones solo locales).
  - Abre una **Rama**: anota el punto de corte (último número de secuencia que los dos tenían confirmado) y desde ahí registra todos sus cambios en el Diario de cambios.
- Estado del clúster: **Dividido** (Error), con alerta en el visor de eventos de los dos.
- Cada inodo y cada entrada de carpeta lleva un **vector de versiones** `{A: nA, B: nB}`: cada cambio local suma 1 a la cuenta propia. Los inodos nuevos se numeran con el `NodeId` en los bits altos, así los dos lados nunca generan el mismo número.

### 6.3 Al reconectar: detección

- Al volver a verse, los dos intercambian sus Diarios de cambios desde el punto de corte. **No se mezcla nada automáticamente** salvo un caso:
  - **Uno solo cambió algo** (el otro estaba caído o no tocó nada): el que no cambió se pone al día solo (avance rápido) y el clúster vuelve a Correcto. No hace falta el administrador. Es el caso común de un servidor que se apagó y volvió.
  - **Los dos cambiaron algo**: el clúster queda **Dividido con divergencias**. Cada uno sigue atendiendo su propia versión hasta que el administrador resuelva (así nadie pierde trabajo mientras tanto); los cambios nuevos se siguen anotando en su Rama.
- Comparación por inodo con los vectores de versiones:
  - Un vector mayor o igual que el otro en las dos cuentas: cambió de un solo lado.
  - Vectores incomparables (los dos sumaron): **Divergencia** en ese ítem.
- Tipos de Divergencia que se muestran: modificado en los dos; modificado en uno y borrado en el otro; renombrado distinto en los dos; mismo nombre creado en los dos con contenido distinto; ACL o atributos cambiados en los dos; enlace creado o borrado en uno de los lados.

### 6.4 Vista de comparación y resolución

- Ventana "División" (y `NebulaDirector red division comparar`):
  - Resumen: punto de corte, cuánto tiempo estuvieron separados, cantidad de cambios en A, en B y en los dos.
  - Lista agrupada: *Solo en A*, *Solo en B*, *Divergencias*. Por ítem: ruta (de cada lado si se renombró), tamaño, fecha, XxHash128, quién lo cambió (el usuario Windows dueño del cambio, si se sabe) y el tipo.
  - Para archivos de texto chicos, vista de las dos versiones lado a lado; para el resto, abrir cada versión en solo lectura (se montan temporalmente en `R:\.NebulaDirector-division\A\` y `...\B\`).
- **El administrador elige qué servidor tiene la versión correcta** (servidor ganador). Confirmación: escribir el nombre del servidor ganador.
- Resolución:
  1. El servidor perdedor deja de atender `R:` (las operaciones esperan) mientras dura.
  2. **Todo lo que cambió en el perdedor desde el punto de corte** (archivos creados o modificados, y las versiones anteriores de lo que borró o renombró) se copia, con Verificación, a la **carpeta de conflictos**: `R:\Conflictos de red\<AAAAMMDD-HHMMSS>-<servidor perdedor>\<ruta original>`, más un Informe HTML con la lista y el tipo de cada ítem. No se borra nada del perdedor antes de que esa copia esté verificada.
  3. El estado del ganador pasa a ser la verdad: el perdedor descarta su Rama y se pone al día con el ganador (solo los Objetos que difieren).
  4. Vuelven a replicación síncrona; estado Correcto.
- La carpeta de conflictos es una carpeta común de `R:`: se revisa, se copia lo que sirva y se borra a mano.
- Si se corta de nuevo durante la resolución: se retoma (Diario de la resolución en `%ProgramData%\NebulaDirector\red\`), nunca se empieza a mitad.

### 6.5 Riesgos que hay que entender (los elige el dueño a conciencia)

- Durante una División, cada lado tiene una sola copia (más su redundancia local).
- Dos personas pueden editar el mismo archivo en los dos servidores: una de las dos versiones termina en la carpeta de conflictos y alguien tiene que juntarlas a mano.
- Bloqueos de rango: durante la División, Access o SQLite abiertos en los dos lados no se protegen entre sí (cada lado tiene su propia copia del archivo, así que no se corrompe, pero divergen).
- Pasar de 2 a 3 servidores: Asistente que convierte el Espejo en clúster Raft. Solo con los dos conectados y sin División pendiente.
- Con 3 o más servidores no existe este modo: rige el quórum (4.4).

## 7. Seguridad

### 7.1 Superficie de red

- Un solo puerto (47100/TCP), solo TLS 1.3 con autenticación mutua; lo único sin certificado de cliente es el alta con Ficha (HMAC y límite de intentos).
- Regla del Firewall de Windows creada por Nebula Director: entrada en 47100 solo desde las IP de los servidores del clúster (se actualiza al unir o quitar). Perfiles Dominio y Privado; Público solo si el administrador lo pide.
- El named pipe entre Montaje y Nodo tiene ACL solo para SYSTEM y la cuenta del servicio.
- Todo mensaje tiene largo máximo y se validan Época, sesión e ids; los parsers se prueban con fuzzing (SharpFuzz, MIT **[no confirmado su estado para .NET 10]**).
- Sin interfaz web ni API para afuera.
- Cifrado en reposo: no en F1-F4; se recomienda BitLocker en los volúmenes de los Almacenes (o cifrado nativo de ZFS).

### 7.2 Permisos: principales portables por nombre (decisión del dueño)

- Sin dominio, la misma cuenta tiene un SID distinto en cada servidor. Por eso los metadatos **no guardan SIDs de cuentas locales**: guardan **principales del clúster por nombre** (`usuario:juan`, `grupo:NebulaDirector Usuarios`). Los SIDs bien conocidos (Administradores `S-1-5-32-544`, SYSTEM, Usuarios, Todos, Usuarios autenticados, CREATOR OWNER) se guardan tal cual porque son iguales en todas las máquinas. Si algún día hay dominio, `DOMINIO\usuario` también se guarda por nombre.
- **Al leer** (GetFileSecurity / chequeo de acceso): el Montaje traduce cada principal a la cuenta local del mismo nombre en ese servidor (`LookupAccountName` acotado a la máquina local) y arma el descriptor con SIDs locales. Un principal sin cuenta local de ese nombre no da acceso en ese servidor y se muestra como "cuenta del clúster sin equivalente aquí".
- **Al escribir** (SetFileSecurity, dueño de un archivo nuevo): SID local → nombre (`LookupAccountSid`); si es bien conocido, queda el SID; si no tiene nombre (cuenta borrada), se rechaza con `STATUS_INVALID_SID` y se informa.
- **Chequeo de acceso**: lo hace el Montaje con `AccessCheck`, el token de quien abre (Dokany lo provee) y el descriptor traducido.
- **Por defecto** (raíz de `R:`, heredable): Administradores (local) control total, SYSTEM control total, grupo local **`NebulaDirector Usuarios`** modificar. `NebulaDirector red instalar` crea ese grupo en cada servidor (`NetLocalGroupAdd`). Para dar acceso a alguien, se crea la misma cuenta (mismo nombre) en cada servidor donde tenga que entrar y se la agrega a ese grupo.
- Riesgo: el nombre es la identidad. Quien pueda crear una cuenta local `juan` en un servidor del clúster accede a lo de `juan`. Crear cuentas ya requiere ser administrador de ese servidor, y un administrador de cualquier servidor del clúster igual puede leer todo (es dueño de los Almacenes); se documenta.
- Vista **Cuentas del clúster** en la ventana: qué principales usan los archivos y en qué servidores falta la cuenta de ese nombre.

### 7.3 Servicios con mínimo privilegio

- `NebulaDirectorRed`: cuenta virtual `NT SERVICE\NebulaDirectorRed`, sin privilegios especiales; ACL propia sobre su estado y los Almacenes. Es el único que escucha en la red. SID de servicio restringido **[no confirmado que alcance con Kestrel; F0]**.
- `NebulaDirectorMontaje`: LocalSystem, porque montar una letra global con Dokany y abrir el token de quien pide para `AccessCheck` lo necesitan **[no confirmado que con menos alcance; F0]**. No escucha en la red.
- Las operaciones de administración las hace `NebulaDirector.exe` elevado hablando con el servicio local por el pipe.
- Claves privadas: CNG con clave de máquina y ACL del servicio; la de la CA además con DPAPI de máquina.

### 7.4 Actualizaciones con versiones mezcladas

- Se admiten servidores de la versión N y N−1 a la vez; el protocolo negocia la versión al conectar.
- **Versión mínima de funciones** en el Mapa: una función nueva (zstd, un formato de Segmento nuevo) se activa solo cuando todos se actualizaron y el administrador la activa.
- Actualización de a un servidor (Asistente): `sin-fuera`, parar servicios, reemplazar exe y DLL de Dokany (hash verificado), arrancar, esperar todos los GC activos y limpios, siguiente. Si uno no vuelve en 15 min, frena y avisa. Actualizar el driver de Dokany requiere desmontar `R:` en ese servidor **[no confirmado si pide reinicio; F0]**.
- Formatos versionados; migraciones hacia adelante, idempotentes, con respaldo previo del índice.
- No hay actualización automática.

## 8. Administración en Nebula Director

### 8.1 Ventana: pestaña "Unidad de red"

- **Resumen**: estado global (Correcto / Advertencia / Error / Dividido) con los motivos; bruto, útil, usado, desaprovechado, útil con autorreparación, uso recomendado, relación de compresión medida; Monitores y líder; GC por estado (activos y limpios, Degradados, en Reconstrucción, Incompletos, Inconsistentes).
- **Servidores**: estado, versión, latencia, diferencia de hora, y sus Almacenes (backend, redundancia local, capacidad, usado, peso, estado, Chequeo de salud SMART, estado del pool ZFS).
- **Réplicas**: GC por estado; para un archivo, en qué Almacenes están sus Objetos.
- **Actividad**: Reconstrucción y Rebalanceo en curso (bytes, velocidad, tiempo restante), Pausar, Límite de velocidad.
- **Barrido**: último ligero y profundo, inconsistencias, "Datos dañados", lanzar uno.
- **Bloqueos**: archivos con bloqueos de rango o aperturas en más de un servidor (quién, qué rango), para diagnosticar "archivo en uso".
- **División** (solo Espejo de dos servidores): 6.4.
- **Cuentas del clúster**: 7.2.
- **Alertas**: historial.

Asistentes (los destructivos piden `BORRAR`; la elección de discos usa la Identidad del disco):
- **Crear clúster**: elegir armado (recomendado: ZFS raidz1 por servidor + R=3; o Paridad de Espacios, o discos sueltos), compresión (capa de red / ZFS / ninguna), dominio de falla, letra, puerto; muestra el cálculo de 3.4 y la tabla de 3.3.1 con los números reales; instala OpenZFS y Dokany si faltan; crea el grupo `NebulaDirector Usuarios`.
- **Unir servidor**: generar Ficha o pegarla con la IP; elegir Almacenes; antes/después.
- **Agregar Almacén**, **Quitar Almacén**, **Quitar servidor**, **Reemplazar disco**, **Reemplazar servidor** (agregar primero, drenar después).
- **Cambiar Réplicas**, **Actualizar clúster**, **Resolver División**, **Pasar de Espejo a clúster**.

### 8.2 Consola

Un archivo por comando en `App/Consola/Comandos/`, textos con prefijo `red.` en `TextosRed.resx`.

```
NebulaDirector red instalar | desinstalar
NebulaDirector red crear --almacen <disco|volumen|pool>... [--armado zfs-raidz1|paridad|sueltos] [--replicas 3] [--compresion red|zfs|ninguna] [--dominio servidor|disco] [--letra R] [--puerto 47100] --confirm BORRAR --confirm-serial <serie>...
NebulaDirector red ficha [--validez 1h]
NebulaDirector red unir <ficha> [--ip <IP>] [--almacen ...] [--confirm BORRAR --confirm-serial ...]
NebulaDirector red estado [--json]
NebulaDirector red servidores | almacenes | grupos [--estado degradado|incompleto|inconsistente] | archivo <ruta en R:> | bloqueos
NebulaDirector red espacio [--simular agregar:<TB>|quitar:<servidor>|replicas:<n>]
NebulaDirector red agregar-almacen ... | quitar-almacen <id> | quitar-servidor <id> | reemplazar-disco <almacen> <disco nuevo> ...
NebulaDirector red replicas <n> | sin-fuera <duracion> | pausar | reanudar | limite <MB/s>
NebulaDirector red barrido [--profundo] [--grupo <id>] | reparar <grupo> --elegir <almacen>
NebulaDirector red division estado | comparar [--html <archivo>] | resolver --ganador <servidor> --confirm <nombre del servidor ganador>
NebulaDirector red cuentas
NebulaDirector red montar | desmontar
NebulaDirector red actualizar | activar-funciones
NebulaDirector red forzar-recuperacion --desde <monitor> --confirm FORZAR --confirm-serial <ClusterId>
```
Códigos de salida como hoy: 0 bien, 1 hubo fallas, 2 abortado.

### 8.3 Alertas

- Visor de eventos de Windows (origen `NebulaDirector`) en cada servidor, con ids fijos por tipo (servidor caído, Degradado, Incompleto, Inconsistente, Dividido, casi lleno, lleno, reloj desfasado, SMART malo, error del pool ZFS, Barrido con datos dañados, Expulsión).
- Nunca ventanas emergentes ni notificaciones en el escritorio: se ve al abrir Nebula Director o con `red estado`.

## 9. Pruebas

### 9.1 Laboratorio de VMs (nada en la PC del dueño)

- 5 VMs VMware en `F:\tmp\NebulaDirector\vm-red\`, siempre `vmrun start ... nogui`, partiendo de las plantillas que ya existen (Windows 11 y Windows Server 2025 en `F:\tmp\NebulaDirector\vm\`) más Windows 10 22H2 y Windows Server 2016 de evaluación.
- Cada VM con 3 o 4 discos extra de tamaños desparejos (8, 12 y 6 GB…) y una red interna VMnet sin salida a Internet ni al host (salvo la administración de `vmrun`). Sin dominio: se prueba el alta por IP + Ficha y los principales por nombre.
- Backends mezclados: VM1 raidz1 ZFS, VM2 raidz1 ZFS, VM3 Paridad de Espacios, VM4 discos sueltos, VM5 RAID dinámico (Server).
- Script `tests/vm-red/correr-red.ps1` (análogo a `correr-en-vm.ps1`): publica, copia el exe a las VMs, arma el clúster por consola y corre escenarios. Logs a `F:\tmp\NebulaDirector\vm-red\resultados\`.

Escenarios (al final de cada uno: árbol de `R:` comparado por XxHash128 contra una copia de referencia, `red estado` Correcto, ningún GC Incompleto):
- **Matar servidores**: `vmrun stop <vmx> hard` (corte de luz) durante escrituras; `taskkill` del servicio; matar el líder; 2 de 5 a la vez; R servidores (debe quedar Incompleto, no inventar datos).
- **Cortar la red**: reglas del Firewall dentro del invitado para partir 2|3, cortes asimétricos y vaivén cada 30 s. `vmrun disconnectNamedDevice` **[no confirmado que exista en esta versión de vmrun; si no, solo Firewall]**.
- **Pausar**: `vmrun suspend` del Primario 60 s (Época vieja, escrituras rechazadas).
- **Corromper a propósito**: con el servicio parado, cambiar bytes de Segmentos y del índice; lecturas y Barrido reparan; el mismo Tramo corrupto en todas las Réplicas da error de E/S y aparece en "Datos dañados". En ZFS, además corromper el disco crudo de un miembro del raidz y ver que lo arregla ZFS.
- **Llenar**: 85/90/95 %, alertas, `STATUS_DISK_FULL`, que borrar libere.
- **Crecer y reemplazar**: el caso del dueño en chico, comprobando el cálculo de 3.4 contra lo que efectivamente entra.
- **Enlaces duros entre servidores**: crear un enlace en A, verlo en B (`fsutil hardlink list` si Dokany lo permite, `nNumberOfLinks`, mismo `IndexNumber`), escribir por un nombre y leer por el otro desde otro servidor, borrar nombres hasta 0 con el archivo abierto en otro servidor.
- **Bloqueos de rango entre servidores**: programa de prueba (en `tests/`) que en A bloquea un rango y en B intenta bloquear (exclusivo, compartido, fallar enseguida y esperar), leer y escribir el rango (`STATUS_FILE_LOCK_CONFLICT`); matar el proceso, matar el servidor (liberación por Expulsión); cambiar de líder con bloqueos tomados (período de gracia). Una base SQLite y una Access usadas a la vez desde dos servidores con carga, verificando integridad al final (`PRAGMA integrity_check`).
- **Espejo de dos servidores**: cortar la red, escribir en los dos (mismo archivo, distintos, borrar, renombrar), reconectar, ver la comparación, resolver eligiendo cada lado, verificar la carpeta de conflictos contra lo escrito; caso de un solo lado con cambios (avance rápido sin administrador); corte durante la resolución.
- **Actualizar** con versiones mezcladas N/N−1.
- **Aplicaciones reales** en `R:`: robocopy, Copia de Nebula Director (perfil `Red`), Explorador, `git clone`, guardar en Word/Excel, 7-Zip, `D:\Claude` de prueba con rutas de 250+ caracteres.
- **Conformidad**: las pruebas de conformidad NTFS de Dokany (`tests/fstest`) contra `R:`.
- **Rendimiento**: secuencial, 100.000 archivos chicos, bloqueos por segundo entre servidores, con 0, 1 y 15 ms de RTT.

### 9.2 Inyección de fallas

- Compilación de prueba con un inyector en el transporte (retardo, pérdida, reordenamiento, cortes por par) y en el Almacén (error de E/S, flush que no persiste, escritura cortada), activado solo por configuración en las VMs. En la compilación normal no existe (`#if`).

### 9.3 Pruebas sin VMs (xUnit, en `dotnet test`)

- **Unitarias**: formato de Segmento, índice, compresión, hashes, cálculo de espacio (todos los ejemplos de 3.4 y 3.3.1 como casos), traducción de principales, parsers.
- **Propiedades** (CsCheck o FsCheck **[no confirmado su estado para .NET 10]**): Balanceador (nunca dos Réplicas en un servidor; nadie pasa su cupo; agregar mueve ≈ su parte; determinístico); fórmula de U contra fuerza bruta; Registro del grupo; tabla de bloqueos (nunca dos exclusivos solapados, compartidos compatibles, la cola respeta el orden); enlaces duros (la cantidad de enlaces coincide con las entradas que apuntan al inodo; nunca se borra un inodo con nombres o manejadores); comparación de vectores de versiones (clasificación correcta de cada tipo de Divergencia).
- **Simulación determinística** (como FoundationDB): Monitores, Primarios, Réplicas, Emparejamiento, Reconstrucción, bloqueos y el Espejo de dos servidores como máquinas de estado con reloj, red y disco inyectados. Miles de semillas por noche con fallas al azar. Invariantes: ninguna escritura confirmada se pierde con ≤ R−1 fallas por GC; nunca dos Primarios activos en la misma Época; nunca dos bloqueos exclusivos solapados concedidos a la vez (salvo en modo aislado); lecturas linealizables (verificador tipo Porcupine); en el Espejo, después de resolver, ganador = verdad y todo cambio del perdedor está en la carpeta de conflictos.

## 10. Fases

Tamaño relativo: **1 = lo que llevó el motor de Copia** (con Verificación, metadatos, diario y pruebas).

| Fase | Qué entrega | Tamaño | Riesgo principal |
|---|---|---|---|
| **F0. Pruebas de concepto** (en VMs) | (1) Driver oficial de Dokany cargando en Win10, Win11, Server 2016 y Server 2025 con Secure Boot. (2) Montaje Dokany en .NET 10 con la DLL parcheada: enlaces duros (P1) y bloqueos de rango en modo usuario con banderas (P2), espera bloqueante y rutas de 32.000 caracteres. (3) Raft de DotNext con 3 servidores, WAL y snapshot en SQLite; matar y partir. (4) Bloqueos y enlaces entre 2 servidores con un coordinador mínimo. (5) Espejo de dos servidores: División y resolución manual con un árbol chico. (6) Tamaño del exe y cuentas de servicio. | 1 | Que Dokany no cargue en Server, o que los parches no alcancen sin tocar el driver: cambia el punto 2 antes de gastar más |
| **F1. Mínimo viable** (3 o más servidores) | `R:` en todos, R=3 con mínimo 2, armado recomendado (ZFS raidz1 por servidor) y discos sueltos, Objetos/Tramos, checksums de extremo a extremo, **sin compresión**, colocación ponderada con dominio = servidor y cálculo de 3.4, escritura y lectura, caído/fuera y Reconstrucción por relleno completo, Emparejamiento con sellado, metadatos en Raft con **enlaces duros**, Concesiones, modos de compartir y **bloqueos de rango entre servidores**, Expulsión, principales por nombre y grupo `NebulaDirector Usuarios`, alta por IP + Ficha con TLS mutuo, consola completa y "Resumen" en la ventana, simulador determinístico. | 8 | **Pérdida de datos por errores en Emparejamiento/Reconstrucción**; bloqueos distribuidos (hilos de Dokany, período de gracia); rendimiento de metadatos |
| **F2. Robustez** | Puesta al día por Registro del grupo, Barrido ligero y profundo con Reparación, integración con `zpool scrub`, Recolector afinado, umbrales de lleno, servidor lento o intermitente, Drenar/Quitar/Reemplazar con Rebalanceo, actualización de a un servidor con N/N−1, inyector de fallas y todos los escenarios de VM. | 4 | Casos raros de recuperación; Recolector que borra algo vivo |
| **F3. Compresión y backends** | lz4 y zstd en la capa de red (K4os.Compression.LZ4 y ZstdSharp, ambos MIT; o `ZstandardStream` de .NET 11) con `compression=off` en ZFS, opción "compresión en ZFS", Paridad de Espacios y RAID dinámico como backends, R configurable 2-5, dominio = disco avisado. | 1,5 | Activar compresión en un clúster con datos (por eso "activar funciones") |
| **F4. Espejo de dos servidores y ventana completa** | Modo de dos servidores con División, vectores de versiones, vista de comparación, resolución con carpeta de conflictos y paso a clúster Raft; todos los Asistentes y vistas (Bloqueos, Cuentas), alertas al visor de eventos. | 4 | **Resolución de una División** (es un segundo motor de replicación, distinto de Raft) |
| **F5. Escala y rendimiento** | Partir GC, afinidad primaria, lectura desde Réplicas, caché en disco local, Concesiones de carpeta, partición de metadatos, migración a Dokany 3.0, solo lectura sin quórum. | 4+ | Cada mejora toca la consistencia |

Total ≈ 22-23 veces el motor de Copia (antes ≈ 18: suben F0, F1 y F4 por enlaces duros, bloqueos distribuidos y el Espejo de dos servidores con resolución manual). F0 + F1 concentran el riesgo: no conviene prometer fechas antes de terminar F0.

Lo que puede perder datos si se hace mal, en orden:
1. Emparejamiento: activar un GC sin una Réplica del último intervalo activo, o aceptar escrituras de una Época vieja.
2. Resolución de una División en el Espejo: aplicar el estado del ganador antes de que la copia del perdedor a la carpeta de conflictos esté verificada, o clasificar mal un cambio como "de un solo lado".
3. Rebalanceo y Drenar: borrar la Réplica vieja antes de verificar la nueva.
4. Recolector del Almacén: compactar y perder registros vivos o versiones no confirmadas.
5. Enlaces duros: borrar los Objetos de un inodo con la cantidad de enlaces mal contada o con un manejador abierto en otro servidor.
6. Bloqueos de rango: conceder dos exclusivos solapados (corrompe la base de datos de una aplicación, no la Unidad de red).
7. Recuperación forzada de Monitores.
8. Principales por nombre mal traducidos: no pierde datos pero puede dar acceso a quien no corresponde.

## 11. Glosario (términos nuevos)

**Unidad de red**:
Letra (por defecto `R:`) que ven todos los servidores de un **Clúster**, con todos sus discos juntos y protegidos por **Réplicas**.
_Evitar_: disco compartido, pool global, recurso compartido (eso es SMB)

**Clúster**:
Conjunto de servidores Windows que forman una **Unidad de red**.
_Evitar_: grupo, granja

**Nodo**:
Un servidor del **Clúster** que corre Nebula Director como servicio.
_Evitar_: host, miembro

**Monitor**:
**Nodo** que vota en el consenso (Raft) y guarda el **Mapa del clúster** y los metadatos. Hay 3 o 5. No existe en el **Espejo de dos servidores**.
_Evitar_: maestro, coordinador

**Quórum**:
Mayoría de los **Monitores** que se ven entre sí. Sin Quórum, la **Unidad de red** se congela (con 3 o más servidores).
_Evitar_: mayoría (a secas)

**Almacén**:
Volumen local de un **Nodo** (pool ZFS, disco suelto, **Espacio de almacenamiento**, RAID dinámico o ReFS) donde se guardan **Objetos** de la **Unidad de red**.
_Evitar_: OSD, brick, disco del clúster

**Peso**:
Capacidad declarada de un **Almacén** en TiB; el de un **Nodo** es la suma de los suyos. Define cuánto le toca guardar.
_Evitar_: prioridad

**Dominio de falla**:
Lo que se supone que puede caerse entero de una vez. Por defecto el servidor: nunca dos **Réplicas** de lo mismo en el mismo **Nodo**. Opcional (avisado): el disco.
_Evitar_: zona

**Redundancia local**:
Protección que da el propio servidor con su RAID (raidz, espejo, Paridad) y que arregla un disco roto sin usar la red. No cuenta como **Réplica**.
_Evitar_: réplica local

**Réplica**:
Cada una de las copias completas de un **Objeto** en **Almacenes** de **Nodos** distintos. Por defecto 3.
_Evitar_: copia (eso es la **Copia** de Nebula Director), espejo

**Mínimo de réplicas**:
Cantidad de **Réplicas** activas por debajo de la cual un **Grupo de colocación** deja de aceptar escrituras.
_Evitar_: min_size

**Objeto**:
Pedazo de 4 MiB de un archivo de la **Unidad de red**, identificado por inodo y posición.
_Evitar_: chunk, bloque

**Tramo**:
Parte de 64 KiB de un **Objeto**: unidad de compresión, de checksum y de escritura en el **Almacén**.
_Evitar_: bloque, sector, unidad

**Segmento**:
Archivo de 256 MiB de un **Almacén** al que se le agregan **Tramos** uno tras otro.
_Evitar_: archivo de datos

**Grupo de colocación**:
Conjunto de **Objetos** que se guardan en los mismos **Almacenes** y se reconstruyen juntos.
_Evitar_: PG, placement group

**Tabla de colocación**:
Lista, guardada en el **Mapa del clúster**, de qué **Almacenes** tiene cada **Grupo de colocación**.
_Evitar_: CRUSH map

**Mapa del clúster**:
Estado compartido del **Clúster**: **Nodos**, **Almacenes**, **Pesos**, **Tabla de colocación**, configuración y **Época**.
_Evitar_: configuración

**Época**:
Número que crece con cada cambio del **Mapa del clúster**. Un mensaje con Época vieja se rechaza.
_Evitar_: versión, generación

**Primario**:
**Almacén** que ordena las escrituras de un **Grupo de colocación** y las reparte a las demás **Réplicas**.
_Evitar_: líder (eso es Raft), maestro

**Conjunto activo**:
**Almacenes** que en una **Época** atienden un **Grupo de colocación**.
_Evitar_: acting set

**Registro del grupo**:
Lista de las últimas operaciones de un **Grupo de colocación**, con versión, para ponerse al día y deshacer lo no confirmado.
_Evitar_: log, diario (el diario es el de la **Copia**)

**Emparejamiento**:
Acuerdo entre las **Réplicas** de un **Grupo de colocación** sobre cuál es su historia, antes de volver a atender.
_Evitar_: peering, sincronización

**Degradado**:
**Grupo de colocación** con menos **Réplicas** que las configuradas, que sigue funcionando.
_Evitar_: roto

**Incompleto**:
**Grupo de colocación** que no puede activarse porque no hay ninguna **Réplica** del último período en que aceptó escrituras.
_Evitar_: perdido

**Inconsistente**:
**Grupo de colocación** cuyas **Réplicas** tienen datos distintos que pasan sus checksums; lo decide el administrador.
_Evitar_: corrupto

**Reconstrucción**:
Rehacer en otros **Almacenes** las **Réplicas** que faltan después de una falla.
_Evitar_: resync, recovery, rebuild

**Rebalanceo**:
Mover **Grupos de colocación** entre **Almacenes** para seguir los **Pesos** después de agregar, quitar o reemplazar capacidad.
_Evitar_: redistribución

**Drenar**:
Vaciar un **Almacén** o un **Nodo** moviendo sus **Réplicas** a otros sin bajar nunca de las configuradas, antes de quitarlo.
_Evitar_: evacuar

**Barrido**:
Revisión periódica de las **Réplicas**: el ligero compara listas y hashes; el profundo relee todo del disco y verifica los checksums.
_Evitar_: scrub, chequeo

**Reparación**:
Reescribir un **Tramo** dañado o faltante con una copia buena de otra **Réplica**.
_Evitar_: corrección

**Recolector**:
Proceso del **Almacén** que compacta **Segmentos** con muchos **Tramos** viejos y libera su espacio.
_Evitar_: GC (se confunde con **Grupo de colocación**), garbage collector

**Concesión**:
Permiso con vencimiento que da el líder a un **Nodo** para cachear un archivo (lectura compartida o exclusiva) o para mantener su sesión, o que da un **Monitor** a un **Primario** para atender.
_Evitar_: lease, oplock

**Bloqueo de rango**:
Reserva de un tramo de bytes de un archivo (`LockFileEx`), exclusiva o compartida, que se respeta entre todos los servidores del **Clúster**.
_Evitar_: lock, candado

**Período de gracia**:
Tiempo después de un cambio de líder en el que solo se aceptan **Bloqueos de rango** y **Concesiones** que los **Nodos** ya tenían.
_Evitar_: grace period

**Expulsión**:
Marca en el **Mapa del clúster** que deja sin sesión a un **Nodo** que no renovó su **Concesión**: sus bloqueos se liberan y sus escrituras se rechazan.
_Evitar_: fencing, baneo

**Principal del clúster**:
Usuario o grupo guardado por nombre (no por SID) en los permisos de la **Unidad de red**; en cada servidor se traduce a la cuenta local de ese nombre.
_Evitar_: SID del clúster, cuenta global

**NebulaDirector Usuarios**:
Grupo local que Nebula Director crea en cada servidor y que por defecto puede modificar la **Unidad de red**.
_Evitar_: usuarios del clúster

**Ficha de ingreso**:
Secreto de un solo uso, con vencimiento, que junto con la IP de un **Nodo** permite a un servidor nuevo unirse al **Clúster**.
_Evitar_: token, invitación

**Espacio útil**:
Lo máximo que entra en la **Unidad de red** con las **Réplicas** configuradas, según `Σ min(Cᵢ, U) ≥ R·U`.
_Evitar_: capacidad, espacio libre

**Capacidad desaprovechada**:
Parte de un **Nodo** más grande que el **Espacio útil** que nunca se puede usar, porque no entra más de una **Réplica** de cada cosa por **Nodo**.
_Evitar_: espacio perdido, stranded

**Montaje**:
Servicio de cada **Nodo** que presenta la **Unidad de red** como letra usando Dokany.
_Evitar_: cliente, mount

**Espejo de dos servidores**:
Modo de la **Unidad de red** con solo dos servidores, sin **Monitores** ni testigo: cada uno tiene una copia completa y, si se dejan de ver, cada uno sigue solo.
_Evitar_: clúster de dos nodos, failover

**División**:
Estado del **Espejo de dos servidores** cuando los dos siguieron trabajando sin verse. Termina cuando se reconectan y, si los dos cambiaron algo, cuando el administrador la resuelve.
_Evitar_: split-brain, partición

**Rama**:
Cambios que hizo un servidor del **Espejo de dos servidores** desde el punto de corte de una **División**.
_Evitar_: branch, fork

**Vector de versiones**:
Par de contadores (uno por servidor) de cada archivo y carpeta del **Espejo de dos servidores**, que dice si cambió de un lado, del otro o de los dos.
_Evitar_: timestamp, versión

**Divergencia**:
Archivo o carpeta que cambiaron los dos servidores durante una **División**. No confundir con **Conflicto** (el de la **Copia**).
_Evitar_: conflicto, colisión

**Servidor ganador**:
El que el administrador elige como correcto al resolver una **División**; su estado pasa a ser la verdad.
_Evitar_: master, primario

**Carpeta de conflictos**:
`R:\Conflictos de red\<fecha>-<servidor perdedor>\`: donde van, verificados, todos los cambios del servidor que no ganó una **División**, con su Informe.
_Evitar_: papelera, cuarentena

## Fuentes

- WinFsp, repositorio y licencia: https://github.com/winfsp/winfsp y https://github.com/winfsp/winfsp/blob/master/License.txt
- WinFsp, releases (v2.2, 19-nov): https://github.com/winfsp/winfsp/releases
- WinFsp, código revisado (tag v2.2): `src/sys/fileinfo.c` (enlaces), `src/sys/lockctl.c` (bloqueos), `inc/winfsp/fsctl.h` (límites y `DisableCache`): https://github.com/winfsp/winfsp/tree/v2.2
- WinFsp, compatibilidad NTFS: https://winfsp.dev/doc/NTFS-Compatibility/
- WinFsp, pruebas de rendimiento: https://winfsp.dev/doc/WinFsp-Performance-Testing/
- Dokany (licencias, firma del driver, 3.0): https://github.com/dokan-dev/dokany y releases: https://github.com/dokan-dev/dokany/releases
- Dokany, código revisado (master, commit 1a9f94c): `sys/fileinfo.c`, `sys/lock.c`, `sys/fscontrol.c`, `sys/dokan.c`, `sys/notification.c`, `dokan/setfile.c`, `dokan/lock.c`, `dokan/dokan.h`
- DokanNet (MIT, 2.3.0.3): https://www.nuget.org/packages/DokanNet
- SMBLibrary (LGPL-3.0): https://github.com/TalAloni/SMBLibrary
- Firma de drivers (attestation solo escritorio; Server 2016+ exige HLK): https://learn.microsoft.com/windows-hardware/drivers/dashboard/code-signing-attestation y https://learn.microsoft.com/windows-hardware/drivers/dashboard/driver-signing-offerings
- DotNext (MIT, versiones y soporte): https://github.com/dotnet/dotNext
- DotNext, Raft: https://dotnet.github.io/dotNext/features/cluster/raft.html
- Raft (paper): https://raft.github.io/raft.pdf
- Ceph CRUSH map (pesos, dominios de falla, desbalance): https://docs.ceph.com/en/latest/rados/operations/crush-map/
- CRUSH (paper): https://ceph.io/assets/pdfs/weil-crush-sc06.pdf
- Rendezvous hashing con pesos: https://en.wikipedia.org/wiki/Rendezvous_hashing
- LockFileEx (bloqueos de rango obligatorios): https://learn.microsoft.com/windows/win32/api/fileapi/nf-fileapi-lockfileex
- .NET 10, sistemas operativos soportados (incluye Server 2016): https://github.com/dotnet/core/blob/main/release-notes/10.0/supported-os.md
- Zstandard en .NET 11: https://learn.microsoft.com/dotnet/core/whats-new/dotnet-11/libraries
- K4os.Compression.LZ4 (MIT): https://github.com/MiloszKrajewski/K4os.Compression.LZ4
- ZstdSharp (MIT): https://github.com/oleg-st/ZstdSharp
