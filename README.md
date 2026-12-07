[English](README.md) | [简体中文](README.zh-CN.md) | [GitHub](https://github.com/Vodkakakaka/SkylinesLink) | [Gitee](https://gitee.com/mercurialmemory/skylineslink)

# SkylinesLink · 天际互联

Plan, build and run your city with help from AI.

SkylinesLink connects players, their AI assistants and **Cities: Skylines II**. Ask how your city is doing, compare plans, or delegate in-game work through your AI client. You can play normally and take over as needed.

SkylinesLink gives AI clients structured game facts, authorized actions, mod integrations, and verifiable receipts. It reuses existing game actions and adds capabilities where play requires them. Clients can plan around the current save and use retained task and operation IDs to pick up work after a load.

**Developer preview: [GitHub Releases](https://github.com/Vodkakakaka/SkylinesLink/releases).** Source downloads include a commit-bound manifest, checksums and validation summary. See the [preview guide](docs/development/preview.md) for the source layout, build commands and known limitations. There is no game-validated player installation release yet. Source archives are contributor downloads, not player installation packages.

![SkylinesLink original city-connection concept illustration; not a game screenshot](assets/branding/city-link-concept.png)

*Original concept illustration. [Identity assets and provenance](assets/branding/README.md); this image does not depict game runtime or implemented UI.*

## Current status

SkylinesLink is in development. On Windows, the installed Launcher has started the game in quiet mode and loaded the save selected by the game's Continue menu. In temporary cities, the installed CLI has connected roads at existing endpoints and along existing road segments, zoned vacant frontage, and built a water tower with its attached network node. Actual costs and native results were checked. Original submission keys still resolved after normal game exit.

AI clients can discover the same tools through CLI or MCP, read their schemas, and check original operation receipts. The current source offers scoped city and building facts, public service and utility observations, and transport reads for lines, stops and registered vehicles. Local task records track the work explicitly delegated to the game. [Architecture and CLI examples](docs/architecture.md) · [Capability declarations](contracts/capabilities.json)

The first player installation release is pending. Remaining acceptance includes isolated save and reload, player handoff in the same game process, and performance across different city sizes.

## Architecture and product goals

The architecture is **a C# game mod + a TypeScript/Node.js MCP Host**, in separate processes. The Host uses the official TypeScript MCP SDK and communicates with the C# runtime over authenticated Windows named pipes. The same stable Launcher serves stdio and, with an explicitly enabled profile and port, local Streamable HTTP. The HTTP launcher and shutdown have been tested with isolated Windows processes. [Connection details](docs/architecture.md#local-stdio)

The local CLI in the current source build lets AI assistants discover the same tools, read their schemas, call them and recover receipts using the existing profile. [CLI commands and examples](docs/architecture.md#local-cli)

The intended player experience is:

- Standard MCP support without dependence on one model provider, with Codex and DeepSeek Harness as priority compatibility and acceptance targets. Each supported client, protocol version, and optional capability needs its own evidence.
- A complete package containing the required runtime and Host. Subscribing and enabling the mod should not require a separate Node.js, Python, .NET, service, or bridge installation. Initial MCP registration in an AI client will still need a short setup flow.
- The same Core, configuration/data, and stable connection entry point whether installed from GitHub or Paradox Mods, with coordinated updates and channel switching that avoids duplicate loading. These distribution and installation flows are not yet player-validated.
- Normal game funds, unlocks, native validation, and operation lifecycles.
- Players and AI working concurrently without the AI taking over the player's mouse, keyboard, window focus, active tool, or selection. Conflicting world changes must be detected and revalidated. This is a design requirement; actual in-game isolation has not been demonstrated.
- Clear module responsibilities, one-way dependencies, and reproducible idle/load measurements for performance and memory use.

## Development

Use Windows with stable Node.js 26, pnpm 12, and .NET SDK 10 versions meeting the minimums in the [toolchain guide](docs/development/toolchain.md). Development tools can follow stable updates within those major versions; dependencies remain locked. TypeScript is a project dependency and does not need a global installation. Project installation and scripts use pnpm.

```powershell
pnpm install --frozen-lockfile
pnpm build
pnpm test
```

These commands build and check the game-independent foundation. The Windows development workflow uses PowerShell 7 (`pwsh`) for scripts and test cleanup, under its effective execution policy. `pnpm build:mod` additionally requires the official game toolchain. NativeAOT desktop publishing has separate native build prerequisites. Ordinary builds do not deploy a mod or publish a release. These are contributor commands, not player installation instructions.

The reviewed Node executable distributed to players is a separate input with an exact version, checksum, and original license. When its patch differs from the development Node, set `SKYLINESLINK_NODE_RUNTIME` to that reviewed executable for packaging and desktop integration tests. CI prepares this input separately and keeps the development tools on their supported major versions.

## Documentation

- [Architecture and component responsibilities](docs/architecture.md)
- [Development toolchain and minimum versions](docs/development/toolchain.md)
- [Developer preview, source layout and known limitations](docs/development/preview.md)
- [Licensing and brand boundaries](docs/governance/licensing.md)
- [Publication privacy](docs/governance/publication-privacy.md)
- [Original identity assets and concept artwork](assets/branding/README.md)

## Releases and licensing

Player downloads will be published through this repository's [GitHub Releases](https://github.com/Vodkakakaka/SkylinesLink/releases) after the initial functionality and acceptance work is complete. Paradox Mods subscription delivery is also planned. Both channels are intended to share the same Core, version, source commit, and release notes, coordinated through a recoverable release process. Complete packaged delivery is the baseline; see the [architecture](docs/architecture.md).

The project's own content is licensed under the [Mozilla Public License 2.0](LICENSE). Third-party materials retain their respective licenses.

Copyright © 2026 Vodka. See the [brand guidelines](BRANDING.md).

SkylinesLink is an independent community project and is not affiliated with or endorsed by Paradox Interactive, Colossal Order, OpenAI, or DeepSeek. Product names and trademarks belong to their respective owners.
