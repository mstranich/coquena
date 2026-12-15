#!/usr/bin/env bash
# Supervised-service smoke test for a published executable: installs the official backend
# variant, starts a service with a tiny model, sends one chat prompt and checks that the
# orderly stop leaves no llama-server behind.
# Usage: service-smoke.sh <coquena executable> <backend variant> [backend release, default latest]
# Needs COQUENA_HOME pointing to a scratch directory and, on shared runners, GITHUB_TOKEN.
set -euo pipefail

C="$(cd "$(dirname "$1")" && pwd)/$(basename "$1")"
variant="$2"
version="${3:-latest}"

"$C" --version
"$C" system probe
"$C" backend download --global --version "$version" --variant "$variant"
"$C" backend list --global | grep -F "ggml/$variant"

work="$(mktemp -d)"
cd "$work"
"$C" init
"$C" backend set --version "$version" --variant "$variant"
# The default global service always follows latest; only the recipe's own service uses a fixed release.
service=default
if [ "$version" != latest ]; then service=self; echo "publish-to: self" >> coquena.yaml; fi
"$C" model set smol --repository bartowski/SmolLM2-135M-Instruct-GGUF --quantization Q8_0
"$C" preset bind hola model model://smol
# Runners are virtual machines: inference stays on the CPU.
"$C" preset set hola n-gpu-layers 0
"$C" up --start-service </dev/null
"$C" ps
"$C" chat hola -p "Di hola mundo" --json | tee chat.json
jq -e '.response | length > 0' chat.json >/dev/null
"$C" service "$service" logs | tail -5
"$C" service "$service" stop
sleep 2
if pgrep -fl llama-server; then echo "La parada dejó procesos de llama-server."; exit 1; fi
