# CLI reference

This is a summary of Coquena 0.6.0. Run `coquena --help` for every option.

Notation: `<value>` is required, `[value]` is optional, and `|` separates
alternatives.

## General

| Command | Purpose |
| --- | --- |
| `coquena init [<directory>]` | Create a minimal recipe |
| `coquena system probe` | Show hardware and accelerators |
| `coquena ps [--service <name>] [-w] [--interval <s>]` | Show or follow hardware and services |
| `coquena tui` | Open the [terminal interface](terminal-interface.md) |
| `coquena import <recipe.yaml>` | Import global intent without starting anything |

`import` also accepts `--as-default`, `--select`, `--replace <entity>`, and `--force`.

## Publication

| Command | Purpose |
| --- | --- |
| `coquena up [--start-service]` | Publish the selected combination of presets |
| `coquena down` | Withdraw the project's presets without stopping the service |
| `coquena apply <preset>` | Publish one preset |
| `coquena withdraw <preset>` | Withdraw one preset |

`<preset>` is the key in the recipe or the published name `recipe/key`.

These commands require an interactive terminal.

| Option | Purpose |
| --- | --- |
| `-f`, `--file <yaml>` | Add a recipe layer; repeatable |
| `--env-file <file>` | Add an environment file; repeatable |
| `--project-directory <folder>` | Set the project folder (alias `--base`) |
| `--service <name\|default\|self>` | Select the destination |
| `--private` | Allow private external references |

## Services

The selector is a service name, `default`, or `self`. Without one, `default` is
used. `server` is an alias of `service`.

| Command | Purpose |
| --- | --- |
| `service create <name> --global` | Create an official service without starting it |
| `service list` | List known services |
| `service [<selector>] show` | Show the effective definition |
| `service default set <name>` | Choose the default global service |
| `service [<selector>] start\|restart [-d]` | Start or restart; `-d` detaches |
| `service [<selector>] stop` | Stop the verified instance |
| `service [<selector>] remove` | Remove a stopped service, keeping files and logs |
| `logs [list\|follow\|show <log-id>] [-f] [--service <selector>]` | Read logs |
| `logs -f [--interval <s>]` | Follow logs with a live status line |

## Backends

`runtime` is an alias of `backend`.

| Command | Purpose |
| --- | --- |
| `backend set --version <version> --variant <variant>` | Select an official build in the recipe |
| `backend set --executable <path>` | Select your own executable |
| `backend show` | Show the recipe's backend |
| `backend list` | List revisions in the scope |
| `backend download --version <version> --variant <variant> [--platform <os-arch> --force]` | Prepare and protect an official build, optionally for another platform |
| `backend protect\|unprotect <installation-id>` | Change explicit protection |
| `backend remove <installation-id>` | Remove an unprotected, unreferenced installation |

## Models and companions

| Command | Purpose |
| --- | --- |
| `model list` | List inventory and known progress |
| `model show [<alias>]` | Show intent without downloading |
| `model add <file.gguf> --name <name> [--try-match]` | Register an external file |
| `model download <repository[:quantization]>` | Choose and download a model |
| `model remove <name\|id>` | Remove owned files and keep external ones |
| `model protect\|unprotect <installation-id>` | Change explicit protection |

`model companion` provides the same commands. Downloads use
`<repository#type[:quantization]>`, where `type` is `mmproj` or `mtp`.

## Chat templates

Use `--global` to select the global registry.

| Command | Action |
| --- | --- |
| `template list` | List registered templates |
| `template show <name>` | Show the source, local path, and availability |
| `template add <path> --name <name> [--yes]` | Register or replace an external template |
| `template download <source>` | Download from Hugging Face or an HTTP(S) URL |
| `template remove <name>` | Remove an unused template from the registry and keep external files |
| `template extract <model-or-gguf-path> <output> [--yes]` | Copy an embedded template to a file |

## Downloads

| Command | Purpose |
| --- | --- |
| `download list [--model\|--companion\|--backend]` | List downloads |
| `download status [<id>]` | Show one download, or all |
| `download pause <id>` | Pause and keep progress |
| `download resume <id> [--force]` | Resume a download |
| `download cancel <id>` | Cancel and delete temporary files |

## Presets

| Command | Purpose |
| --- | --- |
| `preset list` | List presets |
| `preset show <name>` | Show a preset |
| `preset set <preset> <argument> <yaml-value>` | Set an argument |
| `preset bind <preset> <argument> <model://key\|companion://key>` | Bind a resource |
| `preset unset <preset> <argument>` | Remove an argument |
| `preset clone <source> <name>` | Copy a preset |
| `preset remove <name>` | Remove a preset |
| `preset apply\|withdraw <key>` | Same as `apply` and `withdraw` |
| `chat <preset> [--service <selector> \| --global] [--load] [--reasoning]` | [Chat with a published preset](try-presets.md) |
| `chat <preset> -p <text\|-> [--json]` | Send one prompt and print the answer |
| `load\|unload <preset> [--service <selector> \| --global]` | Load or unload a published preset |

## Maintenance

| Command | Purpose |
| --- | --- |
| `update [--global \| --all]` | Check for updates and save a plan |
| `upgrade [--global \| --all] [--auto-clean]` | Apply valid proposals from the plan; `--auto-clean` then frees space without asking |
| `verify [--global] [--checksum] [--json]` | Audit resources |
| `usage` (alias `df`) | Show used and reclaimable space |
| `prune [--global] [--dry-run\|--yes]` (alias `clean`) | Preview or free eligible resources |
| `project list [--json]` | List known projects and their state |
| `project forget <id>... \| --inaccessible [--dry-run\|--yes]` | Forget projects; deletes no files |
| `combination list\|forget <id>` | Show or forget combinations |

`usage` and `prune` accept `-f <file>`, `--project <id>`, `--model`, `--companion`, `--template`,
`--backend`, `--select <reference>`, and `--downloads`. See [Disk space](maintenance.md#disk-space).

`update`, `upgrade`, and `verify` accept a repeatable `--select <reference>`, such
as `backend://cuda@12`, `model://key`, or `companion://key`.

## Configuration

| Command | Purpose |
| --- | --- |
| `config backends-dir show\|set <path>\|unset` | Configure the backends folder |
| `config models-dir show\|set <path>\|unset` | Configure the models folder |
| `config log-retention show\|set <size>\|unset` | Configure global log retention |
| `config language show\|set <auto\|code>\|unset\|list\|export <code>` | Choose the language |
| `config observer-interval show\|set <s>\|unset` | Configure how often observers read |
| `config observer-retry show\|set <initial-s> <max-s>\|unset` | Configure reconnection |
| `config update-check show\|set <on\|off>\|unset` | Notify new Coquena versions |
| `config tui-colors show\|set <auto\|16\|truecolor>\|unset` | Choose the terminal interface colors |
| `param list\|show <name>` | Inspect parameter definitions |
| `param define <name> --file <definition.yaml>` | Define a parameter |
| `param set <name> <field> <yaml-value>` | Change a definition |
| `param unset <name> <field>` | Remove a field |
| `param remove <name>` | Remove a definition |
| `param reset [--yes]` | Reset the global catalog |

## Environment

| Variable | Purpose |
| --- | --- |
| `COQUENA_HOME` | Absolute path of the data and configuration folder |
| `COQUENA_NO_UPDATE_CHECK` | Any value but `0` or `false` turns off the new-version check |
| `COQUENA_COLOR` | `16` or `truecolor`; overrides `config tui-colors` |
| `GITHUB_TOKEN` | Optional; used to query official backends without the anonymous GitHub limit |
| `NO_COLOR` | Turns off colors in command output |
