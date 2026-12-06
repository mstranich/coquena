---
status: complete
created: 2026-12-05
priority: medium
depends_on:
- '105'
created_at: 2026-12-05T22:25:02.913734296Z
updated_at: 2026-12-06T01:25:29.529579436Z
completed_at: 2026-12-06T01:25:29.529579436Z
transitions:
- status: in-progress
  at: 2026-12-05T23:51:41.576798039Z
- status: complete
  at: 2026-12-06T01:25:29.529579436Z
---

# Instalar y ejecutar backends oficiales en Linux

## Overview

Entrega de [M6](../../docs/milestones/M6-multiplataforma.md): Linux x64 soportado.

## Plan

- [x] Suite y publicación Native AOT en Linux; corregir supuestos propios de Windows (procesos, señales, rutas, bloqueos, permisos).
- [x] Extracción tar.gz con enlaces simbólicos, permisos y contención de rutas.
- [x] Sondeo básico de hardware en Linux.
- [x] Supervisión de procesos en Linux (alcance hallado al implementar, ver abajo).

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

## Alcance hallado al implementar

La auditoría inicial no incluía lanzar el servidor: toda la supervisión de procesos (identidad, grupo, parada ordenada, puertos en escucha, métricas) era sólo de Windows. Se resolvió en [UnixServerProcess.cs](../../src/Coquena/Servers/UnixServerProcess.cs):

- El backend arranca en su propia sesión (`setsid`) con `COQUENA_INSTANCE=<id>` en el entorno, que heredan sus hijos; el grupo es el conjunto de procesos vivos con ese id (equivale al trabajo con nombre de Windows) y sobrevive aunque el proceso raíz termine.
- Un `pidfd` es el manejador que se conserva al verificar y actuar, de modo que un PID reutilizado nunca se selecciona. Identidad: tiempo de inicio de `/proc/<pid>/stat` y ejecutable de `/proc/<pid>/exe`.
- Parada ordenada con `SIGINT` (el Ctrl+C de una terminal), forzada con `SIGKILL` al grupo; puertos en escucha desde `/proc/net/tcp*` y sockets de los miembros; CPU y memoria desde `/proc`.
- Un backend sin activar no sobrevive a su dueño, como el trabajo de preparación de Windows.
- Límites conocidos: un proceso que cambia su propia sesión y entorno escaparía del grupo; macOS no tiene `pidfd` ni `/proc` (tarjeta 107).

Otros cambios: identidad de directorio y borrado con `stat`; `tar.gz` sin enlaces (un enlace simbólico se materializa como copia del archivo al que apunta, dentro del archivo y sin salir de él), con permisos conservados y sin la carpeta contenedora; el ejecutable se llama `llama-server` fuera de Windows; los permisos de ejecución se conservan al copiar o mover un backend; el bloqueo exclusivo del ejecutor de descargas usa `FileShare.None` en Unix; los nombres con `<>:"|?*` se rechazan en cualquier sistema porque un directorio de datos puede viajar entre ellos; sondeo de CPU, RAM, CUDA y Vulkan por las bibliotecas del sistema.

## Evidencia

- Suite completa en este equipo (CachyOS, GPU AMD RX 9060 XT): 44 de 44 suites, dos corridas seguidas. Antes de esta tarjeta fallaban 26.
- Las pruebas que dependen de bloqueos obligatorios de archivos de Windows (un lector que impide mover o borrar) usan un directorio de sólo lectura en Unix cuando el efecto se puede reproducir, y se omiten cuando no (reintentos y retroceso de publicación de backend, bloqueo por archivo individual en la eliminación de recursos, mayúsculas/minúsculas y unidades de disco). Esos comportamientos siguen cubiertos sólo en Windows.
- Publicación Native AOT `linux-x64` sin advertencias (24 MB) y prueba de humo del binario publicado: `backend download` de CPU, `up --start-service` con Qwen2.5-0.5B, respuesta de `/v1/chat/completions`, `ps` y `service stop` sin procesos residuales.
- CPU: receta con `publish-to: self` y `variant: cpu` sirve Qwen2.5-0.5B (binario publicado). Vulkan (RADV, RX 9060): la selección automática de `up` elige `vulkan` y sirve el modelo con uso de VRAM. CUDA no aplica en este equipo.
- ROCm: no se comprobó; no se descargó ni se ejecutó ninguna variante `rocm`.

## Test

- En un equipo Linux con GPU AMD: CPU y Vulkan sirviendo un modelo; ROCm a comprobar.