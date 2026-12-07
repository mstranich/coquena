---
status: in-progress
created: 2026-12-05
priority: medium
depends_on:
- '106'
created_at: 2026-12-05T22:25:03.007683636Z
updated_at: 2026-12-07T20:47:22.906284200Z
transitions:
- status: in-progress
  at: 2026-12-07T20:47:22.906284200Z
---
# Publicar la versión 0.7.0

## Overview

Cierre de la 0.7.0 de [M6](../../docs/milestones/M6-multiplataforma.md).

## Decisiones

- Bloquean la release: win-x64, linux-x64 y osx-arm64. linux-arm64 y osx-x64 se
  publican si pasan, sin bloquear.
- Cada binario nativo de Linux y macOS pasa en CI la prueba de servicio supervisado
  (`.github/scripts/service-smoke.sh`): backend oficial, modelo mínimo, chat y parada.
- macOS se anuncia como soporte básico.

## Plan

- [x] Linux y macOS sin tolerancia a fallos en la release; linux-arm64 y osx-x64 agregados.
- [x] Prueba de servicio compartida entre `macos.yml` y la release.
- [x] README, notas de la release y guía con la instalación por tarball y el alcance probado.
- [x] Versión 0.7.0 en el proyecto.
- [ ] Prerelease de prueba (`v0.7.0-rc.1`) con todos los runners en verde.
- [ ] Verificar lo heredado de [105](../105-m6-catalogo-y-compatibilidad/README.md): suite completa en Windows (CI) y `ScopedBackend` con `--force`, `--platform` y la advertencia al usar una instalación de otra plataforma; sin ese resultado no se publica.
- [ ] Suite completa, publicación AOT win-x64 y prueba de humo local.
- [ ] Tag `v0.7.0`.
