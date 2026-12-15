---
status: complete
created: 2026-12-10
priority: medium
created_at: 2026-12-10T20:48:30.786871800Z
updated_at: 2026-12-14T02:27:14.368642800Z
completed_at: 2026-12-14T02:27:14.368642800Z
transitions:
- status: in-progress
  at: 2026-12-13T14:43:54.825397100Z
- status: complete
  at: 2026-12-14T02:27:14.368642800Z
---
# Plantillas de chat en la TUI

## Overview

La tarjeta [114](../114-plantillas-chat/README.md) entregó las plantillas de chat como recurso gestionado por CLI y dejó fuera su gestión en la TUI. Esta tarjeta agrega esa gestión: listar, agregar, descargar, extraer, verificar y retirar plantillas desde Definiciones, con las mismas reglas del [contrato de plantillas](../../docs/design/plantillas-de-chat.md) y sin lógica propia: la TUI usa el mismo código que la CLI.

La propuesta visual está en la [vista previa](../../docs/design/tui/vista-previa.html) (pantallas TP, TL, TA, TD y TE) y en la [tabla de pantallas](../../docs/design/tui/README.md), con wireframes Salt `TP`, `TL`, `TA`, `TD` y `TE` en la misma carpeta.

## Alcance

- Nodo **Plantillas** en el árbol de Definiciones, en Global y en proyecto (rótulo según el idioma de la TUI; la pantalla se titula «Plantillas de chat»).
- **Global (TP):** inventario con plantilla, origen (Hugging Face, URL, externa), estado, uso y detalle (repositorio, plantilla, referencia seguida, commit, SHA-256, presets que la usan). Acciones: Agregar…, Descargar…, Extraer…, Detalle…, Verificar, Eliminar.
- **Proyecto (TL):** alias de `templates:` de la combinación elegida (desplegable como en Presets), capa del YAML de la que sale cada uno y preset que lo usa. Sólo consulta: Detalle… y Verificar. La declaración se edita en las recetas, no aquí.
- **Agregar (TA):** `template add <ruta> --name`. Archivo local y nombre; reemplazo confirmado si el nombre existe. Sólo inventario: no modifica ningún YAML.
- **Descargar (TD):** `template download`. Hugging Face (repositorio, plantilla opcional, `rev` opcional) o URL (sin plantilla ni `rev`). Sólo inventario.
- **Extraer (TE):** `template extract <modelo|ruta GGUF> <archivo.jinja>`, con confirmación si el destino existe.
- **Eliminar:** `template remove` con el rechazo documentado cuando un preset, una combinación preparada o un servicio la usa.

## Fuera de alcance

- Edición del contenido Jinja.
- Declarar plantillas en la receta desde la TUI (se hace en el editor YAML).
- Comprobar y adoptar actualizaciones de plantillas: viven en la vista Actualizaciones, que ya cubre update/upgrade.

## Decisiones y detalles de la propuesta

- Es «Plantillas de chat», no «plantillas» a secas ni «de código» (el nombre del proyecto del ejemplo).
- El árbol dice sólo «Plantillas» («Templates» en inglés).
- Los botones de la vista de proyecto no ofrecen Editar YAML ni Importar: son acciones de recetas, no de plantillas.
- El alta en Global nunca altera el YAML: agregar y descargar registran en el inventario; el YAML sólo declara en proyecto.
- En la lista, «plantilla» nombra el archivo seleccionado (no «archivo»).
- Un origen URL no admite plantilla ni `rev`; sin `rev`, Hugging Face prueba `main` y luego `master`.

## Pendiente de definir

- Si Actualizaciones muestra las plantillas junto a modelos y companions (a revisar con la tarjeta 113).

## Plan

- [ ] Completar la vista previa (URL en TD, rechazo de Eliminar) y sus wireframes.
- [x] Nodo Plantillas en el árbol y vista Global.
- [x] Vista de proyecto con selector de combinación.
- [x] Modales Agregar, Descargar y Extraer sobre los servicios de `template`.
- [x] Verificar y Eliminar con sus mensajes de rechazo.
- [x] Actualizar `src/code-map.yaml`.
- [x] Guía de usuario: sección «Chat templates» de la TUI, en la release 0.8.0.

## Test

- [x] Suites de la TUI relacionadas: `dotnet run --project tests/Coquena.Tests -- --only <suites>`.
- [ ] Equivalencia con la CLI: cada acción produce el mismo estado que su comando.
- [x] Aceptación manual: el autor revisó la TUI y la dio por buena (2026-12-13).

## Evidencia

- Suite completa: 46 suites aprobadas (`ServerRuntime` falló una vez por tiempo de espera y pasó al repetirla).
- `--dashboard-tests`, que incluye `TemplateDashboardTests`: fallan `ObservationTimelineTests`, `RecoveryReleaseTests` y `RecipeWriterTests`, las mismas que en `320a633` sin estos cambios.
- Revisión manual del autor: TUI conforme. El agente no la probó a mano.

## Cierre

El autor dio la tarea por terminada (2026-12-13). Quedan sin hacer las casillas abiertas: completar la vista previa y sus wireframes, la prueba de equivalencia con la CLI y la guía de usuario, que se actualiza con la release.

## Diferencias con la propuesta

- El reemplazo al agregar o extraer se confirma en un diálogo aparte, no con una casilla en el formulario.
- En Descargar, el origen URL desactiva plantilla y `rev`; el rechazo de Eliminar se informa como aviso, igual que en modelos.
- La columna Estado indica disponibilidad (disponible, falta, sin preparar), no actualizaciones pendientes.
