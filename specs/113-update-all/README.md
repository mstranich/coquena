---
status: planned
created: 2026-12-07
priority: medium
created_at: 2026-12-07T22:30:08.588950200Z
updated_at: 2026-12-07T22:30:08.588950200Z
---

# Actualizar todo: ámbito global y proyectos conocidos

## Overview

Hoy `update` y `upgrade` actúan sobre una combinación o sobre el ámbito global explícito ([comandos](../../docs/design/comandos.md), [actualización](../../docs/design/actualizacion-y-limpieza.md)). Mantener al día una máquina con varios proyectos exige recorrerlos uno por uno. `coquena update --all` (y su `upgrade --all`) consultaría y aplicaría novedades en el ámbito global y en todos los proyectos conocidos de la home.

## Decisiones a resolver antes de implementar

- Qué combinaciones recorre en cada proyecto: la predeterminada, las ya usadas (con lock o plan) o todas las declaradas. La regla vigente prohíbe descubrir YAML desconocidos; el registro de proyectos conocidos no es descubrimiento, pero hay que decir qué recetas cuenta.
- Proyectos ausentes, movidos o con receta inválida: se informan y se omiten sin detener el resto.
- Fallo parcial: cada combinación conserva su publicación conjunta; `--all` no es una transacción global. Resumen por proyecto y código de salida cuando alguno falla.
- Recursos compartidos: un backend o modelo usado por varios proyectos se descarga una vez.
- Servicios en ejecución: actualizar no reinicia (regla vigente); decidir si el resumen indica qué servicios usarán la versión nueva al reiniciar.
- Versión nueva de Coquena: `update` consulta también la última release de Coquena y, al terminar, informa si hay una nueva con el comando de actualización del origen de instalación (Scoop, winget, Homebrew, AUR o descarga manual). Decidir si esa consulta ignora el intervalo diario del aviso actual, cómo respeta `update-check off` y `COQUENA_NO_UPDATE_CHECK`, y si aparece en `--json`. El ejecutable no se actualiza: sigue en manos del gestor de paquetes.

## Plan

- [ ] Resolver las decisiones con el autor y reflejar la regla en la documentación funcional.
- [ ] `update --all` y `upgrade --all`, con `--json`.
- [ ] `update` informa al terminar si hay una versión nueva de Coquena.
- [ ] Pruebas con global y varios proyectos, incluidos ausentes e inválidos.
- [ ] Guía de usuario.
