# TrueCopyClone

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
