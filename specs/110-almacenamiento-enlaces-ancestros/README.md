---
status: planned
created: 2026-12-07
created_at: 2026-12-07T20:37:59.890917500Z
updated_at: 2026-12-07T20:37:59.890917500Z
---

# Aceptar enlaces por encima de la raíz del almacenamiento gestionado

## Overview

`Home.CheckLinks` ([Home.cs](../../src/Coquena/Storage/Home.cs)) rechaza un enlace o reparse point en cualquier ancestro de la ruta, hasta la raíz del disco. La protección busca que nada dentro del almacenamiento redirija fuera de él (una limpieza no debe borrar archivos ajenos), pero también rechaza enlaces por encima de `COQUENA_HOME`, que no redirigen nada gestionado.

Casos que hoy fallan sin riesgo real:

- macOS: `/tmp`, `/var` y `/etc` son enlaces a `/private/...`; un `COQUENA_HOME` bajo una carpeta temporal se rechaza (las pruebas usan `/private/tmp` y fijan `TMPDIR` por esto).
- Linux: distribuciones atómicas con `/home` → `/var/home` (el `~/.coquena` predeterminado fallaría), homes movidos a otro disco con un symlink, rutas heredadas como `/var/run` → `/run`.
- Windows: perfil o carpeta de trabajo redirigidos con un junction.

Los puntos de montaje no son enlaces y ya se aceptan.

## Plan

- [ ] Resolver la ruta real de la raíz al crear el `Home` y comprobar enlaces sólo desde la raíz hacia abajo, en Windows, Linux y macOS.
- [ ] Revisar los demás usos de `CheckLinks` (por ejemplo `CheckPath` sin ámbito) y los directorios de modelos y backends configurados fuera del home.
- [ ] Pruebas: home bajo un ancestro enlazado aceptado; enlace dentro del árbol gestionado rechazado; en macOS, `/tmp` sin el ajuste de `TMPDIR` del ejecutor.
- [ ] Retirar el ajuste de `TMPDIR` y la raíz `/private/tmp` de las pruebas si dejan de ser necesarios.
- [ ] Documentar la regla en el diseño de almacenamiento.
