---
status: complete
created: 2026-12-05
priority: medium
depends_on:
- '106'
created_at: 2026-12-05T22:25:03.007683636Z
updated_at: 2026-12-07T22:15:46.033761600Z
completed_at: 2026-12-07T22:15:46.033761600Z
transitions:
- status: in-progress
  at: 2026-12-07T20:47:22.906284200Z
- status: complete
  at: 2026-12-07T22:15:46.033761600Z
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
- [x] Prerelease de prueba (`v0.7.0-rc.1`) con todos los runners en verde.
- [x] Verificar lo heredado de [105](../105-m6-catalogo-y-compatibilidad/README.md): suite completa en Windows (44/44, incluida `ScopedBackend`) y `--force --platform linux-x64` de punta a punta en proyecto y global.
- [x] Corrección: un backend de otra plataforma se instala tras verificar sus archivos, sin ejecutar `llama-server --version`, que no puede iniciarse aquí; el rechazo sin `--force` muestra su explicación.
- [x] Publicación AOT win-x64 y prueba de humo (las hace la release).
- [x] Tag `v0.7.0`.

## Evidencia

- Windows: suite completa 44/44 en paralelo.
- `backend download --version latest --variant cpu --platform linux-x64`: sin `--force` se rechaza con la explicación; con `--force` queda instalado en el proyecto y en el ámbito global. Antes de la corrección fallaba con `version-start-failed`.
- Sin comprobar: lanzar una instalación forzada y la advertencia en cada inicio; requiere una receta que la seleccione.
- `v0.7.0-rc.1` (run 47918712385): las cinco plataformas pasaron servicio, chat y parada; `tests` necesitó dos reintentos por pruebas dependientes del tiempo (`Download`, `BackendPublication`).
- `v0.7.0` (run 47929678351): todo en verde al primer intento, incluidos Scoop y winget (omitido sin `WINGET_TOKEN`).
