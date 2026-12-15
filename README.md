# Coquena

<p align="center">
  <img src="docs/assets/coquena-banner.jpg" alt="Coquena: manage, watch &amp; tune your local LLMs" width="100%">
</p>

**The invisible guardian of your local llamas: organized, tuned, and ready to work.**

Coquena manages your local AI resources for [llama.cpp](https://github.com/ggml-org/llama.cpp):
it installs backends, downloads and verifies GGUF models, organizes presets and
parameters, and runs services, in a global scope shared by your projects and in each
project. You use it from the command line or from a terminal interface that keeps
services, tasks, logs, and hardware in view.

<p align="center">
  <img src="docs/user-guide/images/tui-live.gif" alt="The terminal interface following a preset while it serves requests" width="100%">
</p>

It also gives you the control and monitoring to tune a model to your hardware.
Finding the right model, quantization, and settings often takes many tries; Coquena
keeps each try short:

1. Edit the YAML recipe: another model, quantization, context size, or argument.
2. Run `coquena up`: it downloads what is missing and publishes the change while the
   service keeps running.
3. Run `coquena load` to see whether the model fits in memory.
4. Run `coquena chat` to look at the answer and its speed, then change something and
   repeat.

It replaces the scripts and long command lines you end up maintaining to run your
models. `llama-server` handles inference and model loading through its Router Mode,
which lets a single server expose multiple presets.

## Why the name?

In Andean folklore, Coquena is a small shepherd and guardian of mountain wildlife.
The name brings that image to llama.cpp: a guardian that looks after your
“llamas,” keeps them organized, respects your machine's capabilities, and gets
their environment ready for work. Read more about the legend in
[this Perfil article (in Spanish)](https://www.perfil.com/noticias/cultura/el-coquena-la-leyenda-del-guardian-invisible-de-la-fauna-andina-y-las-leyes-del-cerro-a35.phtml).

## Current version: 0.8.0

Coquena 0.8.0 adds **chat templates** as a managed resource (`coquena template`, also in
the terminal interface), **`update --all` and `upgrade --all`** to maintain the global
scope and every known project in one run (with `upgrade --auto-clean` to free the space
afterwards), and downloads that resume when you prepare a recipe again. It builds on
0.7.0, which runs on **Linux** and **macOS**: it downloads, verifies, installs and
starts the official llama.cpp backend for your platform, and supervises its services
with logs, metrics and the terminal interface, as on Windows. Earlier releases brought
Scoop installation (0.6.0), the terminal interface and quick chat (0.5.0), and the
shareable YAML recipes (0.3.0).

Every build is a Native AOT executable that **does not require .NET to be installed**:

- **Windows x64:** developed and tested here.
- **Linux x64:** tested on CachyOS with an AMD GPU (CPU and Vulkan). Other
  distributions and GPUs are expected to work; reports are welcome.
- **macOS:** basic support, tested on an Intel virtual machine and on Apple Silicon
  in CI. Reports from real Macs are welcome.
- **Linux arm64:** built and smoke-tested in CI, without further testing.

- Write or receive a recipe and run it directly. Initialization is optional.
- Combine YAML layers for services, models, presets, and experimental arguments.
- Publish and withdraw project presets without restarting a compatible router.
- Keep backend versions, model resources, and resolved selections scoped to each project.
- Import recipes into the global catalog and reuse one service across projects.
- Inspect services and logs, verify resources, and apply protected updates and cleanup.
- Watch services, tasks, and hardware in the terminal interface (`coquena tui`).
- Chat with a published preset, or send it a single prompt from a script.
- See used disk space and free what no project needs.

The 0.x series may introduce changes to commands or data formats. Read the release
notes before upgrading.

## Quick start

Install with [Scoop](https://scoop.sh):

```powershell
scoop bucket add coquena https://github.com/mstranich/coquena
scoop install coquena
```

Or download and extract the Windows x64 ZIP from
[GitHub Releases](https://github.com/mstranich/coquena/releases) and add the
extracted folder to PATH. Backends and model weights are separate downloads and
retain their own licenses.

In a project folder, save this as `coquena.yaml`:

```yaml
name: ai-lab
presets:
  chat:
    args:
      model: Qwen/Qwen2.5-0.5B-Instruct-GGUF:Q4_K_M
      ctx-size: 4096
```

Run it from an interactive terminal. Coquena detects your hardware, downloads a
suitable backend and the model, and starts a shared service.

```powershell
coquena up --start-service
```

Try the preset in the terminal, or point any OpenAI-compatible client at
`http://127.0.0.1:9931` and choose `ai-lab/chat`:

```powershell
coquena chat ai-lab/chat
```

To watch the service, the model, and the hardware while you change the recipe, run
`coquena tui` in another terminal.

The [Getting started](https://mstranich.github.io/coquena/getting-started/) guide
continues from here.

## Documentation

- [User Guide](https://mstranich.github.io/coquena/): install Coquena, write
  recipes, and use the command line and the terminal interface.
- [Design documentation](https://mstranich.github.io/coquena/design/) (in Spanish):
  what the application does and how it should behave, including planned features.
- [Build from source](https://mstranich.github.io/coquena/getting-started/#build-from-source).

## Contributing

Contributions and hardware reports are welcome. Read [AGENTS.md](AGENTS.md) for
the working rules, [the design documentation](docs/design/README.md) for the
functional rules, and [the roadmap](docs/milestones/README.md) for the current scope.

### Development tools

| Tool | Used for |
| --- | --- |
| .NET SDK, exact version from [global.json](global.json) | Build, tests, and Native AOT publishing |
| C/C++ toolchain: Visual Studio Build Tools with C++ and a Windows SDK on Windows; `clang`, `lld`, and `zlib` on Linux | Native AOT linking |
| Node.js, through [fnm](https://github.com/Schniz/fnm) | The [LeanSpec](https://github.com/codervisor/lean-spec) CLI (`lean-spec`) for the cards in `specs/` |
| Optional: [uv](https://docs.astral.sh/uv/) and Java 21 or later, through [SDKMAN!](https://sdkman.io) | Building the documentation site locally and checking its PlantUML diagrams; GitHub Actions publishes the site |

On Arch-based Linux distributions, for example, run this from the repository root
so the .NET installer reads `global.json`:

```bash
sudo pacman -S --needed clang lld zlib fnm
curl -fsSL https://dot.net/v1/dotnet-install.sh | bash -s -- --jsonfile global.json --install-dir ~/.dotnet
```

Then add the tools to your shell. For zsh (use `~/.bashrc` for bash):

```bash
cat >> ~/.zshrc <<'RC'
eval "$(fnm env --use-on-cd --shell zsh)"
export DOTNET_ROOT="$HOME/.dotnet"
export PATH="$DOTNET_ROOT:$DOTNET_ROOT/tools:$PATH"
RC
source ~/.zshrc
fnm install --lts && fnm default lts-latest
npm install -g lean-spec
```

For fish, put the equivalent lines in `~/.config/fish/conf.d/dev-tools.fish`:

```fish
fnm env --use-on-cd --shell fish | source
set -gx DOTNET_ROOT $HOME/.dotnet
fish_add_path -g $HOME/.dotnet $HOME/.dotnet/tools
```

Other distributions need their own package names.

To build the documentation site locally, also install uv and Java:

```bash
sudo pacman -S --needed uv
curl -s "https://get.sdkman.io" | bash   # then open a new terminal
sdk install java 21-tem
uv run docs-site/build.py && uvx zensical@0.0.73 build --clean --strict
```

### Build and test

```bash
dotnet build Coquena.slnx
dotnet run --project tests/Coquena.Tests                     # full suite, in parallel
dotnet run --project tests/Coquena.Tests -- --list           # list suites
dotnet run --project tests/Coquena.Tests -- --only <suites>  # selected suites
dotnet publish src/Coquena -c Release -r linux-x64 -o out    # Native AOT (win-x64, osx-arm64…)
lean-spec board                                              # cards and status
```

## Authorship and license

Coquena was conceived and designed by **Maximiliano Stranich**.

Copyright © 2026 Maximiliano Stranich.

Coquena is distributed under the [MIT License](LICENSE). Downloaded backends and
models remain subject to their own licenses.
