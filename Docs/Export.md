# Export

Packs any project with a `codex.project.json` into what a player can start.

| `--platform` | Made on | Gives | State |
| --- | --- | --- | --- |
| `windows` (win-x64) | any | a folder with `<Executable>.exe` | made; not started by us |
| `linux` (linux-x64) | any | a folder with the program | `Samples/Pond` runs, on Mesa's software driver |
| `macos` (osx-arm64) | any; signed for players only on a Mac | `<Executable>.app` | made on Linux; **not tried on a Mac** |
| `android` (android-arm64) | any with .NET's Android workload | `.apk`, `.aab` | `Samples/Pond` runs in the emulator (built for x86-64); **not tried on a phone**. Needs the "Native libraries for phones" |
| `ios` (ios-arm64) | a Mac with Xcode; its project anywhere | `.ipa` | project written; **no app built yet**. Needs the same libraries |

- In the editor: `TOOLS` (`J`), `EXPORT`.
- Command: `dotnet run --project Tools/Export/CodexEngine.ExportTool.csproj -c Release -- --project <root> --platform linux,macos` (`codex-export`), or `CodexEditor.exe --export --project <root>`.

| Option | |
| --- | --- |
| `--platform P` | one or several, `linux,macos`; else the key `Platform` |
| `--out DIR` | the folder, in place of `Out`; with several platforms each adds `-<platform>` |
| `--build-number N` | the number of the build for the stores of phones |
| `--project-only` | phones: writes the app's project and does not build it |
| `--config C`, `--version V` | the build configuration, the version |
| `--zip`, `--symbols`, `--console` | turn on what the keys below of the same names do |
| `--vc-runtime require\|app-local` | see "Visual C++ runtime" |
| `--dotnet FILE` | the dotnet to build with |

Exit codes: 0 made, 1 not made, 2 the call is wrong.

What a player gets (Windows; for Linux the same with `Kite` for the program):

```
Kite/
  Kite.exe            starts the game
  REQUIREMENTS.txt    what the PC needs
  codex-export.json   version and hashes
  Game/               .NET, libraries, Content, Licenses
```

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

2. Let the program find its content by `Content` in `AppContext.BaseDirectory`, which is `Game/` on Windows and Linux, and not by `Environment.ProcessPath` or the working directory (`Samples/Pond/Client/Program.cs`, `FindContent`).
3. Put `/Export/` into `.gitignore`.
4. Export, then start the result on a machine that has no developer tools.

## The keys

Paths are from the project's folder. A key that is not known is an error.

| Key | Default | |
| --- | --- | --- |
| `Project` | `Build` | the `.csproj` of the game's program |
| `Platform` | `Windows` | what is made when the command names nothing: `Windows`, `Linux`, `MacOS`, `Android`, `IOS` |
| `Out` | `Export/<Executable>`, with `-<platform>` for all but Windows | replaced each time; a folder with other things in it is refused. It is that of `Platform`; other platforms add their name |
| `Configuration` | `Release` | |
| `Product`, `Company`, `Copyright`, `Description` | `Name`; none | what the system shows of the program |
| `Version` | the project's | `1.2.3` or `1.2.3-beta`. Apple is given the numbers alone |
| `BuildNumber` | `1` | stores of phones want a larger one each time |
| `Identifier` | none; macOS makes one of `Company` and `Product` | `com.company.game`, needed for phones. A store never lets it change |
| `Executable` | the assembly's name | the program's file name, without `.exe` |
| `Folder` | `Game` | Windows and Linux: the folder with everything but the program. `""`: all beside the program |
| `Sign` | none | Windows: a command that signs `{file}`, see "Windows' warning" |
| `Icon` | the project's | a square `.png` (256 or larger, 1024 for Apple) or an `.ico`, which only Windows takes |
| `Console` | `false` | keeps the console window |
| `Symbols` | `false` | debug symbols, in `<Out>-symbols`, never in the game |
| `Zip` | `false` | also `<Executable>-<version>-win-x64.zip` beside the folder; for Linux and macOS a `.tar.gz`, which keeps what may be started |
| `Before` | none | commands run first, in the project's folder: the game's bakes |
| `Properties` | none | more MSBuild properties for the publish |
| `CopyContent` | `true` | `false`: the game's publish copies its content itself; `Exclude` and `Required` still count |
| `ContentFolder` | `Content` | where it goes, from `Folder` |
| `Include`, `Exclude` | `["**"]`, none | which content files go along |
| `KeepToolFiles` | `false` | also takes `.psd`, `.blend`, `.fbx`, `import.json` and the like (`ExportSettings.ToolFiles`) |
| `Scenes` | `Baked`, or `Own` when there is a `Bake` | `Baked`: sources stay out, each scene's stock bake must be there. `Own`: sources stay out, name what your bake makes under `Required`. `Source`: they go along |
| `Required` | none | patterns that must each match a file that goes along |
| `Remove` | none | patterns, from `Folder`, of files of the publish that are not for players |
| `Notices` | none | licence files of what the game itself brings |
| `VcRuntime`, `VcRuntimeFolder` | `Require` | see below |
| `ProjectOnly` | `false` | as `--project-only` |
| `MacOS`, `Android`, `IOS` | | the parts below |

