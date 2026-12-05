---
status: planned
created: 2026-12-05
priority: medium
created_at: 2026-12-05T22:25:02.869622861Z
updated_at: 2026-12-05T22:25:02.869622861Z
---

# Reconocer los backends oficiales de escritorio y advertir compatibilidad sin bloquear

## Overview

Entrega de [M6](../../docs/milestones/M6-multiplataforma.md). Reglas: [plataforma y compatibilidad](../../docs/design/servidores.md#plataforma-y-compatibilidad).

## Plan

- [ ] Interpretar los artefactos oficiales de Windows, Linux y macOS (x64/arm64) y sus bibliotecas acompañantes; fuera Android, Snapdragon, s390x/zDNN, `xcframework` y `ui`.
- [ ] Definir las familias nuevas (ROCm, SYCL, OpenVINO, macOS) y su prioridad en la selección automática.
- [ ] Hardware incompatible advierte y sugiere, sin bloquear.
- [ ] Otra plataforma rechazada salvo `--force`; marca persistida y advertencia en cada inicio.

## Test

- Pruebas con nombres reales de un release oficial; casos de compatibilidad y forzado.