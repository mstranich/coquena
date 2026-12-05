---
status: planned
created: 2026-12-05
priority: medium
depends_on:
- '105'
created_at: 2026-12-05T22:25:02.913734296Z
updated_at: 2026-12-05T22:25:02.913734296Z
---

# Instalar y ejecutar backends oficiales en Linux

## Overview

Entrega de [M6](../../docs/milestones/M6-multiplataforma.md): Linux x64 soportado.

## Plan

- [ ] Suite y publicación Native AOT en Linux; corregir supuestos propios de Windows (procesos, señales, rutas, bloqueos, permisos).
- [ ] Extracción tar.gz con enlaces simbólicos, permisos y contención de rutas.
- [ ] Sondeo básico de hardware en Linux.

## Test

- En un equipo Linux con GPU AMD: CPU y Vulkan sirviendo un modelo; ROCm a comprobar.