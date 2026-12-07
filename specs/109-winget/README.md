---
status: planned
created: 2026-12-07
depends_on:
- '103'
created_at: 2026-12-07T16:15:14.503216100Z
updated_at: 2026-12-07T16:15:14.503216100Z
---

# Publicar Coquena en winget

## Overview

Continúa la distribución de [103](../103-distribucion-releases/README.md): releases, Scoop y aviso de versión nueva ya funcionan; falta winget. El aviso ya sugiere `winget upgrade coquena` cuando detecta ese origen.

## Plan

- [ ] Manifiesto portable (zip con el `.exe`), validado con `winget validate`.
- [ ] Primera publicación manual (`wingetcreate new`) y PR en `microsoft/winget-pkgs`.
- [ ] Secreto `WINGET_TOKEN` en el repositorio: el paso del workflow que abre el PR en cada release estable hoy se omite sin él.
- [ ] Comprobar el origen de instalación de winget en el aviso de versión nueva con un binario instalado por winget.

## Aceptación

- Manifiesto validado y PR enviado; la aceptación depende de la revisión de Microsoft y no bloquea el cierre.
- Una release estable abre el PR de actualización sin pasos manuales.
