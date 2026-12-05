---
status: complete
created: 2026-12-05
priority: medium
created_at: 2026-12-05T22:25:02.869622861Z
updated_at: 2026-12-05T23:35:35.122758659Z
completed_at: 2026-12-05T23:35:35.122758659Z
transitions:
- status: in-progress
  at: 2026-12-05T22:25:50.192139215Z
- status: complete
  at: 2026-12-05T23:35:35.122758659Z
---

# Reconocer los backends oficiales de escritorio y advertir compatibilidad sin bloquear

## Overview

Entrega de [M6](../../docs/milestones/M6-multiplataforma.md). Reglas: [plataforma y compatibilidad](../../docs/design/servidores.md#plataforma-y-compatibilidad).

## Plan

- [x] Interpretar los artefactos oficiales de Windows, Linux y macOS (x64/arm64) y sus bibliotecas acompañantes; fuera Android, Snapdragon, s390x/zDNN, `xcframework` y `ui`.
- [x] Definir las familias nuevas (`metal`, `sycl`, `sycl-fp16`, `sycl-fp32`, `opencl-adreno`, `rocm@N`, `openvino@N`). Las que Coquena no sabe comprobar se ofrecen con compatibilidad desconocida y nunca se eligen en forma automática.
- [x] Hardware incompatible advierte y sugiere, sin bloquear.
- [x] Otra plataforma rechazada salvo `--force` (con `--platform <so-arq>` para elegirla); advertencia en cada uso de una instalación de otra plataforma.
- [x] Verificación de punta a punta de `--force`, `--platform` y la advertencia al usar una instalación forzada: aprobada sin ella por decisión del autor y traspasada a [108](../108-m6-release-0-7-0/README.md).

## Test

- Ejecutadas en Linux: `Backend` (catálogo con los 38 nombres reales de un release oficial, compatibilidad y forzado), `Help`, `Contract`, `Cli`, `BackendUpgrade`, `ExternalBackend` y `ModelUpgrade`. La suite completa falla en Linux en las mismas 26 suites que antes de esta tarjeta; ver [106](../106-m6-linux/README.md).
- Sin ejecutar: `ScopedBackend` no puede correr en Linux (la identidad de proyecto sólo existe en Windows), así que el camino con ámbito no tiene prueba ejecutada ni se corrió la suite en Windows. El autor aprobó la tarjeta así para no detener el desarrollo; lo pendiente se verifica en 108 y, si algo falla, se corrige en el momento o allí.

## Notes

- La plataforma de un backend instalado queda en su selección (`backendSelection.platform`); `backend list` en texto todavía no la muestra, sólo `--json`.
- `upgrade` y reanudar desde la TUI una descarga forzada de otra plataforma siguen exigiendo `--force`, que esos caminos no ofrecen. Volver a descargar desde un lock una instalación forzada ausente tampoco está cubierto.
