# Version, packages, API docs

## The version

One number for the whole engine: `CodexEngineVersion` in `Tools/Packaging/Packaging.props`. It is the version of every assembly and package.

- `0.y.z` while the engine changes a lot: `y` goes up when a game that builds on it must change something, or a file format or bake must be made again; `z` for all else.
- From `1.0.0` on: the first number for what breaks, the second for what is new, the third for repairs.
- The assembly version has only the first two numbers, so an assembly built for 0.1.0 loads beside 0.1.5.
- `x.y.z-label` for something in between.

To release a version:

1. In `CHANGELOG.md` give the top entry its number and date, with what breaks under **Breaks**.
2. Set `CodexEngineVersion`.
3. Commit, and tag the commit `v<version>`.

A game that has the engine as a submodule pins a commit and needs none of this.

## NuGet packages

`Tools/Pack.ps1 [-Version x.y.z]` makes them in `artifacts/packages`. **It publishes them nowhere, and nothing here does.** Use them from a folder:
`dotnet nuget add source <folder> --name CodexEngine`.

| Package | Holds |
| --- | --- |
| `CodexECS`, `CodexNetworking` | the libraries |
| `CodexEngine.Runtime` | simulation, prefabs, scenes, physics |
| `CodexEngine.Framework` | the framework; brings its compiled effects and notices into `Content` beside the program |
| `CodexEngine.Rendering`, `CodexEngine.Devices` | the stock frame with its compiled effects, input and sound |
| `CodexEngine.Import` | the importers |
| `CodexEngine.Ui` | screens; the engine's own build of Gum is inside, as it has no package |
| `CodexEngine.EditorApi` | the contract of editor extensions |
| `CodexEngine.ShaderCompiler` | makes `.cfx` of a project's `@(ShaderSource)` in `$(ShaderOutputDir)`; large, as it carries Slang |

- A project is packed when it sets `IsPackable` and a `Description`. The editor and the tools are not packages: a game that wants them takes the submodule, which stays the usual way.
- The engine as a whole has **no licence file**, so the packages name no licence, and whoever gets one has no stated right to use it. Settle that before giving any away. `CodexNetworking` has its own (`LICENSE.md`).
- They have been made, but no game has been built with them.

## Documentation of the code

- Building `CodexEngine.sln`, or anything with `-p:CodexDocs=true`, writes the XML file beside each assembly. A game that builds the engine's projects inside its own solution gets none. A public member without a comment is no warning.
- `Tools/ApiDocs.ps1 [-Out folder]` writes the public API with its comments as Markdown to `artifacts/api` (not committed): a file per namespace, `README.md` as the index. It is a tool of our own over reflection (`Tools/ApiDocs`); `codex-apidocs <assembly>` takes others that lie beside it.

## The build on GitHub

`.github/workflows/build.yml`, on each push to `main`, each pull request, and by hand:

- Windows: the whole solution with shaders and the sample, the packages, an export of the sample. Packages, editor and exported sample are files of the run for 14 days.
- Linux: the libraries, the command line tools, a new game out of the template, the API docs.
- The tests run only when it is started by hand with `tests` ticked.
