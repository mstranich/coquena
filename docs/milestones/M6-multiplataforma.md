# M6 — Multiplataforma

**Estado:** en planificación; se entrega en la serie 0.7.x. **Depende de:** [M5](M5-rendimiento.md).

## Objetivo

Que cualquier persona pueda descargar Coquena y probar con su propio hardware
cualquier backend oficial de llama.cpp publicado para su plataforma. Coquena
garantiza descargar, verificar, instalar y lanzar ese backend; no garantiza que
funcione en ese hardware: averiguarlo es justamente el aporte de quien prueba.

## Compromiso de la versión 0.7.0

- **Linux x64 soportado.** Se valida en una distribución rolling (CachyOS) con GPU
  AMD: variantes CPU y Vulkan obligatorias, ROCm a comprobar. Otras distribuciones
  y GPUs se esperan funcionales y se invita a reportar resultados.
- **macOS experimental.** Compila con Native AOT, ofrece e instala el backend
  oficial de macOS y pasa una prueba de humo en CI. No se declara soportado
  hasta una prueba en un equipo real. Si no está listo cuando Linux lo esté,
  la 0.7.0 sale sin él y macOS llega en una 0.7.x posterior.
- **linux-arm64:** se compila, sin validación propia.
- Windows conserva su soporte actual.

El anuncio describe lo probado y lo que no: soporte en Linux x64 probado en
CachyOS con AMD, otras distribuciones y GPUs buscan reportes, macOS experimental.

## Criterios de producto

Reglas canónicas: [backend seleccionado ausente](../design/servidores.md#backend-seleccionado-ausente)
y [comando backend](../design/comandos.md#backend).

- El catálogo reconoce los artefactos oficiales de escritorio de todas las
  plataformas publicadas (Windows, Linux y macOS; x64 y arm64), sus variantes y
  sus bibliotecas acompañantes. El nombre del sistema donde se compiló un artefacto
  (por ejemplo `ubuntu`) es procedencia, no la plataforma: un build `ubuntu-x64`
  es candidato en cualquier Linux x64, con compatibilidad de distribución desconocida.
- Otra plataforma se rechaza; con `--force` se descarga, verifica y puede lanzarse,
  marcada como de otra plataforma y advertida en cada inicio.
- Hardware potencialmente incompatible advierte y sugiere, sin bloquear.
- Fuera de alcance: Android, Snapdragon, s390x/zDNN, `xcframework` y `ui`.

## Entregas

Un commit por tarjeta:

1. [105](../../specs/105-m6-catalogo-y-compatibilidad/README.md): catálogo de
   artefactos de escritorio y reglas de compatibilidad.
2. [106](../../specs/106-m6-linux/README.md): instalación y ejecución en Linux.
3. [107](../../specs/107-m6-macos-experimental/README.md): macOS experimental;
   no bloquea la versión.
4. [108](../../specs/108-m6-release-0-7-0/README.md): publicación de la 0.7.0.

## Decisiones abiertas

- Nombre de la familia del backend de macOS (`metal` o `cpu`): se resuelve con la
  evidencia de los artefactos al definir el catálogo.
- Portabilidad de recetas y lock entre plataformas: si una familia como `vulkan`
  se resuelve al artefacto de cada plataforma y si el lock debe registrar la
  plataforma de quien lo generó. Requiere revisar el contenido actual del lock.

## Posibilidades fuera de M6

Sin compromiso: comando de reporte de compatibilidad anonimizado para
colaboradores, telemetría de GPU AMD vía sysfs, métricas en macOS, Homebrew
y validación de variantes no probadas.
