---
status: planned
created: 2026-12-07
priority: medium
created_at: 2026-12-07T22:28:21.334063800Z
updated_at: 2026-12-07T22:28:21.334063800Z
---

# Publicar Coquena en un tap de Homebrew (macOS y Linux)

## Overview

Continúa la distribución de [103](../103-distribucion-releases/README.md) y [108](../108-m6-release-0-7-0/README.md): Scoop se actualiza en cada release estable; macOS y Linux sólo tienen el tarball. Un tap en este mismo repositorio, como el bucket de Scoop, permite instalar y actualizar con `brew` en ambos sistemas.

## Plan

- [ ] Fórmula `Formula/coquena.rb` que instala el binario precompilado: `osx-arm64`, `osx-x64`, `linux-x64` y `linux-arm64`, cada uno con su SHA-256.
- [ ] Fórmula, no cask: el binario instalado por una fórmula no queda en cuarentena, así que no requiere `xattr`. Confirmar en la documentación de Homebrew el comportamiento de cuarentena y la política sobre binarios sin firmar.
- [ ] Paso en `release.yml` (sólo releases estables) que actualiza versión y hashes desde `SHA256SUMS` y hace commit en `main`, como el de Scoop.
- [ ] Probar `brew tap mstranich/coquena https://github.com/mstranich/coquena`, `brew install coquena` y `brew upgrade` en macOS (CI o VM) y en Linux.
- [ ] El aviso de versión nueva detecta el origen Homebrew y sugiere `brew upgrade coquena`.
- [ ] README, guía y notas de la release con la instalación por Homebrew.

## Aceptación

- Una release estable actualiza la fórmula sin pasos manuales.
- `brew install` y `brew upgrade` funcionan en macOS y Linux, y el aviso sugiere el comando de Homebrew.
