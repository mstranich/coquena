---
status: complete
created: 2026-11-25
priority: high
tags:
- tests
- verificacion
created_at: 2026-11-25T15:47:28.045377300Z
updated_at: 2026-11-25T17:15:50.838988100Z
completed_at: 2026-11-25T17:15:50.838988100Z
transitions:
- status: in-progress
  at: 2026-11-25T15:47:30.881809900Z
- status: complete
  at: 2026-11-25T17:15:50.838988100Z
---
# Verificación ágil: pruebas por suite y Native AOT en la release

## Objetivo

Reducir el tiempo de verificación de cada tarea. Hoy un cambio mínimo exige la
suite completa en administrado y, en tareas de runtime, publicar Native AOT y
repetirla con el binario: más de 10 minutos por iteración.

## Medición inicial (2026-11-25, win-x64)

- `dotnet build Coquena.slnx`: 21 s.
- Suite administrada completa: 4 min 27 s, 2.620 comprobaciones en más de 60
  suites secuenciales, sin filtro por suite.
- 205 esperas, timeouts o procesos reales en 60 archivos de prueba.

## Alcance

- Runner: filtrar por suite y medir el tiempo de cada una.
- Optimizar las suites más costosas: esperas fijas, trabajo repetido y
  comprobaciones redundantes, sin perder la cobertura de reglas del producto.
- Auditar pruebas que validan detalles de implementación en vez de reglas, e
  informar las candidatas a retirar antes de retirarlas.
- Reglas de verificación en AGENTS.md:
  - por tarea: compilación (con analizadores AOT) y suites relacionadas;
  - en la release: suite completa, publicación Native AOT win-x64 y prueba de
    humo del binario.

## Fuera de alcance

Artefactos por plataforma, workflow de release y actualización automática.
Migrar a otro framework de pruebas o agregar paquetes requiere aprobación aparte.

## Aceptación

- Ejecutar una o varias suites por nombre.
- Tiempos por suite antes y después, registrados en esta tarjeta.
- Suite completa en verde, con menor duración total.

## Evidencia

### Runner por suite

`tests/Coquena.Tests/Program.cs`: la ejecución por defecto es una tabla de 43
suites con nombre. `--list` las enumera; `--only a,b` ejecuta sólo esas; al final
imprime el tiempo de cada suite. Sin opciones conserva el recorrido completo y la
ruta opcional al binario nativo.

```powershell
dotnet run --project tests/Coquena.Tests -- --only Cli,Contract
```

### Tiempos iniciales (administrado, 249 s en total)

| Suite | s |
|---|---|
| RecipeImportIntegration | 42,4 |
| ServerRuntime | 34,4 |
| Contention | 32,4 |
| Download | 24,0 |
| Installer | 19,0 |
| ProjectPersistence | 18,5 |
| Parameter | 12,0 |
| Resto (36 suites) | 66,7 |

Las seis primeras suman 170 s (68 %).

### Diagnóstico de RecipeImportIntegration

Perfil con `dotnet-trace`: el tiempo es I/O de `ScopeStore` (commit de generación,
relectura de documentos, `PathFor`). Una escritura JSON de 3 KB con fsync cuesta
4,5–6,6 ms y sin fsync 0,3 ms.

### Cambios

- `Durable.Flush` centraliza los 21 `Flush(true)` del producto. El runner de pruebas
  lo desactiva (`COQUENA_TEST_FSYNC=1` lo reactiva); el binario publicado siempre
  sincroniza.
- `ScopeStore.Complete` verifica una sola vez los documentos de la generación nueva
  (antes tres) y no reescribe proyecciones cuyo contenido ya es idéntico.
- `ScopeContext.PathFor` consulta atributos una vez por segmento y deja de consultar
  debajo de un segmento inexistente.
- Runner: suites en procesos paralelos (8 por defecto, `--parallel N`); la salida de
  una suite se muestra sólo si falla.
- AGENTS.md: verificación por tarea con suites relacionadas; Native AOT en la release.

### Resultado

| Medición | Antes | Después |
|---|---|---|
| Suite completa (pared) | 249 s | 46–50 s (5 corridas, todas en verde) |
| 7 suites de `ScopeStore`, secuencial, misma carga de máquina | 113 s | 82 s |
| Installer | 19 s | 8,7 s |

Cierre aceptado con la mejora de tiempos. La auditoría de pruebas redundantes no se
hizo en esta tarjeta.

El piso es `RecipeImportIntegration` (~40 s, una sola secuencia con estado).
`--dashboard-tests` tiene 3 suites que fallan igual en `HEAD` sin estos cambios:
ObservationTimeline, RecoveryRelease y RecipeWriter.
