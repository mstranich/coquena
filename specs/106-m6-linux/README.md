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

## Auditoría inicial (suite completa en Linux)

Antes de [105](../105-m6-catalogo-y-compatibilidad/README.md) fallan 26 de 44 suites; 105 no agregó fallas. Causas observadas:

- `PhysicalDirectory` (identidad de proyecto, eliminación de archivos) sólo existe en Windows y lanza `PlatformNotSupportedException`; cualquier prueba o flujo con proyectos falla (`ScopedBackend`, `Combination`, `ProjectPersistence`, `Recipe*`, `Scoped*`).
- Varias pruebas fijan rutas `D:\tmp\...` y esperan un `COQUENA_HOME` absoluto de Windows: en Linux crean carpetas sueltas en el directorio de trabajo.
- El bloqueo de escritura (`.writer.lock`) se comparte distinto en Unix: `The process cannot access the file ... .writer.lock`.
- Las descargas guardan los archivos como `archives/{i}.zip` y la validación sólo extrae ZIP; los builds de Linux y macOS son `tar.gz`.
- La instalación exige `llama-server.exe` como archivo requerido (`ScopedBackends.DownloadAsync`).
- El sondeo de hardware devuelve `unknown` para CUDA y Vulkan fuera de Windows: la selección automática elegiría CPU aun con GPU.
- `LinuxSystemMetrics` ya existe para CPU y RAM; falta GPU.

Este listado es el alcance real de esta tarjeta y condiciona su estimación.

## Test

- En un equipo Linux con GPU AMD: CPU y Vulkan sirviendo un modelo; ROCm a comprobar.