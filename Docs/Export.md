# Export

Packs any project with a `codex.project.json` into a folder that a player on 64-bit Windows can start.

- In the editor: `TOOLS` (`J`), `EXPORT`.
- Command: `dotnet run --project Tools/Export/CodexEngine.ExportTool.csproj -c Release -- --project <root>` (`codex-export`), or `CodexEditor.exe --export --project <root>`. It works on Linux too.

| Option | |
| --- | --- |
| `--out DIR` | the folder, in place of `Out` |
| `--config C`, `--version V` | the build configuration, the version |
| `--zip`, `--symbols`, `--console` | turn on what the keys below of the same names do |
| `--vc-runtime require\|app-local` | see "Visual C++ runtime" |
| `--dotnet FILE` | the dotnet to build with |

Exit codes: 0 made, 1 not made, 2 the call is wrong.

## To set a game up

1. Name the game's program in `codex.project.json`:

```json
"Export": {
  "Project": "Client/Kite.csproj",
  "Product": "Kite", "Version": "0.1.0", "Company": "...", "Icon": "Art/icon.png",
  "Exclude": ["Maps/Test/"],
  "Required": ["Baked/Navigation/*.nav"],
  "Zip": true
}
```

2. Let the program find its content beside itself: `Content` in `AppContext.BaseDirectory` (`Samples/Pond/Client/Program.cs`, `FindContent`).
3. Put `/Export/` into `.gitignore`.
4. Export, then start the result on a PC that has no developer tools.

## The keys

Paths are from the project's folder. A key that is not known is an error.

| Key | Default | |
| --- | --- | --- |
| `Project` | `Build` | the `.csproj` of the game's program |
| `Out` | `Export/<Executable>` | replaced each time; a folder with other things in it is refused |
| `Configuration` | `Release` | |
| `Product`, `Company`, `Copyright`, `Description` | `Name`; none | what Windows shows of the program |
| `Version` | the project's | `1.2.3` or `1.2.3-beta` |
| `Executable` | the assembly's name | the program's file name, without `.exe` |
| `Icon` | the project's | a square `.png` (256 or larger) or an `.ico` |
| `Console` | `false` | keeps the console window |
| `Symbols` | `false` | debug symbols, in `<Out>-symbols`, never in the game |
| `Zip` | `false` | also `<Executable>-<version>-win-x64.zip` beside the folder |
| `Before` | none | commands run first, in the project's folder: the game's bakes |
| `Properties` | none | more MSBuild properties for the publish |
| `CopyContent` | `true` | `false`: the game's publish copies its content itself; `Exclude` and `Required` still count |
| `ContentFolder` | `Content` | where it goes in the export |
| `Include`, `Exclude` | `["**"]`, none | which content files go along |
| `KeepToolFiles` | `false` | also takes `.psd`, `.blend`, `.fbx`, `import.json` and the like (`ExportSettings.ToolFiles`) |
| `Scenes` | `Baked`, or `Own` when there is a `Bake` | `Baked`: sources stay out, each scene's stock bake must be there. `Own`: sources stay out, name what your bake makes under `Required`. `Source`: they go along |
| `Required` | none | patterns that must each match a file that goes along |
| `Remove` | none | files of the publish that are not for players |
| `Notices` | none | licence files of what the game itself brings |
| `VcRuntime`, `VcRuntimeFolder` | `Require` | see below |

Patterns: `*.psd` is a name in any folder; `Maps/*.json` starts at the content folder; `**` is any folders; `Maps/` is all of that folder.

## What it does

1. Runs `Before`, then the imports of `Sources`. A failed import ends it.
2. Checks the content: baked scenes, `Required`. It warns when a scene is newer than its bake.
3. `dotnet publish`, self-contained for `win-x64`, without a console window and with the link to the editor compiled out (`-p:CodexDevLink=false`, whatever the project says; it then checks `DevLinkServer.Compiled` in the result).
4. Takes out the shader compiler and other tools, symbols and logs, and copies the content.
5. Gathers notices into `Licenses/` with the index `THIRD-PARTY.txt`: the NuGet packages', .NET's, the engine's (`Content/Licenses`) and those under `Notices`.
6. Writes `REQUIREMENTS.txt` and `codex-export.json` (version, and each file's size and SHA-256), prints sizes, packs the zip.

The result takes the place of the last export only when all of it worked. Everything among the content that is not left out goes along, `*.timeline.json`,
`*.material.json`, `*.meshmaterials.json`, effects (`.cfx`), films (`.mpg`) and Gum projects included.

## Visual C++ runtime

The native libraries (Jolt, SDL, VMA) need Microsoft's Visual C++ runtime, which a new Windows does not have.

- `Require`, the default: `REQUIREMENTS.txt` names it with Microsoft's address. An installer or a store runs `vc_redist.x64.exe` (Steam has it among its common redistributables).
- `AppLocal`: its libraries are copied beside the program. Microsoft allows that to holders of a Visual Studio licence, for the files of its redistributable folder, so they are taken from there and never from Windows. Not the default because it depends on that licence, and because Windows then does not update them.

## Limits

- Windows x64 only. The program is not signed: Windows warns about a download from an unknown maker.
- No single file, trimming or ahead-of-time compilation: assets, components and systems are found by reflection.
- The notices are what the packages say of themselves. Whether that is all a game owes is for whoever gives it away. OpenAL Soft is LGPL: it stays a library of its own (`OpenAL32.dll`) that a player can replace.
- The other games' own release scripts are untouched; `Before`, `CopyContent: false`, `Remove` and `Required` are there for taking them over.
- An export of `Samples/Pond` has been made on Linux. No exported game has been started yet.
