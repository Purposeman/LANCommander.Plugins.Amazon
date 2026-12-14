# LANCommander.Plugins.Amazon

A LANCommander server plugin that imports games from an Amazon Games / Prime Gaming library,
modeled on [LANCommander.Plugins.GOG](https://github.com/LANCommander/LANCommander.Plugins.GOG).
Targets the server at version 2.2.1.

Uses the same unofficial endpoints as the Amazon Games app (and [nile](https://github.com/imLinguin/nile)).
For personal use with your own library.

## Layout

| Project | |
| --- | --- |
| `src/LANCommander.Amazon` | Sign-in, library, download manifests (`manifest.proto`), `fuel.json` (JSON5) and a verified downloader. No server dependency. |
| `src/LANCommander.Amazon.Packaging` | Plans and writes the `.lcx` package: play action from `fuel.json`, registry and PostInstall as scripts (using the fork's `Invoke-InPrefix`), runtime installers left to the Runtime Pack, import report as a file in the game's folder (or the notes). |
| `src/LANCommander.Plugins.Amazon` | The server plugin: Accounts (link by pasting the address Amazon lands on), Library (owned games, imported, updates), Imports (background queue), Settings (Runtime Pack, redistributables, work directory). Shell from LANCommander.Plugins.GOG (MIT). |
| `tests/LANCommander.Amazon.Tests` | xunit tests, against real manifests and `fuel.json` files under `Fixtures/`. |
| `tools/AmazonProbe` | `amazon-probe`, a command-line tool that tries the library against the real service. |

## Install

Build `dotnet pack src/LANCommander.Plugins.Amazon -c Release -o out` (or take the `.nupkg` from the latest Actions run) and upload it under **Settings → Plugins** on the server. Then link an account under **Amazon Games → Accounts**, and choose the Runtime Pack under **Settings**.

## Build

```bash
dotnet test
dotnet publish tools/AmazonProbe -c Release -r linux-x64 --self-contained -p:PublishSingleFile=true -o out
```
