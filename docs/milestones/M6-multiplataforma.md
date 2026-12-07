# M6 — Multiplataforma

**Estado:** completo; se entrega en la serie 0.7.x. **Depende de:** [M5](M5-rendimiento.md).

## Objetivo

Que cualquier persona pueda descargar Coquena y probar con su propio hardware
cualquier backend oficial de llama.cpp publicado para su plataforma. Coquena
garantiza descargar, verificar, instalar y lanzar ese backend; no garantiza que
funcione en ese hardware: averiguarlo es justamente el aporte de quien prueba.

## Compromiso de la versión 0.7.0

- **Linux x64 soportado.** Se valida en una distribución rolling (CachyOS) con GPU
  AMD: variantes CPU y Vulkan obligatorias, ROCm a comprobar. Otras distribuciones
  y GPUs se esperan funcionales y se invita a reportar resultados.
- **macOS soportado como Linux.** Descarga, verifica, instala, lanza y supervisa
  el backend oficial de macOS, con observación de servicios, logs y TUI. Se valida
  en macOS x64 (máquina virtual) y con una prueba de servicio arm64 en CI; sin un
  equipo real se anuncia como soporte básico. Se publican osx-arm64 y osx-x64.
- **linux-arm64:** se compila y pasa la prueba de servicio en CI, sin otra validación.
- Windows conserva su soporte actual.

El anuncio describe lo probado y lo que no: soporte en Linux x64 probado en
CachyOS con AMD, otras distribuciones y GPUs buscan reportes, macOS con soporte básico.

## Criterios de producto

Reglas canónicas: [backend seleccionado ausente](../design/servidores.md#backend-seleccionado-ausente)
y [comando backend](../design/comandos.md#backend).

- El catálogo reconoce los artefactos oficiales de escritorio de todas las
  plataformas publicadas (Windows, Linux y macOS; x64 y arm64), sus variantes y
  sus bibliotecas acompañantes. El nombre del sistema donde se compiló un artefacto
  (por ejemplo `ubuntu`) es procedencia, no la plataforma: un build `ubuntu-x64`
  es candidato en cualquier Linux x64, con compatibilidad de distribución desconocida.
- Otra plataforma se rechaza; con `--force` se descarga, verifica e instala sin
  iniciarse, y puede lanzarse,
  marcada como de otra plataforma y advertida en cada inicio.
- Hardware potencialmente incompatible advierte y sugiere, sin bloquear.
- Fuera de alcance: Android, Snapdragon, s390x/zDNN, `xcframework` y `ui`.

## Entregas

Un commit por tarjeta:

1. [105](../../specs/105-m6-catalogo-y-compatibilidad/README.md): catálogo de
   artefactos de escritorio y reglas de compatibilidad.
2. [106](../../specs/106-m6-linux/README.md): instalación y ejecución en Linux.
3. [107](../../specs/107-m6-macos/README.md): instalación y ejecución
   en macOS; al completarla, M6 queda cerrado.
4. [108](../../specs/108-m6-release-0-7-0/README.md): publicación de la 0.7.0.

## Decisiones abiertas

- Portabilidad de recetas y lock entre plataformas: si una familia como `vulkan`
  se resuelve al artefacto de cada plataforma y si el lock debe registrar la
  plataforma de quien lo generó. Requiere revisar el contenido actual del lock.

## Posibilidades fuera de M6

Sin compromiso: comando de reporte de compatibilidad anonimizado para
colaboradores, telemetría de GPU AMD vía sysfs, Homebrew
y validación de variantes no probadas.
