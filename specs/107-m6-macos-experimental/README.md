---
status: in-progress
created: 2026-12-05
priority: medium
depends_on:
- '106'
created_at: 2026-12-05T22:25:02.963309075Z
updated_at: 2026-12-06T02:56:35.037582637Z
transitions:
- status: in-progress
  at: 2026-12-06T02:56:35.037582637Z
---

# Publicar Coquena para macOS como experimental

## Overview

Entrega de [M6](../../docs/milestones/M6-multiplataforma.md). No bloquea la 0.7.0.

## Plan

- [x] Publicación AOT osx-arm64: ya la hace `release.yml` (no bloquea la release) y la repite [macos.yml](../../.github/workflows/macos.yml).
- [ ] Prueba de humo en un runner macOS: `macos.yml` publica, sondea el hardware, descarga el backend oficial `metal` (que ejecuta su versión antes de registrarlo) y lo lista. Escrito, sin ejecutar: falta correrlo desde Actions (workflow_dispatch) con el archivo ya en `main`.
- [x] Aviso de estado experimental: notas de la release y mensaje claro al intentar iniciar un servidor.

## Límite conocido

Lanzar y supervisar servidores usa `pidfd` y `/proc`, que macOS no tiene: allí `Create` falla con un mensaje explícito en vez de arrancar algo que no se pueda supervisar. Supervisión en macOS (kqueue/`proc_pidinfo`) queda fuera de esta tarjeta; M6 sólo promete descargar, verificar e instalar el backend en macOS.