Patterns: `*.psd` is a name in any folder; `Maps/*.json` starts at the content folder; `**` is any folders; `Maps/` is all of that folder.

## What it does

1. Runs `Before`, then the imports of `Sources`. A failed import ends it.
2. Looks at the content: baked scenes, `Required`. What is missing it says, and goes on, as the game's build may make it (`Tools/GameContent.targets`). After the publish it looks again: what is still missing ends the export, and a scene newer than its bake gives a warning.
3. `dotnet publish`, self-contained for the platform (for phones: for no system in particular), without a console window and with the link to the editor compiled out (`-p:CodexDevLink=false`, whatever the project says; it then checks `DevLinkServer.Compiled` in the result).
4. Takes out the shader compiler and other tools, symbols and logs, and copies the content.
5. Gathers notices into `Licenses/` with the index `THIRD-PARTY.txt`: the NuGet packages', .NET's, the engine's (`Content/Licenses`) and those under `Notices`.
6. Windows: runs `Sign` for the program and each library without a signature, and checks that each has one.
7. Writes `REQUIREMENTS.txt` and `codex-export.json` (version, and each file's size and SHA-256), prints sizes, packs the folder.

The result takes the place of the last export only when all of it worked. Everything among the content that is not left out goes along, `*.timeline.json`,
`*.material.json`, `*.meshmaterials.json`, effects (`.cfx`), films (`.mpg`) and Gum projects included.

## Windows' warning

Windows (SmartScreen) says "Windows protected your PC" about a program that was downloaded and whose maker it does not know. Nothing in the
program or its folder turns that off: it needs a signature by a certificate that Windows trusts (Azure Artifact Signing, or a code signing
certificate of a certificate authority; one made by oneself does not count). With a new certificate the warning can stay until enough
people have started the game. Steam and other stores that start the game themselves mostly do not cause it.

```json
"Sign": "signtool sign /fd SHA256 /tr http://timestamp.acs.microsoft.com /td SHA256 /dlib \"%SIGN_DLIB%\" /dmdf \"%SIGN_METADATA%\" \"{file}\""
```

The command runs in the project's folder. Keep passwords in environment variables: the file is committed and the line is in the log.
On your own PC, before unpacking a downloaded zip: `Unblock-File Kite-1.0.0-win-x64.zip` in PowerShell, or its Properties, "Unblock".

## Console window

An export never opens one unless `Console` is on. For other builds:

- `<OutputType>WinExe</OutputType>` in the program's project: none is ever opened.
- With `Exe`, the constructor of `Game` closes a console that Windows opened for the game alone, after it was seen for a moment. One it was started
  from (a shell, a `.cmd`) stays. The runtime option `CodexEngine.KeepConsole` (`<RuntimeHostConfigurationOption Include="CodexEngine.KeepConsole" Value="true" />`) keeps it.
- A `.cmd` that starts the game opens a window of its own: let it use `start "" Kite.exe`.

## A game with a publish of its own

To get the same layout, import `Tools/ProgramAbove.targets` at the end of the program's `.csproj` and publish into the inner folder:
`dotnet publish Kite.csproj -c Release -o Player/Game -p:CodexProgramAbove=true` makes `Player/Kite.exe`.

## Linux

The folder is started by the program in it. `REQUIREMENTS.txt` says which glibc the native libraries ask for (2.34 with today's: Ubuntu 22.04, Debian 12, SteamOS 3).
The player needs a Vulkan 1.3 driver and Vulkan's loader; both come with Mesa and with NVIDIA's driver. The icon lies beside the program for a `.desktop` file; none is written.

## macOS

`<Executable>.app` for Apple's own processors, macOS 15 or later (what BRUTAL's libraries are built for). macOS has no Vulkan: MoltenVK (NuGet `Silk.NET.MoltenVK.Native`) goes along as `libvulkan.1.dylib` and turns it into Metal.

| Key of `MacOS` | Default | |
| --- | --- | --- |
| `SignIdentity` | none | the certificate, `Developer ID Application: ...`. None: signed for no one, which runs on the Mac that made it |
| `NotaryProfile` | none | the profile `xcrun notarytool store-credentials` made. With it Apple notarizes the game, and the ticket is put into the `.app` |
| `Entitlements` | those .NET needs | a file in their place |
| `MinimumVersion` | what the native libraries say | |
| `Category` | `public.app-category.games` | |

- **Export on a Mac to give it away.** Elsewhere only the program itself is signed, so a Mac refuses the `.app` once it was downloaded.
- `Contents/MacOS` holds only the program that starts .NET; the game and its content are in `Contents/Resources`, and that is `AppContext.BaseDirectory`. Write nothing there: a changed `.app` loses its signature.

## Phones

The game is the same: its `Main`, its assemblies, its content. The export writes a small project around them (`Export/Shell`), which starts SDL and calls `Main`, and lets the platform's SDK build it.

1. Have the tools. Android: `dotnet workload install android`, Android's SDK (`ANDROID_HOME`) and a JDK (`JAVA_HOME`). iOS: a Mac, Xcode, `dotnet workload install ios`.
2. Build the native libraries no package has (the next section) and name their folder.
3. Name the app, and the keys:

```json
"Export": {
  "Identifier": "com.company.kite", "BuildNumber": 1, "Icon": "Art/icon.png",
  "Android": { "Natives": "Native/Android", "Keystore": "../keys/kite.jks", "KeyAlias": "kite" },
  "IOS": { "Natives": "Native/IOS", "SignIdentity": "Apple Distribution: ...", "Provision": "Kite Store" }
}
```

| Key of `Android` and `IOS` | Default | |
| --- | --- | --- |
| `Natives` | none | the folder with the libraries of the next section |
| `Orientation` | `Landscape` | or `Portrait`, `Any` |
| `Identifier` | the export's | |
| `Properties` | none | more MSBuild properties for the app's project |
| `MinimumApi` (Android) | `33` | Android 13: the first with Vulkan 1.3 |
| `Keystore`, `KeyAlias` (Android) | the debug key, which no store takes | the passwords are read from the environment, `CODEX_KEYSTORE_PASSWORD` and `CODEX_KEY_PASSWORD` (left out when they are the same), and are never on a command line |
| `MinimumVersion` (iOS) | `16.0` | |
| `SignIdentity`, `Provision` (iOS) | what Xcode finds | |

`--project-only` writes the app's project into the export's folder, to be opened, changed or built elsewhere: `dotnet publish <Executable>.csproj -c Release`. That is how an app for iOS begins on a PC. After a change to `Start.cs` of an Android app delete its `bin` and `obj` first: built over the last one, it ends at the start with an `UnsatisfiedLinkError` (seen with .NET's workload 36.1).

What is different on a phone:

- **Android:** content is written out of the app at the first start of each version, as the engine reads files; it takes its size twice. **iOS:** it is read where it is. On both the content folder is `AppContext.BaseDirectory`, and it is not for writing: saves go to `Environment.SpecialFolder.LocalApplicationData`.
- In the background a game does not draw (its `Update` goes on until the system stops it); Android gives it a new surface when it comes back, and the device goes on with that one.
- A GPU without BC textures, as most phones have, is given them unpacked: the same picture, four to eight times the memory. `CODEX_DECODE_TEXTURES=1` does the same on a PC, to see how long loading takes.
- The game fills the screen whatever `IsFullScreen` says; the system's bars come with a swipe.
- What stops a game on Android is in the system's log under `Codex`: `adb logcat -s Codex`.
- There is no mouse and keyboard. Touches come through `TouchPanel` and as a mouse; buttons on the screen are the game's to make.
- `Before` and the imports run on the machine that exports, as for PCs. Child processes, other programs and the link to the editor are not there.

## Native libraries for phones

BRUTAL's packages have their native libraries for PCs only. SDL (NuGet `ppy.SDL3-CS`), OpenAL Soft (`MonoGame.Library.OpenAL`) and MoltenVK are taken from packages that have them for phones; Vulkan is Android's own. Three are left:

| Library | From | |
| --- | --- | --- |
| `vma` | Vulkan Memory Allocator, `vk_mem_alloc.h` | `Tools/Native` builds it |
| `stb` | `stb_image.h`, `stb_image_write.h` | `Tools/Native` builds it |
| `jolt` | Jolt's sources, the version BRUTAL's bindings are of | `Tools/Native` builds it, with a C interface of our own (`jolt.cpp`) |

Their names are `lib<name>.so` for Android (arm64-v8a) and `lib<name>.a` for iOS (arm64). `Tools/Native/CMakeLists.txt` begins with the commands for both.

BRUTAL's own C interface to Jolt is not published, only what its C# side asks of it. `jolt.cpp` answers the same names: the 475 functions of `jolt.functions.txt`, which is what the engine reaches, of BRUTAL's 3246. `NativeFunctionTests` fails when the engine calls one that is not among them. A game that calls `Brutal.JoltApi` itself, past the engine, may need more: such a call ends with `EntryPointNotFoundException` on a phone. Write it into `jolt.cpp` and the list. With a new version of `Ahwoo.BRUTAL.Jolt`, take the Jolt its sources name and run the physics tests on the library (put it in place of the package's in a copy of the tests' folder).

An export without them ends before the app is built and names what is missing; with `--project-only` it warns, and they can be put into the project's folder `natives` (Android: `natives/arm64-v8a`).

## Visual C++ runtime

Windows alone. The native libraries (Jolt, SDL, VMA) need Microsoft's Visual C++ runtime, which a new Windows does not have.

- `Require`, the default: `REQUIREMENTS.txt` names it with Microsoft's address. An installer or a store runs `vc_redist.x64.exe` (Steam has it among its common redistributables).
- `AppLocal`: its libraries are copied beside the program. Microsoft allows that to holders of a Visual Studio licence, for the files of its redistributable folder, so they are taken from there and never from Windows. Not the default because it depends on that licence, and because Windows then does not update them.

## Limits

- One processor for each platform: Intel and AMD on Windows and Linux, Apple's own on macOS, 64-bit ARM on phones. BRUTAL has no libraries for others.
- Without `Sign` a Windows program is not signed.
- No single file, trimming or ahead-of-time compilation, but for iOS, which compiles everything ahead: assets, components and systems are found by reflection.
- The notices are what the packages say of themselves. Whether that is all a game owes is for whoever gives it away. OpenAL Soft is LGPL: on PCs and Android it stays a library of its own that a player can replace. On iOS it is linked into the program, for which the LGPL asks more: see to that before giving an app away.
- The other games' own release scripts are untouched; `Before`, `CopyContent: false`, `Remove` and `Required` are there for taking them over.
- **What was tried** (with `Samples/Pond`): the export for Linux was made and started on Linux (window and picture; the machine had no sound device), also with textures unpacked as on phones and with `vma` and `stb` from `Tools/Native`. The export for macOS was made on Linux and read through; no Mac has started it. For Android the signed `.apk` and `.aab` were built for arm64 with the three libraries of `Tools/Native`, **which no phone has started yet**. The same app built for x86-64 runs in Google's emulator (Android 14): picture, touches, physics, leaving the game and coming back, a setting changed meanwhile. The arm64 `jolt` passed the physics tests under an emulated ARM processor on Linux. Sound on a phone and the speed there are unknown. For iOS the project was written and its start compiled against Apple's assemblies; no app has been built.
- `Brutal.Vulkan` looks for Vulkan on Windows, Linux and macOS only. The copy in an app is changed to take a phone for a Linux (`PortableExecutable.FindVulkanOnPhones`); a version that asks in another way ends the export with a word about it.
- No exported game has been started on Windows yet; the layout, the start through the moved program and the closing of the console were tried with a small program under Wine.
