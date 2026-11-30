---
status: in-progress
created: 2026-11-25
priority: high
created_at: 2026-11-25T17:38:34.348070300Z
updated_at: 2026-11-25T17:40:59.380743200Z
transitions:
- status: in-progress
  at: 2026-11-25T17:40:59.380743200Z
---
# Distribución: releases, Scoop, winget y aviso de versión nueva

## Objetivo

Que cualquiera pueda instalar y actualizar Coquena sin instalar .NET, y que se
entere cuando hay una versión nueva. Las releases van a ser frecuentes (bugs,
optimización y UX), así que publicar no puede requerir pasos manuales.
Coquena no se reemplaza a sí mismo: avisa, y la actualización queda en manos del
usuario o de su gestor de paquetes.

## Alcance

### Workflow de release (GitHub Actions, al crear un tag `v*`)

- Native AOT en su runner propio: `win-x64`, `linux-x64`, `osx-arm64`.
- Paquete portable framework-dependent (`dotnet coquena.dll`), uno solo para
  todas las plataformas, para quien tenga .NET 10.
- Nombres versionados y estables: `coquena-<versión>-<rid>.zip` (o `.tar.gz`
  en Linux/macOS) y `coquena-<versión>-portable.zip`.
- `SHA256SUMS` con todos los assets.
- Tags con sufijo (`v0.6.0-beta.1`) se publican como prerelease.
- Prueba de humo de cada binario en su runner antes de publicar.
- Notas de la release con el comando de cuarentena para macOS:
  `xattr -d com.apple.quarantine coquena`.

### Scoop

- Manifiesto en `bucket/coquena.json` del mismo repositorio, con `checkver` y
  `autoupdate` sobre los assets de la release.
- Instalación: `scoop bucket add coquena <url-del-repo>` y `scoop install coquena`.

### winget

- Manifiesto portable (zip con el `.exe`), validado con `winget validate`.
- Paso del workflow que abre el PR en `microsoft/winget-pkgs` en cada release
  estable (`wingetcreate` o `komac`, con un token como secreto del repositorio).

### Aviso de versión nueva

- Consulta `api.github.com/repos/<owner>/coquena/releases/latest`, sin
  autenticación ni datos del usuario, como máximo una vez por día; guarda fecha
  y versión encontrada en el directorio de Coquena.
- En segundo plano y con timeout corto: sin red o con error, no muestra nada ni
  demora el arranque.
- Ignora prereleases salvo que la versión instalada sea prerelease.
- Mensaje según el origen de la instalación: `scoop update coquena`,
  `winget upgrade coquena`, enlace a la release (descarga manual) o al paquete
  portable.
- TUI: aviso discreto en la barra de estado. CLI: una línea en stderr al final,
  nunca en comandos con salida JSON o para scripts.
- Desactivable por variable de entorno y por configuración.
- Documentar la conexión en [privacidad](../../docs/design/privacidad.md) y la
  instalación/actualización en `docs/user-guide/`.

## Fuera de alcance

- Actualización automática (reemplazo del binario por Coquena).
- Firma de código (Windows y Apple) y tap de Homebrew.

## Aceptación

- Un tag de prueba publica los cuatro artefactos, `SHA256SUMS` y las notas.
- `scoop install` desde el bucket instala y ejecuta el binario AOT.
- Manifiesto de winget validado y PR enviado (la aceptación depende de la
  revisión de Microsoft y no bloquea el cierre).
- Aviso de versión nueva probado con un endpoint simulado: versión nueva, misma
  versión, prerelease, sin red, desactivado y cada origen de instalación.

## Evidencia (2026-11-25)

- `src/Coquena/VersionNotice.cs`: consulta, caché diaria (`version-check.json` en
  COQUENA_HOME), precedencia semver, origen de instalación y texto del aviso.
  CLI: una línea en stderr al final, sólo con stderr en terminal y sin `--json`.
  TUI: un aviso en la página Avisos. `config update-check show|on|off`.
- Suite `VersionNotice` (25 comprobaciones, endpoint simulado): versión nueva,
  caché del día, misma versión, prerelease, sin red, respuesta inválida, timeout,
  desactivado por configuración y directorio inexistente. El runner define
  `COQUENA_NO_UPDATE_CHECK=1`.
- Prueba manual en terminal: consulta real a GitHub con 0.5.0 sin aviso; caché
  simulada con 9.9.9 muestra el aviso en español; `--json` y la variable lo omiten.
- `dotnet publish` AOT win-x64 con `-p:Version=0.6.0-test.1`: `--version` coincide.
  Paquete portable: `dotnet coquena.dll --version` coincide (15 MB).
- Suite completa en verde (44 suites, ~47 s).
- `.github/workflows/release.yml`, `.github/release-notes.md`, `bucket/coquena.json`.

### Linux (WSL Ubuntu 25.10, .NET 10.0.403, administrado)

Linux y macOS se publican como experimentales: Coquena es Windows-first.
`--version`, `--help`, `init`, `system probe` (sin sondeo CUDA/Vulkan) y `ps`
(hardware) funcionan con `COQUENA_HOME` definida. La suite completa falla en 30
suites. `Home.Resolve` sólo leía `USERPROFILE`; ahora usa `HOME` fuera de Windows
y `config`/`ps` funcionan sin `COQUENA_HOME` (Windows sin cambios). Siguen: la identidad de proyectos y la publicación por
identidad lanzan `PlatformNotSupportedException`, los bloqueos `.writer.lock` se
comportan distinto y varias pruebas usan rutas de Windows. AOT linux-x64 sin
probar: falta `clang` en WSL (el runner de GitHub lo trae).

### Workflow en GitHub (2026-11-30)

- `v0.6.0-beta.1`: falló en pruebas por plazos vencidos (BackendPublication,
  ServerRuntime, ProjectPersistence) con 8 suites en paralelo sobre 4 núcleos.
  Sin release.
- `v0.6.0-beta.2` con `--parallel 2`: todos los jobs en verde. AOT win-x64,
  linux-x64 y osx-arm64 con prueba de humo en su runner, portable, prerelease
  publicada con `SHA256SUMS`. Zip win-x64 descargado: checksum coincide,
  `--version` = 0.6.0-beta.2. Scoop y winget omitidos por ser prerelease.

### Release 0.6.0 (2026-11-30)

- `v0.6.0`: el job de macOS quedó sin runner 15 min y fue cancelado; relanzado,
  todos los jobs en verde. El workflow ahora no bloquea la release por Linux o
  macOS (`continue-on-error`, `timeout-minutes: 30`); Windows es obligatorio.
- El job `scoop` hizo el commit `scoop: Coquena 0.6.0` con URL y hash.
- `scoop bucket add coquena <repo>` + `scoop install coquena`: hash verificado,
  shim en `scoop\shims`, `coquena --version` = 0.6.0.
- winget omitido sin `WINGET_TOKEN`.

Falta para cerrar: un tag de prueba que ejecute el workflow (Linux y macOS sin
probar; WSL no tiene .NET), la primera publicación manual en winget
(`wingetcreate new`) y el secreto `WINGET_TOKEN`. El manifiesto de Scoop apunta a
nombres de assets que existen recién desde la primera release con este workflow.

## Pendiente de confirmar al implementar

- Que el AOT compile y pase la prueba de humo en Linux y macOS (sólo se probó
  en win-x64; ver el ajuste de `libonigwrap`).
- Que la TUI funcione en la terminal de macOS (sin Mac propia: runner o amigos).
- Cómo detectar el origen de la instalación (ruta de Scoop, de winget).
