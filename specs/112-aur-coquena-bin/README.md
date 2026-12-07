---
status: planned
created: 2026-12-07
priority: medium
created_at: 2026-12-07T22:28:21.633751900Z
updated_at: 2026-12-07T22:28:21.633751900Z
---

# Publicar Coquena en AUR (coquena-bin)

## Overview

Continúa la distribución de [103](../103-distribucion-releases/README.md) y [108](../108-m6-release-0-7-0/README.md). AUR es el canal natural en Arch y derivadas como CachyOS, donde se valida Linux: con un paquete `coquena-bin`, cualquier ayudante de AUR instala y actualiza Coquena desde el tarball de la release.

## Plan

- [ ] PKGBUILD `coquena-bin` para `x86_64` y `aarch64` desde los tarballs de la release, con `sha256sums`, licencia y `.SRCINFO`.
- [ ] Cuenta de AUR y clave SSH del autor; primera publicación manual del paquete.
- [ ] Secreto con la clave SSH en el repositorio y paso en `release.yml` (sólo releases estables) que actualiza `pkgver` y hashes y hace push a AUR; se omite sin el secreto, como winget.
- [ ] Probar la instalación y la actualización con un ayudante de AUR en CachyOS.
- [ ] El aviso de versión nueva detecta el origen AUR y sugiere el comando de actualización.
- [ ] README y guía con la instalación por AUR.

## Aceptación

- El paquete instala y actualiza en CachyOS.
- Una release estable actualiza AUR sin pasos manuales cuando el secreto existe.
