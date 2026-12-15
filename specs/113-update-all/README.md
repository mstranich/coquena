---
status: complete
created: 2026-12-07
priority: medium
created_at: 2026-12-07T22:30:08.588950200Z
updated_at: 2026-12-15T14:18:36.437407300Z
completed_at: 2026-12-15T14:18:36.437407300Z
transitions:
- status: in-progress
  at: 2026-12-14T20:44:53.289425300Z
- status: complete
  at: 2026-12-15T14:18:36.437407300Z
---
# Actualizar todo: ámbito global y proyectos conocidos

## Overview

Hoy `update` y `upgrade` actúan sobre una combinación o sobre el ámbito global explícito ([comandos](../../docs/design/comandos.md), [actualización](../../docs/design/actualizacion-y-limpieza.md)). Mantener al día una máquina con varios proyectos exige recorrerlos uno por uno. `coquena update --all` (y su `upgrade --all`) consultaría y aplicaría novedades en el ámbito global y en todos los proyectos conocidos de la home.

## Decisiones

- `--all` recorre el ámbito global y todos los proyectos conocidos de la home.
- En cada proyecto se recorren todas las combinaciones ya usadas (registradas), no sólo la predeterminada.
- Proyectos inaccesibles, sin preparar o combinaciones con archivos ausentes se informan y se omiten; un error en una combinación no detiene el resto y el código de salida es 6.
- `upgrade --auto-clean` (con o sin `--all`/`--global`) limpia sin preguntar, como `clean --yes`, los ámbitos cuyo upgrade salió bien. Los pins fijos y los recursos sin preparar no cuentan como fallo.
- `update` consulta la última release en cada ejecución (ignora el intervalo diario), respeta `update-check off`, `COQUENA_NO_UPDATE_CHECK` y `CI`, y no escribe el aviso en `--json`.
- `--all` no admite `--global`, `-f`, `--env-file`, `--project-directory`, `--private` ni `--select`.

## Cuestiones abiertas

- Recursos compartidos: cada combinación descarga lo suyo. En la prueba, un mismo modelo usado por tres combinaciones de dos proyectos se pidió tres veces, incluso dentro de un mismo proyecto.
- Servicios en ejecución: el resumen sólo muestra el aviso general de reinicio, sin indicar qué servicios usarán la versión nueva.

## Plan

- [x] Resolver las decisiones con el autor y reflejar la regla en la documentación funcional.
- [x] `update --all` y `upgrade --all`, con `--json`.
- [x] `upgrade --auto-clean`.
- [x] `update` informa al terminar si hay una versión nueva de Coquena.
- [x] Pruebas con global y varios proyectos, incluidos ausentes e inválidos.
- [x] Guía de usuario: se actualiza al preparar la release con tag, según AGENTS.md.

## Evidencia

- Suite completa de `tests/Coquena.Tests` correcta.
- `BulkUpdateTests`: ámbito global importado, varias combinaciones, proyecto con receta inválida, inaccesible y con archivo de receta ausente, timeout, limpieza posterior y opciones rechazadas.
- `update --all`, `upgrade --all --auto-clean --json` y `upgrade --help` contra una home vacía.
