**English** · [简体中文](README.zh-CN.md)　|　[GitHub](https://github.com/Vodkakakaka/SkylinesLink) · [Gitee](https://gitee.com/mercurialmemory/skylineslink)

# SkylinesLink · 天际互联

Connect your AI assistant to the city you’re playing in **Cities: Skylines II**. Plan a neighborhood, tune a transit line, or find out why a factory is waiting for supplies.

> “This bus line is packed every morning. Check how many buses are actually running and how full they are. Would adding buses help? Leave the line as it is for now.”

SkylinesLink gives your assistant access to lines, stops, vehicles and passenger counts in the running game. You can stop at a recommendation or authorize a change to the fleet and check how many buses make it onto the road.

## Releases

**Version 0.0.1 is a source preview. A ready-to-install mod for players is not available yet.**

[GitHub Releases](https://github.com/Vodkakakaka/SkylinesLink/releases) · [Gitee Releases](https://gitee.com/mercurialmemory/skylineslink/releases) · [Changelog](CHANGELOG.md)

Both sites offer the same files and SHA-256 checksums. The source archive is for building and testing. If you just want to play, wait for the Windows installer on either release page.

![SkylinesLink city concept illustration, not a game screenshot](assets/branding/city-link-concept.png)

## What can you ask your assistant?

| Question | What the development build provides |
| --- | --- |
| What should I build first in a new district? | Compare plans using population, housing demand, budget, power and water data. |
| Why is a factory waiting for supplies? | Trace its production inputs, inventory, pickup queue and truck destinations. |
| Can I connect this road? | Preview ground-level connections and costs. After authorized construction, check the road segments, charges and roadside zoning cells. |
| Did my last action finish? | Look up the original request after a disconnect. After loading a save, identify the city and its objects again before resuming work. |

Early Windows builds have connected roads, zoned commercial land, built a water tower and reloaded a save in test cities. Creating and rerouting lines, complex interchanges, simultaneous construction by a player and an assistant, quiet startup and shutdown still have limitations. Use a test save you can restore.

## Integration and development

A C# mod runs inside the game. A local TypeScript service connects it to your AI client through the Model Context Protocol (MCP). The command-line interface (CLI) uses the same tools and permissions. Your assistant handles the conversation and analysis. The game runs the simulation, enforces building rules and manages saves.

To find tools for the bus example, call `skylines_capability_search` with `{"match":"transport.line","effect":"read"}` or run `--cli tools --match transport.line --effect read` through the launcher.

- [Connection and usage examples](docs/architecture.md#english) · [Tool catalog and schemas](contracts/capabilities.json)
- [Build and test on Windows](docs/development/toolchain.md#english) · [Source code](src/)

---

An independent community project by Vodka. Project source is licensed under [MPL-2.0](LICENSE). Third-party materials retain their own licenses. SkylinesLink is unaffiliated with the game and AI vendors and has no official endorsement.
