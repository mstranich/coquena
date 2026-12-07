---
status: complete
created: 2026-12-05
priority: medium
depends_on:
- '106'
created_at: 2026-12-05T22:25:02.963309075Z
updated_at: 2026-12-07T20:20:53.046649300Z
completed_at: 2026-12-07T20:20:53.046649300Z
transitions:
- status: in-progress
  at: 2026-12-06T02:56:35.037582637Z
- status: complete
  at: 2026-12-07T20:20:53.046649300Z
---
# Instalar y ejecutar backends oficiales en macOS

## Overview

Entrega de [M6](../../docs/milestones/M6-multiplataforma.md): Coquena funciona en macOS como en Linux ([106](../106-m6-linux/README.md)), en x64 y arm64, y se publica como experimental. Completar esta tarjeta cierra M6.

## Plan

- [x] Publicación AOT osx-arm64: ya la hace `release.yml` (no bloquea la release) y la repite [macos.yml](../../.github/workflows/macos.yml).
- [x] Aviso de estado experimental: notas de la release y mensaje claro al intentar iniciar un servidor.
- [x] Identidad de directorio en macOS x64: `stat` devuelve allí la estructura de inodo de 32 bits; se lee `stat$INODE64`.
- [x] Lanzar y supervisar servidores en macOS: sesión propia (`posix_spawn` con `POSIX_SPAWN_SETSID`, porque macOS no trae el comando `setsid`), fin de proceso con `kqueue`/`NOTE_EXIT`, identidad, grupo, puertos y métricas con `libproc` (`proc_pidpath`, `proc_pidinfo`, `proc_pidfdinfo`, `proc_pid_rusage`) y `KERN_PROCARGS2`.
- [x] Sondeo de hardware en macOS: CPU y RAM con `sysctl`; métricas del sistema con `host_statistics`.
- [x] Observación de servicios, `ps`, logs y TUI con un servicio real: chat «hola mundo» con `coquena chat`.
- [x] Mensajes de plataforma: los que nombran Windows para indicar que algo no existe en otro sistema pasan a «no está disponible en este sistema»; `PsLinuxServices` nombra Linux cuando se muestra en macOS; `ProjectIdentityRequiresWindows` y `StoragePublicationByIdentityRequiresWindows` no se usan.
- [x] Capacidad de color de la TUI: la paleta RGB se desarma en terminales sin color de 24 bits (la Terminal de macOS); sin color de 24 bits declarado se usa la paleta de 16 colores, y `COQUENA_COLOR` fija el modo. Terminal.Gui 2.5 no emite colores indexados de 256, así que no hay nivel intermedio.
- [x] Prueba de humo en un runner macOS: `macos.yml` publica, sondea el hardware, descarga el backend oficial `metal`, inicia un servicio supervisado, prueba un prompt con `chat --json` y verifica la parada.
- [x] Suite completa en macOS.

## Evidencia

### VM macOS 14 x64 (OSX-KVM, 2026-12-07)

- Binario Native AOT `osx-x64` compilado en la VM (.NET 10.0.403).
- Antes del cambio de `stat`: `backend download` fallaba con `scope-moved` y `scope-identity-conflict`. Después: `backend download --global --version latest --variant cpu` instala `ggml/cpu:b13045` y `backend list` la muestra (salida 0).
- Receta de proyecto con SmolLM2-135M Q8_0: `service self start` y `up --start-service` instalan el backend y fallan con el mensaje de servidor no disponible, como se espera hoy.
- El `llama-server` instalado por Coquena, lanzado a mano con el modelo descargado por Coquena, responde `/v1/chat/completions` («Hola mundo!…», ~139 tokens/s): falta sólo la capa de supervisión.
- TUI por SSH en la Terminal de macOS: colores incorrectos y aviso «La observación de servicios registrados está disponible en Windows».

### Supervisión en macOS (2026-12-07)

Primitivas en [MacProcess.cs](../../src/Coquena/Servers/MacProcess.cs), usadas por [UnixServerProcess.cs](../../src/Coquena/Servers/UnixServerProcess.cs) donde Linux lee `/proc` o usa `pidfd`:

