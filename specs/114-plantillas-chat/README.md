---
status: complete
created: 2026-12-09
priority: medium
created_at: 2026-12-09T14:14:29.643049500Z
updated_at: 2026-12-09T22:33:56.087333500Z
completed_at: 2026-12-09T22:33:56.087333500Z
transitions:
- status: in-progress
  at: 2026-12-09T15:31:54.329742Z
- status: complete
  at: 2026-12-09T22:33:56.087333500Z
---
# Plantillas de chat como recurso gestionado

## Overview

La plantilla Jinja embebida en un GGUF define cómo se arma el prompt. Algunas plantillas oficiales penalizan a los arneses: la de Qwen4 escribe `Reasoning effort is set to <nivel>.` en el bloque `system`, así que cambiar de esfuerzo entre turnos altera los primeros tokens y llama.cpp recalcula todo el prefijo (en una sesión de 161k tokens, unos 20 minutos de prefill; los modelos híbridos con atención lineal no se recuperan con `--cache-reuse`). Es el mismo problema de [Unsloth #9037](https://github.com/unslothai/unsloth/issues/9037), que [Qwen-Sharp-Chat-Templates](https://huggingface.co/peculiar-ragdoll/Qwen-Sharp-Chat-Templates/commit/0c678e1a1bd78616e0146bfd05467ef9369d8805) corrigió moviendo el esfuerzo al último mensaje. Ver también [llama.cpp #22354](https://github.com/ggml-org/llama.cpp/discussions/22354).

No es un caso aislado: ya hizo falta modificar plantillas para Qwen 3 y Ornith 1.0. llama.cpp ofrece `--chat-template-file` (ya presente en el catálogo de parámetros), pero falta gestionar la plantilla como se gestionan los modelos: de dónde sale, qué versión es, cuándo cambia y qué presets la usan. Corregirla en el preset lo arregla para todos los clientes.

Las plantillas se publican y versionan en Hugging Face como cualquier repositorio git (filtro `other=jinja`); el archivo convencional es `chat_template.jinja` en la raíz del repositorio.

## Alcance

La entrega cubre la gestión de plantillas por CLI, su uso en presets, la extracción desde GGUF y la integración con el registro y las operaciones de proyecto y de ámbito global. El contrato está en [Plantillas de chat](../../docs/design/plantillas-de-chat.md). La aplicación, la carga y el reinicio siguen el [contrato de publicación](../../docs/design/persistencia-proyectos.md#ini-y-estado-remoto).

## Fuera de alcance

- Listado, alta, baja y modificación en la TUI. Corresponden a la tarjeta siguiente.
- Parámetros de query en las referencias cortas de modelos y companions.
- Validación con `/apply-template`. La aceptación manual toma la evidencia de la caché del servidor.

## Evidencia

Tras las correcciones de la revisión:

- `dotnet run --project tests/Coquena.Tests -- --only Template`: 137 comprobaciones. Incluyen restauración de ruta y commit después de un traslado, reemplazo y prioridad por ámbito, retiro protegido, checksum local sin referencia, composición efectiva de argumentos y actualización de una plantilla importada en global.
- `RecipeUpgrade` está incluida en el conjunto habitual. Sus 31 comprobaciones incluyen un `upgrade` mixto cuyo fallo conserva la resolución, el inventario y los archivos de la plantilla.
- La ejecución completa con la suite `RecipeUpgrade` incorporada pasó 46 suites.
- El 9 de diciembre de 2026, el autor confirmó que pasaron las pruebas de aceptación manual con Qwen4.
- La prueba de humo de la guía ejecutó extracción desde un GGUF de prueba, registro externo, consulta y vista previa de limpieza. `verify` reconoció la receta y el selector, e informó que el preset aún no tenía una preparación.

## Plan

- [x] Resolver las decisiones con el autor y reflejar la regla en la documentación funcional ([plantillas-de-chat.md](../../docs/design/plantillas-de-chat.md) y enlaces desde formato, comandos, importación y servible).
- [x] Registro, descarga con revisión fijada (Hugging Face con `main`→`master`, URL por hash), update/upgrade y retiro de plantillas.
- [x] Referencia `template://` y selector directo en `chat-template-file`, resueltos a ruta absoluta al emitir.
- [x] Comandos `template list|show|add|download|remove|extract` y filtro `--template` en `usage`/`prune`.
- [x] Seguimiento propio de cada declaración: commit fijo, rama o tag seguido; avance con los mismos bytes sin propuesta; traslado por contenido; rama desaparecida diagnosticada.
- [x] `upgrade` mixto: plantillas y modelos se preparan antes y se publican juntos.
- [x] Retiro registrado como pendiente antes de borrar, rechazado ante un cambio concurrente.
- [x] `verify` con disponibilidad UTF-8 y, con `--checksum`, comparación con el SHA-256 registrado. Sin tope de 1 MiB.
- [x] `preset bind` con `template://`.
- [x] `template extract` con un selector remoto: cabecera remota, sin pesos.
- [x] Exclusión declarativa de `chat-template` / `chat-template-file` en la configuración efectiva de llama.cpp, también en modo permisivo y con argumentos del servicio de destino.
- [x] Reemplazo explícito en el registro con `template add --yes`, prioridad del YAML al preparar un proyecto y prioridad del registro en el ámbito global.
- [x] Retiro protegido por combinaciones preparadas y por presets de recetas registradas legibles, incluso deshabilitados.
- [x] Recuperación de la selección exacta por ruta y commit tras un traslado. Transferencia de plantillas por bloques y presupuesto de cabecera reservado a la inspección remota de GGUF.
- [x] Aceptación manual del autor: plantilla de Qwen4 con el esfuerzo al final del prompt, referenciada desde su preset; al pasar de xhigh a low la caché conserva el prefijo y el modelo respeta cada nivel.
- [x] [Guía de usuario](../../docs/user-guide/models-and-presets.md#use-a-custom-chat-template), referencia CLI y mantenimiento.
