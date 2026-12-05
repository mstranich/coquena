---
status: planned
created: 2026-12-05
priority: medium
depends_on:
- '106'
created_at: 2026-12-05T22:25:03.007683636Z
updated_at: 2026-12-05T22:25:03.007683636Z
---

# Publicar la versión 0.7.0

## Overview

Cierre de la 0.7.0 de [M6](../../docs/milestones/M6-multiplataforma.md).

## Plan

- [ ] CI de Linux sin tolerancia a fallos.
- [ ] README con el anuncio acordado e instalación por tarball.
- [ ] Guía de usuario actualizada.
- [ ] Suite completa, publicación AOT y prueba de humo.
- [ ] Verificar lo heredado de [105](../105-m6-catalogo-y-compatibilidad/README.md): suite completa en Windows (CI) y `ScopedBackend` con `--force`, `--platform` y la advertencia al usar una instalación de otra plataforma; sin ese resultado no se publica.