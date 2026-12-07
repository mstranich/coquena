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

# Instalar y ejecutar backends oficiales en macOS

## Overview

Entrega de [M6](../../docs/milestones/M6-multiplataforma.md): Coquena funciona en macOS como en Linux ([106](../106-m6-linux/README.md)), en x64 y arm64, y se publica como experimental. Completar esta tarjeta cierra M6.

## Plan

- [x] Publicación AOT osx-arm64: ya la hace `release.yml` (no bloquea la release) y la repite [macos.yml](../../.github/workflows/macos.yml).
- [x] Aviso de estado experimental: notas de la release y mensaje claro al intentar iniciar un servidor.
- [x] Identidad de directorio en macOS x64: `stat` devuelve allí la estructura de inodo de 32 bits; se lee `stat$INODE64`.
- [ ] Lanzar y supervisar servidores en macOS: sesión propia (`posix_spawn` con `POSIX_SPAWN_SETSID`, porque macOS no trae el comando `setsid`), fin de proceso con `kqueue`/`NOTE_EXIT`, identidad, grupo, puertos y métricas con `libproc` (`proc_pidpath`, `proc_pidinfo`, `proc_pidfdinfo`, `proc_pid_rusage`) y `KERN_PROCARGS2`.
- [ ] Sondeo de hardware en macOS: CPU y RAM con `sysctl`; hoy salen como desconocidos porque se lee `/proc`.
- [ ] Observación de servicios, `ps`, logs y TUI con un servicio real: chat «hola mundo» con `coquena chat`.
- [ ] Mensajes de plataforma: los que nombran Windows para indicar que algo no existe en otro sistema pasan a «no está disponible en este sistema»; `PsLinuxServices` nombra Linux cuando se muestra en macOS; `ProjectIdentityRequiresWindows` y `StoragePublicationByIdentityRequiresWindows` no se usan.
- [ ] Capacidad de color de la TUI: la paleta RGB se desarma en terminales sin color de 24 bits (la Terminal de macOS); elegir 24 bits, 256 o 16 colores según la terminal, con opción para forzarlo.
- [ ] Prueba de humo en un runner macOS: `macos.yml` publica, sondea el hardware, descarga el backend oficial `metal` y lo lista. Escrito, sin ejecutar: falta correrlo desde Actions (workflow_dispatch).
- [ ] Suite completa en macOS.

## Evidencia

### VM macOS 14 x64 (OSX-KVM, 2026-12-07)

- Binario Native AOT `osx-x64` compilado en la VM (.NET 10.0.403).
- Antes del cambio de `stat`: `backend download` fallaba con `scope-moved` y `scope-identity-conflict`. Después: `backend download --global --version latest --variant cpu` instala `ggml/cpu:b13045` y `backend list` la muestra (salida 0).
- Receta de proyecto con SmolLM2-135M Q8_0: `service self start` y `up --start-service` instalan el backend y fallan con el mensaje de servidor no disponible, como se espera hoy.
- El `llama-server` instalado por Coquena, lanzado a mano con el modelo descargado por Coquena, responde `/v1/chat/completions` («Hola mundo!…», ~139 tokens/s): falta sólo la capa de supervisión.
- TUI por SSH en la Terminal de macOS: colores incorrectos y aviso «La observación de servicios registrados está disponible en Windows».