- El backend arranca con `posix_spawn` y `POSIX_SPAWN_SETSID` (macOS no trae el comando `setsid`), con `COQUENA_INSTANCE` en el entorno; un hilo queda en `waitpid` y recoge su salida, como hace .NET con `Process.Start`. Sin esa recogida el proceso terminado quedaba zombi, seguía respondiendo a `kill(pid, 0)` y la suite `ServerRuntime` esperaba para siempre.
- Manejador del proceso: un `kqueue` con `EVFILT_PROC`/`NOTE_EXIT`, que admite `poll` igual que un `pidfd`. Identidad: `proc_pidinfo(PROC_PIDTBSDINFO)` (inicio en microsegundos) y `proc_pidpath`. Grupo y línea de comandos: `proc_listallpids` y `KERN_PROCARGS2`. Puertos en escucha: `proc_pidfdinfo(PROC_PIDFDSOCKETINFO)`. CPU y memoria: `proc_pid_rusage` (`ri_phys_footprint` como memoria privada).
- Offsets de las estructuras medidos con los encabezados del SDK de macOS 14 en la VM; son LP64 e iguales en arm64, pero arm64 no se ejecutó.
- Métricas del sistema en [MacSystemMetrics.cs](../../src/Coquena/Observation/MacSystemMetrics.cs); GPU sin datos (requiere frameworks privados).
- Pruebas en macOS: `/tmp` y `/var` son enlaces a `/private/...` y el almacenamiento gestionado rechaza enlaces en toda la ruta; el ejecutor de pruebas fija `TMPDIR` en la ruta real y la raíz de pruebas es `/private/tmp`.

Evidencia en la VM:

- Suite completa: 43 de 44 suites con 4 en paralelo; `Download` falló en la aserción de pausa por tiempo (cancela a los 180 ms) y pasó tres veces seguidas al correrla sola.
- Native AOT `osx-x64` sin advertencias (24 MB). En una receta de proyecto con SmolLM2-135M Q8_0: `system probe` muestra CPU y 8 GiB de RAM; `up --start-service` inicia el servicio global, publica y carga el preset; `ps` lo muestra vivo (HTTP 200) con CPU y RAM de la máquina y del proceso; `chat hola -p` responde (~89 tokens/s); `logs` muestra la salida del backend; `service stop` hace la parada ordenada sin procesos residuales.
- TUI capturada con `script`: con el perfil de la Terminal de macOS emite sólo colores ANSI de 16 (220 secuencias, ninguna RGB); con `COLORTERM=truecolor` o `COQUENA_COLOR=truecolor`, la paleta RGB.
- Colores: `config tui-colors show|set <auto|16|truecolor>|unset` y un selector en Configuración, que muestra el modo en uso y su origen; `COQUENA_COLOR` tiene prioridad. En 16 colores, tarjetas y botones compartían `DarkGray`; los botones pasan a gris claro con texto negro. Verificado en la Terminal de macOS: Live, log, chat con un servicio real y botones legibles.
- Suite completa en Windows: 44 de 44.

### Runner macOS arm64 de GitHub Actions (2026-12-07)

- La primera ejecución de `macos.yml` falló en `backend download` con `remote-rate-limit`: la API de GitHub sin autenticar comparte el límite por dirección y los runners lo agotan. La consulta de releases usa ahora `GITHUB_TOKEN` si está definida, sólo hacia `api.github.com` ([privacidad](../../docs/design/privacidad.md)).
- Una ejecución quedó cancelada a los 15 min sin runner asignado (capacidad de arm64 de GitHub); relanzada, pasó.
- Ejecución exitosa: Native AOT `osx-arm64`; `system probe` muestra `macos-arm64`, la CPU y la RAM; `backend download --variant metal` instala `ggml/metal`; `up --start-service` con SmolLM2-135M Q8_0 (`n-gpu-layers 0`, el runner es virtual) deja el servicio vivo (HTTP 200); `chat -p --json` devuelve una respuesta no vacía; `service stop` termina sin procesos de `llama-server`.
