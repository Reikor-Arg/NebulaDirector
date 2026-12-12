# Nebula Director

Programa para pasar el contenido de un disco a otro sin perder nada y comprobando que cada byte llegó bien.

## Lenguaje

**Origen**:
El disco o volumen del que se lee.
_Evitar_: fuente, source

**Destino**:
El disco o volumen en el que se escribe.
_Evitar_: target

**Copia**:
Pasar los archivos del **Origen** al **Destino** uno por uno, respetando la estructura de carpetas.
_Evitar_: backup, sincronización

**Clon**:
Pasar sector por sector un disco de datos entero del **Origen** al **Destino**, con particiones incluidas.
_Evitar_: imagen, copia exacta

**Clon de sistema**:
Un **Clon** del disco desde el que arranca Windows, hecho de modo que el **Destino** también arranque.
_Evitar_: clon de C:, migración de SO

**Verificación**:
Releer del **Destino** directamente del disco, sin pasar por la caché de Windows, lo que se escribió en una **Copia** o un **Clon**, y comprobar que es idéntico al **Origen**.
_Evitar_: chequeo, validación, comparación

**Chequeo de salud**:
Revisión del estado de los dos discos antes de empezar (SMART), más el registro de los errores de lectura del **Origen** y de escritura del **Destino** que aparezcan durante una **Copia** o un **Clon**.
_Evitar_: health check, diagnóstico

**Instantánea**:
Foto congelada del **Origen** en un momento dado, tomada con Volume Shadow Copy, de la que se lee durante una **Copia** o un **Clon**, para que lo que está en uso también se pase consistente.
_Evitar_: snapshot, shadow copy

**Conflicto**:
Un archivo que ya existe en el **Destino** con el mismo nombre que uno del **Origen** pero con distinto contenido (hash distinto). Si el hash coincide, no es un conflicto: el archivo se saltea.
_Evitar_: duplicado, colisión

**Informe**:
Resumen final de una **Copia** o un **Clon**: lo que quedó bien, lo que falló y lo que se salteó, cada cosa con su motivo.
_Evitar_: log, reporte

**Operación de disco**:
Cambio sobre la estructura de un disco (crear, borrar o formatear una partición, cambiar letra, etiqueta o tamaño, convertir MBR/GPT, inicializar, limpiar). Se aplica al momento, previa confirmación; las destructivas piden escribir `BORRAR`.
_Evitar_: tarea, trabajo en cola

**Mapa de discos**:
Dibujo de cada disco con sus particiones y su **Espacio sin asignar**, a escala, en la ventana principal.
_Evitar_: layout, esquema

**Asistente**:
Secuencia guiada de pasos de la ventana para una acción larga (Copia, Clon, RAID, Conversión).
_Evitar_: wizard

**Espacio sin asignar**:
Tramo de un disco que no pertenece a ninguna partición (sin contar el primer y el último MiB, reservados para las tablas).
_Evitar_: espacio libre (eso es dentro de un volumen)

**Prueba de superficie**:
Lectura completa del disco, sin escribir nada, para encontrar sectores ilegibles o lentos y dibujar un mapa de bloques.
_Evitar_: scan de disco, badblocks

**Atributo SMART**:
Contador que informa el propio disco (id, nombre, valor actual, peor valor, umbral y valor crudo). En NVMe es el log de salud 0x02.
_Evitar_: parámetro, métrica

**Pool**:
Conjunto de discos o particiones que se usan juntos como un solo almacenamiento: un pool ZFS o un **Espacio de almacenamiento**.
_Evitar_: grupo, array

**Conversión**:
Cambiar en el mismo disco el sistema de archivos de una partición (NTFS a ZFS, **Dev Drive** o ReFS) conservando los datos, con **Copia** y **Verificación** de por medio.
_Evitar_: migración, formateo

**Dev Drive**:
Volumen ReFS de Windows pensado para desarrollo (carpetas con muchos archivos chicos); necesita un disco de al menos 60 GB.
_Evitar_: disco de desarrollo

**Espacio de almacenamiento**:
Función de Windows (Storage Spaces) que junta discos en un **Pool** y crea discos virtuales Simple, Espejo o Paridad.
_Evitar_: RAID de Windows

**Disco dinámico**:
Disco con el formato LDM de Windows, que permite volúmenes distribuidos (spanned) o seccionados (striped). No está en Windows Home. Nebula Director no opera sobre uno existente.
_Evitar_: disco avanzado

**Identidad del disco**:
Modelo, serie, UniqueId y tamaño de un disco, que se vuelven a comprobar justo antes de cualquier operación para estar seguros de que el número sigue siendo el mismo disco.
_Evitar_: ID, número de disco
