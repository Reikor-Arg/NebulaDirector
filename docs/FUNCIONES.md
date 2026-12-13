# Nebula Director: documento de producto

Fuente para armar nebuladirector.com. Describe todo lo que el programa hace hoy (probado) y lo que está en desarrollo. Cada función tiene: qué es, para qué sirve, beneficio y detalles técnicos breves.

Estado de este documento: 2026-12-12. Lo marcado **PRÓXIMAMENTE** está en desarrollo y no se puede descargar todavía.

---

## 1. Qué es Nebula Director

Nebula Director es un programa para Windows que junta en una sola herramienta todo lo que hace falta para mover, proteger y organizar discos: copiar archivos comprobando que llegaron bien, clonar discos enteros (incluido el de Windows), administrar particiones, mirar la salud de los discos, probar su superficie y armar RAID, ZFS o unidades modernas como Dev Drive, sin perder datos.

Lo desarrollé porque el Explorador de Windows se traba cuando hay que copiar carpetas enormes, con rutas larguísimas y miles de enlaces, y porque ninguna herramienta gratuita comprobaba de verdad que lo copiado fuera idéntico al original. Nebula Director lee de nuevo cada byte escrito, directamente del disco, y lo compara.

Se usa desde una ventana moderna (español e inglés) o desde la consola, con los mismos comandos para automatizar.

**Modelo de uso**
- Gratis para instalar y usar, sin límites de funciones.
- Se descarga desde nebuladirector.com (y desde las Releases de GitHub, compiladas por GitHub Actions).
- Quien quiera colaborar con el proyecto puede hacerlo de forma voluntaria; nada del programa depende de eso.
- Es software libre (GPL v3 o posterior); el código está en https://github.com/Reikor-Arg/NebulaDirector.

---

## 2. Por qué Nebula Director

**Verificación real, no una promesa.** Después de escribir, el programa relee el destino salteando la caché de Windows y compara cada archivo con una huella XxHash128 calculada mientras leía el original. Si algo no coincide, lo sabés en el momento y no meses después.

**Todo en uno.** Copia, clon, particiones, salud, superficie, RAID, ZFS, Dev Drive y conversión de formato en el mismo disco, en una sola ventana. No hace falta juntar cinco programas distintos.

**Seguro por diseño.** Cada operación destructiva pide escribir BORRAR y el número de serie del disco elegido. Justo antes de tocar un disco, el programa vuelve a comprobar que sigue siendo el mismo disco. Nunca opera sobre el disco de arranque, ni sobre uno que esté en uso por un RAID. Los informes y el estado interno quedan en carpetas privadas de administradores.

**Gratis.** Sin versión de prueba, sin funciones bloqueadas, sin publicidad.

**Pensado para casos reales.** Rutas de más de 250 caracteres, miles de junctions (por ejemplo las de pnpm), permisos, flujos alternativos, enlaces duros y archivos en uso: todo eso está contemplado y probado en máquinas virtuales de Windows 10/11 y Windows Server.

---

## 3. Funciones disponibles hoy

### 3.1 Copia con verificación real

**Qué es.** Copia archivo por archivo de una carpeta o disco (el Origen) a otro (el Destino) y comprueba que cada uno quedó idéntico.

**Para qué sirve.** Mover un disco entero a otro, respaldar carpetas grandes, pasar datos a un disco nuevo o a un formato de archivos distinto.

**Beneficio.** Sabés que la copia es buena. Si algo falló, el informe final dice exactamente qué y por qué. Se acabó el "parece que se copió todo".

