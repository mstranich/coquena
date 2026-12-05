---
status: complete
created: 2026-12-05
priority: medium
created_at: 2026-12-05T05:19:51.464368600Z
updated_at: 2026-12-05T05:31:17.987194800Z
completed_at: 2026-12-05T05:31:17.987194800Z
transitions:
- status: in-progress
  at: 2026-12-05T05:19:57.140252800Z
- status: complete
  at: 2026-12-05T05:31:17.987194800Z
---
# Publicación e importación: exigir interacción solo bajo demanda

> **Status**: planned · **Priority**: medium · **Created**: 2026-12-05

## Overview

Eliminar el rechazo anticipado con `interaction-required` en `up`, `down`, `apply`, `withdraw` e `import` activo cuando no hay terminal interactiva. Ver [hallazgo 003](../../docs/findings/003-publicacion-sin-interaccion.md) y [servidores.md](../../docs/design/servidores.md).

## Design

- Ejecutar el flujo normal (validar receta, preparar recursos, consultar router) sin exigir `stdin` interactivo de entrada.
- Lanzar `interaction-required` únicamente en el punto exacto donde haga falta una decisión del usuario (peticiones activas en el router, inicio de servicio detenido sin `--start-service`, composición de servicio detenido que requiere confirmación o ambigüedad al resolver recursos), informando qué operación requería confirmación.

## Plan

- [x] Aclarar la regla en `docs/design/servidores.md` (y revisar `comandos.md` / `servicios-recetas.md`).
- [x] Quitar el corte anticipado en `PublicationCli.cs`, `PresetPublication.cs` y `RecipeImporter.cs`.
- [x] Actualizar y ampliar pruebas en `PresetPublicationTests.cs` y `RecipeImportIntegrationTests.cs`.

## Test

- [x] `dotnet build` sin errores ni advertencias AOT/trimming (0 errores, 0 advertencias).
- [x] `dotnet run --project tests/Coquena.Tests -- --only PresetPublication,RecipeImportIntegration` pasó (código 0).
- [x] `git diff --check` sin observaciones.
- [ ] Test criteria 2

## Notes

<!-- Optional: Research findings, alternatives considered, open questions -->