**Detalles técnicos**
- Verificación: `FlushFileBuffers`, cierre, reapertura del Destino con `FILE_FLAG_NO_BUFFERING` (lectura directa, sin caché) y comparación de XxHash128 contra el hash calculado al leer el Origen.
- Rutas largas: prefijo `\\?\` en todo; probado con rutas de 250 caracteres o más (más de 17.000 en un caso real).
- Enlaces: symlinks y junctions se copian como enlaces y nunca se siguen; los enlaces duros se recrean como enlaces duros (evita que `node_modules` de pnpm multiplique su tamaño).
- Metadatos: fechas, atributos, propietario, grupo, DACL y SACL completas, flujos alternativos de datos (ADS), compresión NTFS, archivos dispersos (sparse) y archivos cifrados EFS.
- Instantánea VSS: el Origen se lee de una instantánea del volumen, así se copian consistentes incluso los archivos abiertos o bloqueados. La instantánea se borra al terminar; solo se borran las propias, nunca las de otros programas.
- Retomar: un diario en el Destino permite continuar una copia interrumpida; lo ya verificado y sin cambios se saltea.
- Conflictos: si el archivo ya existe y el hash coincide, se saltea; si difiere, se elige pisar, saltear o crear copia numerada (para uno o para todos).
- Perfiles de destino (NTFS, ZFS, ReFS): lo que el sistema de archivos de destino no soporta se informa como nota y no como error.
- Errores: lectura del Origen con reintentos; si un archivo no se puede leer, se informa y la copia sigue. Un error de escritura o verificación en el Destino, tras reintentos, aborta con motivo.
- Informe HTML al final con lo correcto, lo fallado y lo salteado, cada cosa con su motivo.
- Consola: `copy <origen> <destino>` con modo de conflictos y opción de no usar instantánea.

### 3.2 Clon de disco y Clon de sistema

**Qué es.** Copia un disco completo, con sus particiones, a otro disco. El Clon de sistema es el clon del disco desde el que arranca Windows, hecho de modo que el disco nuevo también arranque.

**Para qué sirve.** Pasar Windows y los datos a un SSD nuevo, cambiar de disco sin reinstalar, o clonar un disco de datos.

**Beneficio.** El disco nuevo queda listo para usarse, aunque sea de otro tamaño o de otro tipo de tabla de particiones.

**Detalles técnicos**
- Destino más grande: crece la partición de datos más grande y se mueve el resto al final del disco.
- Destino más chico: si los datos usados entran, la partición se crea del tamaño posible y se copia a nivel archivos con todos sus metadatos (incluidos nombres cortos 8.3).
- Conversión MBR a GPT y GPT a MBR durante el clon (a MBR solo con discos de hasta 2 TiB).
- Arranque: se generan los archivos de arranque con `bcdboot` en modo UEFI o BIOS según corresponda, con letras temporales que se quitan al terminar.
- Para particiones NTFS se leen solo los clústeres usados desde una instantánea; el resto, sector por sector.
- Identificadores nuevos (GUID y firma del disco) en el destino para evitar colisiones.
- Retomar: un diario guarda los rangos ya escritos y verificados.
- Cada bloque escrito se verifica con lectura directa.
- Se puede clonar a un disco más grande y volver a uno más chico siempre que los datos entren.
- Consola: `clone <disco origen> <disco destino> [--convert mbr|gpt] --confirm BORRAR --confirm-serial <serie>`.

### 3.3 Gestor de particiones

**Qué es.** Un administrador de discos visual: ves cada disco dibujado con sus particiones a escala y el espacio sin asignar, y operás con botones y asistentes.

**Para qué sirve.** Organizar discos sin salir del programa: crear, borrar, formatear, cambiar letra, etiqueta o tamaño, inicializar, convertir MBR/GPT, limpiar, marcar partición activa y revisar el sistema de archivos.

**Beneficio.** Todo en la misma pantalla que la copia, el clon y la salud, con confirmaciones claras y sin sorpresas.

**Detalles técnicos**
- Operaciones disponibles: crear partición, eliminar, formatear (NTFS y ReFS o Dev Drive donde la edición de Windows lo permite), cambiar letra, cambiar etiqueta, cambiar tamaño (agrandar y achicar), inicializar disco (MBR o GPT), convertir MBR/GPT, limpiar el disco, marcar activa (solo MBR) y chkdsk (escaneo, reparación puntual o reparación completa).
- Las operaciones se aplican al momento, cada una con su confirmación. Las destructivas piden escribir BORRAR y la serie del disco.
- Revalidación de la identidad del disco (modelo, serie, identificador único y tamaño) justo antes de aplicar.
- Se rechaza operar sobre el disco de arranque o de sistema, el archivo de paginación, discos dinámicos o miembros de un RAID o pool.
- Achicar NTFS: probado con hashes idénticos y chkdsk limpio; incluso con BitLocker activo.
- Consola: familia de comandos `part` con los mismos asistentes.

### 3.4 Achicar Windows en caliente y crear una partición

**Qué es.** Un asistente que achica la partición de Windows (C:) con el sistema en uso y, si querés, crea otra partición con el espacio liberado.

**Para qué sirve.** Hacer lugar para datos, para otro sistema o para una conversión, sin reinstalar ni arrancar desde un pendrive.

**Beneficio.** Te muestra cuánto se puede achicar de verdad y por qué. Si hay archivos que Windows no puede mover (hibernación, archivo de paginación, puntos de restauración), te ofrece liberarlos, explica qué hace cada cambio, cómo se revierte, y no hace nada que no marques y confirmes.

**Detalles técnicos**
- Usa la API de Windows de achicado en caliente; el mínimo depende de archivos no movibles.
- Cambios opcionales y reversibles: desactivar hibernación, mover el archivo de paginación, borrar instantáneas VSS (este último no se puede revertir y lo avisa). Todos quedan anotados para devolverlos con "Restaurar lo que cambió".
- Probado con C: con el sistema en uso, con hashes idénticos.

### 3.5 Salud del disco estilo panel (SMART completo)

**Qué es.** Un panel que muestra el estado de salud de cada disco: estado general (Bueno, Precaución, Malo), temperatura, horas encendido, ciclos de encendido, total leído y escrito, y la tabla completa de atributos SMART.

**Para qué sirve.** Detectar discos que están por fallar antes de perder datos, y decidir si conviene clonar ya.

**Beneficio.** Un resumen claro con colores, más todo el detalle técnico para quien lo quiera. Antes de cada copia o clon, el programa revisa los discos y te avisa si alguno no está bien.

**Detalles técnicos**
- Discos SATA/ATA: atributos con id, nombre, valor actual, peor valor, umbral, valor crudo y estado (por la interfaz WMI de Windows).
- Discos NVMe: registro de salud completo (advertencia crítica, temperatura compuesta y sensores, reserva disponible y su umbral, vida usada, unidades leídas y escritas, comandos del host, horas, ciclos, apagados no seguros, errores de medio).
- Sensor de temperatura con aviso por color.
- Hallazgos en lenguaje claro (por ejemplo "hay sectores reasignados").
- Consola: `health <disco> --full`.
- Si un disco no expone sensores, el panel lo dice en lugar de mostrar un dato falso.

### 3.6 Prueba de superficie

**Qué es.** Lee el disco completo, de punta a punta, sin escribir nada, y dibuja un mapa de bloques con colores: leído bien, lento, ilegible y pendiente.

**Para qué sirve.** Encontrar sectores dañados o discos que se están degradando, antes de confiarles datos.

**Beneficio.** Es segura (solo lectura) y te dice dónde está el problema, no solo que existe.

**Detalles técnicos**
- Lectura directa del dispositivo físico, sin caché de Windows.
- Ante un error, se biseca hasta encontrar el sector exacto.
- Informe de resultados exportable.
- Probada contra discos sanos y discos con problemas simulados.

### 3.7 ZFS con lz4 y checksums

**Qué es.** ZFS es un sistema de archivos con compresión transparente y comprobación de integridad (checksums) de todos los datos. Nebula Director lo prepara, lo instala y lo administra con asistentes.

**Para qué sirve.** Guardar datos importantes con detección de corrupción silenciosa, compresión lz4 y la posibilidad de repararla si hay redundancia.

**Beneficio.** Usar ZFS en Windows sin pelearse con la línea de comandos. El programa se ocupa de instalar el controlador de forma verificada.

**Detalles técnicos**
- Controlador: OpenZFS para Windows, versión fija probada. Se descarga solo la primera vez que elegís ZFS; no se redistribuye dentro del programa (su licencia lo permite descargar, no empaquetar).
- Instalación verificada: se comprueba la huella SHA-256 fija en el programa, se compara con la que publica el repositorio de origen y se valida la firma Authenticode del instalador con el firmante esperado, antes de ejecutar nada. La descarga va a una carpeta con permisos solo de administradores.
- Instalación silenciosa, sin reinicio, probada en Windows 10/11 y Windows Server.
- Pool creado con compresión lz4, sector de 4 KiB (ashift 12), sin registro de último acceso, con letra de unidad asignable.
- Operaciones: crear, importar, exportar, destruir (con confirmación por BORRAR y serie), reparar con scrub, agrandar.
- Importación automática de los pools conocidos al abrir el programa (OpenZFS para Windows no los reimporta solo tras reiniciar).
- Las particiones miembro se identifican por GUID, no por número, porque Windows renumera los discos.
- Limitaciones conocidas de ZFS en Windows: no guarda flujos alternativos de carpetas, no soporta cifrado EFS ni compresión NTFS, ni nombres cortos 8.3. Nebula Director lo avisa antes de convertir.
- Aviso honesto: el controlador OpenZFS para Windows es de terceros y se considera beta.
- Consola: familia de comandos `zfs`.

### 3.8 RAID: ZFS, Espacios de almacenamiento y discos dinámicos

**Qué es.** Un asistente para juntar varios discos en uno solo con protección o más capacidad.

**Para qué sirve.** Tolerar la falla de un disco, sumar capacidad o ganar velocidad.

**Beneficio.** Elegís el tipo y los discos; antes de borrar nada ves la capacidad útil estimada y los avisos.

**Detalles técnicos**
- ZFS: stripe, mirror (espejo), raidz1, raidz2 y raidz3.
- Espacios de almacenamiento de Windows: Simple, Espejo y Paridad, incluso con discos de distinto tamaño. El programa avisa de que un espejo ocupa en el pool unas 2,5 veces su tamaño por la caché de escritura, y de que las capacidades son estimaciones.
- Discos dinámicos de Windows: volúmenes distribuidos (spanned), seccionados (striped), espejados (mirrored) y RAID-5 (en Windows Server). Windows 10/11 Home no incluye discos dinámicos; el programa lo detecta y propone Espacios de almacenamiento.
- Seguridad: solo discos sin uso, nunca el de arranque; confirmación BORRAR más la serie de cada disco elegido.
- Probado: espejo, paridad y simple en Windows 11 Home y Pro y en Windows Server 2016 a 2025; RAID-5 dinámico en Windows Server.
- Consola: familia de comandos `raid`.

### 3.9 Dev Drive y ReFS

**Qué es.** Dev Drive es un volumen de Windows optimizado para desarrollo (carpetas con muchos archivos chicos, como repositorios y dependencias). Usa ReFS.

**Para qué sirve.** Acelerar compilaciones y operaciones con repositorios grandes.

**Beneficio.** Crearlo o convertir una partición existente sin pasos manuales.

**Detalles técnicos**
- Disponible en Windows 11 (22H2 o superior) y Windows Server 2025. En Windows 10 y en Windows Server 2016, 2019 y 2022 el programa no lo ofrece, porque esas versiones no lo tienen.
- ReFS común: disponible en Windows Server y en ediciones de estación de trabajo que lo soporten; en Windows Home y Pro el programa lo rechaza con un mensaje claro y propone Dev Drive.
- Integridad de datos (integrity streams) opcional en ReFS.
- Agrandar: sí; achicar: no (limitación de Windows).
- Piso de tamaño para ReFS común: se pide un mínimo conservador de 2 GB.

### 3.10 Conversión de NTFS a ZFS o Dev Drive en el mismo disco, sin perder datos

**Qué es.** Cambia el formato de una partición (por ejemplo de NTFS a ZFS, o a Dev Drive) sin otro disco de por medio y conservando los datos.

**Para qué sirve.** Pasarte a ZFS o a Dev Drive sin tener un disco vacío aparte.

**Beneficio.** El programa copia con verificación a un espacio temporal del mismo disco, y recién cuando todo coincidió te pide confirmar el borrado de la partición original. Hasta ese punto se puede revertir y la partición original queda como estaba.

**Detalles técnicos**
- Pasos: achicar la partición a lo que ocupa, crear una partición temporal al final, copiar con verificación, (en ZFS) exportar, importar y hacer scrub para forzar relectura real desde el disco, confirmar y borrar la original, crear el destino definitivo adelante, y asignar la letra original.
- Con ZFS se hace una sola copia de los datos (se agrega la partición definitiva al pool y se quita la temporal con `zpool remove`); validado en máquina virtual.
- La partición original queda en solo lectura durante el proceso y se recalcula una huella del árbol antes de borrar; si algo cambió, no se borra.
- Diario para retomar tras un corte; el borrado definitivo nunca se pide de nuevo ni se deshace por error.
- Se rechaza sobre disco de sistema, volúmenes con BitLocker o con archivo de paginación.
- Avisos antes de empezar: se pierden ADS de carpetas, nombres 8.3 y el cifrado EFS queda descifrado.
- Aviso honesto: si el disco falla durante la conversión, los datos solo están en una de las dos copias. Conviene tener respaldo.

### 3.11 Ventana moderna y consola completa

**Qué es.** Dos formas de usar lo mismo: una ventana con asistentes y mapa de discos, y una consola con comandos para scripts.

**Beneficio.** Quien administra uno o pocos equipos usa la ventana; quien automatiza usa la consola. Misma lógica, mismos resultados.

**Detalles técnicos**
- Ventana en español e inglés, con selector de idioma en pantalla; se adapta a pantallas chicas (1024x768) y a escalas de 150 %.
- Un solo ejecutable portable. Sin argumentos abre la ventana; con argumentos funciona como consola.
- Códigos de salida: 0 correcto, 1 hubo fallas, 2 abortado.
- Comandos: `copy`, `clone`, `disks`, `health`, `part`, `zfs`, `raid` y más. Opción `--yes` para responder sí a las preguntas no destructivas en scripts; sin consola interactiva y sin `--yes`, no se queda esperando: sale con código 2.
- Las operaciones destructivas por consola exigen `--confirm BORRAR --confirm-serial <serie>`.

### 3.12 Seguridad

**Qué es.** Un conjunto de reglas que el programa se impone a sí mismo para que sea difícil destruir datos por error.

**Detalles técnicos**
- Confirmación escrita (BORRAR, o ERASE en inglés) más el número de serie del disco en toda operación destructiva.
- Revalidación de la identidad del disco justo antes de aplicar: si el número de disco ahora apunta a otro disco, no se toca nada.
- Nunca se opera sobre el disco de arranque o de sistema, el archivo de paginación, discos dinámicos existentes, ni miembros de un RAID, espacio de almacenamiento o pool ZFS.
- Ejecutables externos (diskpart, chkdsk, herramientas de ZFS) siempre con ruta absoluta, nunca por PATH.
- Carpeta de estado e informes privada de administradores (permisos solo para administradores y SYSTEM).
- Copia segura del Destino: no se escribe a través de enlaces o junctions que no creó la propia corrida, y se comprueba que cada archivo quede bajo la raíz real del Destino.
- Sin datos visibles: el programa no envía información a ningún servidor ni muestra datos sensibles en pantalla fuera de lo necesario.
- Instalación del controlador ZFS verificada por huella SHA-256 y firma Authenticode.

### 3.13 Compatibilidad

| Sistema | Estado |
|---|---|
| Windows 10 (Home y Pro) | Compatible |
| Windows 11 (Home y Pro) | Compatible; probado en las dos ediciones |
| Windows Server 2016 | Requiere actualizar .NET Framework |
| Windows Server 2019 | Compatible; probado |
| Windows Server 2022 | Compatible; probado |
| Windows Server 2025 | Compatible; probado |

Notas
- Windows Home no incluye discos dinámicos; Nebula Director lo detecta y ofrece Espacios de almacenamiento.
- Dev Drive solo existe en Windows 11 (22H2 o superior) y Windows Server 2025.
- En Windows Server 2016 de fábrica, el .NET Framework incluido es antiguo y el programa no puede leer los discos hasta actualizarlo. Al arrancar, el programa avisa cuando detecta esa situación.
- Funciona en equipos de 64 bits.
- Requiere ejecutarse como administrador.

---

## 4. PRÓXIMAMENTE (en desarrollo)

Todo lo de esta sección **todavía no está disponible**. Se publica para que se vea hacia dónde va el programa.

### 4.1 Unidad de red distribuida

**Qué es.** Varios servidores Windows juntan todos sus discos en una sola unidad de red. Cada servidor la ve como una letra (por defecto R:) con carpetas y archivos, y se administra desde Nebula Director.

**Para qué sirve.** Tener un almacenamiento grande y resistente a fallas sin comprar un equipo de almacenamiento dedicado: usás los servidores que ya tenés.

**Beneficio.** Si se rompe un disco o se cae un servidor, los datos siguen disponibles y las copias que faltan se rehacen solas.

**Lo que va a hacer**
- Réplicas configurables: por defecto 3 copias de cada dato (se podrá elegir entre 2 y 5), siempre en servidores distintos.
- Reconstrucción automática: al caerse un servidor o un disco, las copias que faltan se rehacen en otros servidores, empezando por los datos con menos copias.
- Compresión de datos (lz4 o zstd) y checksums de punta a punta: cada trozo se verifica al leer y no se entrega un dato que no coincide.
- Scrub (barrido) periódico: lectura profunda programada que detecta y repara corrupción silenciosa usando las otras réplicas.
- Crecer y reemplazar nodos: se agregan servidores o discos y los datos se reparten solos; se puede sacar un servidor viejo y poner uno más grande sin interrumpir el servicio ni bajar nunca del número de copias.
- Cualquier RAID debajo: cada servidor puede tener discos sueltos, un pool ZFS, Espacios de almacenamiento o discos dinámicos; ZFS no es obligatorio. Se pueden mezclar distintos tipos en el mismo conjunto.
- Mezcla Windows y Linux: se prevé que servidores Linux se sumen al mismo conjunto cuando exista la versión para Linux.
- Enlaces duros y bloqueos de archivo entre servidores, para que programas como bases de datos de escritorio funcionen desde varios equipos.
- Con 3 o más servidores, decisión por mayoría: nunca hay dos versiones de la verdad. Con 2 servidores, un modo de espejo donde cada uno puede seguir solo si se corta la conexión y, al volver, el administrador elige cuál versión es la correcta (lo del otro se guarda en una carpeta de conflictos).
- Uniones sin dominio ni Active Directory: los servidores se suman con una dirección IP y una ficha de ingreso de un solo uso, con comunicación cifrada y autenticación mutua.
- Antes de cada cambio se muestra el espacio útil real, el que queda tras una falla y cuántas fallas tolera.

**Importante.** No es un respaldo: borrar o pisar un archivo se replica en todas las copias. Se recomienda mantener respaldos aparte.

### 4.2 Bóveda cifrada

**Qué es.** Varios discos reunidos en un RAID aparte, protegido con una contraseña que definís vos.

**Para qué sirve.** Guardar información muy sensible de modo que sin la contraseña no se pueda leer, aunque alguien se lleve los discos.

**Beneficio.** La contraseña la elegís y la guardás donde quieras. No depende de ningún servicio externo.

**Lo que va a hacer**
- Cifrado simétrico AES-256, considerado resistente a la computación cuántica con los parámetros actuales.
- Derivación de la clave desde la contraseña con Argon2id, pensada para encarecer los ataques de fuerza bruta.
- Llaves y mecanismo de recuperación protegidos con criptografía post-cuántica ML-KEM (Kyber), en modo híbrido (combinada con criptografía clásica).
- Un RAID propio para la bóveda, separado del resto de los discos.
- Advertencia importante: si perdés la contraseña, nadie podrá recuperar los datos. No habrá puerta trasera.

### 4.3 Versión Linux

**Qué es.** Nebula Director para servidores y equipos Linux.

**Lo que va a hacer**
- Paquetes .rpm para AlmaLinux y Rocky Linux.
- Paquetes .deb para Debian y Ubuntu.
- Las mismas funciones centrales de copia verificada, discos, salud y RAID, y participación en la unidad de red distribuida junto con los servidores Windows.

### 4.4 Administración web integrada (estilo Proxmox)

**Qué es.** Una interfaz web incluida en el propio programa para administrar equipos y la unidad de red desde cualquier navegador.

**Lo que va a hacer**
- Funcionar tanto en Windows como en Linux.
- Mostrar el estado de los servidores, discos, pools y réplicas, y permitir operar desde el navegador, de forma parecida a como Proxmox administra sus clústeres.

---

## 5. Preguntas frecuentes

**1. ¿Nebula Director es gratis?**
Sí. Es gratis para instalar y usar, sin versión de prueba ni funciones bloqueadas. Quien quiera colaborar con el proyecto puede hacerlo de forma voluntaria, pero no es necesario.

**2. ¿Dónde lo descargo?**
Desde nebuladirector.com o desde las Releases oficiales de GitHub. Desconfiá de otros sitios: no puedo garantizar que sean el programa original.

**3. ¿Es de código abierto?**
Sí. Es software libre bajo la GPL v3 o posterior y el código está en https://github.com/Reikor-Arg/NebulaDirector.

**4. ¿Qué diferencia tiene con copiar con el Explorador o con robocopy?**
Nebula Director relee cada archivo copiado directamente del disco de destino, sin la caché de Windows, y lo compara con el original. Además maneja rutas muy largas, enlaces, permisos, flujos alternativos, archivos en uso y retoma copias interrumpidas, todo con un informe final.

**5. ¿Puedo clonar el disco donde está Windows y arrancar desde el clon?**
Sí. El Clon de sistema prepara el disco nuevo para arrancar, en modo UEFI o BIOS según corresponda. El disco de arranque actual solo puede ser Origen, nunca Destino.

**6. ¿Puedo clonar a un disco más chico?**
Sí, siempre que los datos usados entren en el disco nuevo. En ese caso la partición se copia a nivel archivos, con sus permisos y enlaces.

**7. ¿Puedo pasar de MBR a GPT o al revés sin perder datos?**
Con el Clon, sí (a MBR solo hasta 2 TiB). En un disco vacío también se puede convertir directamente desde el gestor de particiones.

**8. ¿Puedo pasar mi disco de NTFS a ZFS sin otro disco?**
Sí, con la Conversión en el mismo disco. Se copia con verificación a un espacio temporal, y solo cuando todo coincidió y vos confirmás se borra la partición original. Conviene tener un respaldo, porque durante el proceso los datos están en una sola copia.

**9. ¿Qué pasa si me equivoco de disco?**
Toda operación destructiva exige escribir BORRAR y el número de serie del disco elegido, y el programa revalida que sea el mismo disco justo antes de aplicar. Nunca opera sobre el disco de arranque ni sobre discos en uso por un RAID.

**10. ¿Funciona en Windows Home?**
Sí. En Home no existen los discos dinámicos ni el ReFS común; el programa lo detecta y propone Espacios de almacenamiento y Dev Drive, que sí funcionan.

**11. ¿Funciona en Windows Server?**
Sí, en 2019, 2022 y 2025, probado. Windows Server 2016 requiere actualizar .NET Framework. En Server también están disponibles los discos dinámicos con RAID-5.

**12. ¿ZFS es seguro en Windows?**
El controlador OpenZFS para Windows lo desarrolla un tercero y todavía se considera beta. Nebula Director lo instala con verificación de huella y firma y te lo avisa. Para datos críticos, mantené siempre un respaldo aparte.

**13. ¿La Prueba de superficie puede dañar el disco?**
No. Solo lee; no escribe nada.

**14. ¿Un RAID reemplaza a un respaldo?**
No. Un RAID protege contra la falla de un disco, pero no contra borrados, errores, virus ni desastres. Hacé respaldos.

**15. ¿Cuándo sale la Unidad de red, la Bóveda cifrada, la versión Linux y la administración web?**
Están en desarrollo y no hay fecha comprometida. Las novedades se publican en nebuladirector.com.

**16. ¿Envía mis datos a algún servidor?**
No. El programa trabaja en tu equipo; las únicas conexiones son la descarga verificada del controlador ZFS si elegís usar ZFS.

---

## 6. Material para la web

### 6.1 Títulos y eslóganes propuestos

1. Nebula Director: copiá, cloná y administrá tus discos con la certeza de que todo llegó bien.
2. Cada byte comprobado. Todos tus discos en una sola ventana.
3. Del clon a la nube de servidores: un solo programa para tus discos.
4. Tus discos, bajo control. Gratis.
5. Copiá sin miedo. Verificado de verdad.

### 6.2 Meta description (155 caracteres)

Nebula Director: copiá y cloná discos con verificación real, administrá particiones, ZFS y RAID en Windows y Server. Gratis, seguro y todo en uno.

### 6.3 Palabras clave SEO (30)

Español
1. copiar disco con verificación
2. clonar disco duro Windows
3. clonar SSD gratis
4. administrador de particiones gratis
5. migrar Windows a SSD
6. copia de archivos rutas largas
7. verificar copia de archivos hash
8. salud de disco SMART
9. prueba de superficie de disco
10. ZFS en Windows
11. crear RAID en Windows
12. Espacios de almacenamiento Windows
13. achicar partición de Windows
14. convertir MBR a GPT sin perder datos
15. Dev Drive ReFS

English
16. disk clone software Windows
17. verified file copy
18. disk cloning with verification
19. free partition manager
20. migrate Windows to SSD
21. SMART disk health monitor
22. disk surface test
23. ZFS on Windows
24. software RAID Windows Server
25. Storage Spaces manager
26. shrink Windows partition
27. convert MBR to GPT without data loss
28. distributed storage Windows servers
29. encrypted vault post-quantum
30. Windows Server disk management tool

### 6.4 Capturas recomendadas (10)

Las capturas existentes muestran todavía el nombre anterior del programa en la barra de título y en la barra superior (incluye botones de donación y de estrella en un repositorio que ya no corresponden al nuevo modelo). Antes de publicarlas hay que volver a tomarlas con la marca Nebula Director y sin esos botones. Los números de serie y modelos que aparecen son de máquinas de prueba.

1. `02-1280x800-particion-elegida.png`: ventana principal en español. Barra de herramientas con Copiar, Clonar, Particiones, Salud, ZFS / RAID y Superficie; tabla de discos con particiones; mapa de discos a escala con espacio sin asignar y particiones ZFS.
2. `05-1280x800-ingles.png`: la misma ventana principal en inglés, con una partición sin asignar elegida. Sirve para mostrar el soporte bilingüe.
3. `83-1366x768-salud-atributos.png`: panel de salud de un disco SATA en estado "Malo" (rojo), temperatura 58 °C y tabla de atributos SMART con el atributo de sectores reasignados marcado como falla.
4. `53-salud-nvme.png`: panel de salud de un disco NVMe en estado "Bueno" (verde), temperatura 39 °C y datos del registro NVMe (reserva, vida usada, unidades leídas y escritas).
5. `62-superficie-sana.png`: Prueba de superficie terminada sin problemas, con la cuadrícula completa en verde y las leyendas Leído bien, Lento, Ilegible y Pendiente.
6. `81-raid-zfs-elegido.png`: asistente Crear RAID con ZFS espejo, nombre del pool, letra y lista de discos; los discos de arranque aparecen bloqueados con el motivo.
7. `89-raid-plan-espacio-footprint.png`: plan de un Espacio de almacenamiento en espejo con la capacidad útil estimada, los avisos y los campos de confirmación (escribir BORRAR y las series de los discos).
8. `105-conv-plan-zfs.png`: plan de la Conversión de una partición NTFS a ZFS con compresión lz4: los ocho pasos y los avisos antes de aplicar.
9. `111-conv-confirmar-borrado-tras-verificar.png`: pantalla de confirmación del borrado de la partición original después de copiar y verificar, con la opción "Revertir sin borrar" y los campos BORRAR y serie del disco.
10. `76-achicar-windows-completo.png`: asistente Achicar Windows y crear una partición, con el control deslizante de tamaño y las opciones opcionales con su explicación de qué hace cada una y cómo se revierte.

Otras que quedaron en reserva: `10-op-crear.png` (diálogo Crear partición con deslizador de tamaño, sistema de archivos, etiqueta y letra), `server-2022.png` y las demás capturas de Windows Server en la misma carpeta (no las revisé una por una), y la serie `100` a `113` (conversión paso a paso).
