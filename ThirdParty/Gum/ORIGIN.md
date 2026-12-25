# Gum runtime (FNA)

`src/` holds the sources of Gum's FNA runtime, built from source by `Ui/CodexEngine.Ui.csproj` against the engine's
framework (`Framework`, the XNA API forked from FNA, on Vulkan) in place of the NuGet package `Gum.FNA` 2026.11.2.1 it was released as.

- Upstream: [vchelaru/Gum](https://github.com/vchelaru/Gum), tag `Release_November_02_2026`, commit
  `ad035443f8664fc4db9862b3e49e13dc41a3e8a4`. MIT: `src/LICENSE`, and `Notices/` for what ships to `Content/Licenses`.
- What is here: exactly the files the two upstream projects compile and embed (`GumCommon/GumCommon.csproj` and
  `MonoGameGum/FnaGum/FnaGum.csproj`, listed with `dotnet msbuild <project> -getItem:Compile -getItem:EmbeddedResource`),
  in the upstream folder layout, plus those two project files. 474 files, 5.4 MB. The NuGet packages GumCommon
  references (BrotliSharpLib, SharpCompress, CsvHelper, FlatRedBall.InterpolationCore) restore from nuget.org through
  `src/NuGet.Config`.
- The Gum tool (`Engine/Tools/EditUi.ps1`) stays the release of the same tag, so the tool and the runtime read the
  project files the same way.

## Changes to the upstream files

Every change in a `.cs` file is marked with a `CodexEngine` comment. To move to a newer release: copy that release's
files the same way, then carry these changes over (or drop the ones upstream has made).

Project files:

1. Both projects target `net10.0` only (upstream: `net8.0`, and `netstandard2.1` for GumCommon); `FnaGum.csproj`
   references `../../../../../Framework/CodexEngine.Framework.csproj` (was FNA's `FNA.Core.csproj`).
2. `FULL_DIAGNOSTICS` is defined in Debug only. The released package defines it in Release too, and it turns on
   checks that allocate every frame (a `ToHashSet` of the gamepads in `FormsUtilities.UpdateGamepads`, among others):
   that was 296 of the 328 bytes a frame Gum allocated.
3. No XML documentation output, analyzers off, the upstream projects' warnings quieted (`NoWarn`), and
   `System.Numerics.Vectors` 4.5.0 dropped (part of .NET 10).
4. `FnaGum.csproj` knows the engine's `Checked` configuration and treats it as Release (without it the build lacks the project's symbols and fails).

Sources, each removing an allocation that happened every frame:

| File | Change | Bytes a frame before |
|---|---|---|
| `MonoGameGum/Input/Cursor.cs`, `Cursor.MonoGame.cs` | the touches kept as a count and the first point for this frame and the last, read into a buffer kept for the cursor's life through FNA's `TouchPanel.CopyState` (an engine addition, `Framework/ORIGIN.md`). `GetTouchCollection` stays for code that wants a collection; the cursor reads through the new virtual `ReadTouches` | 32 (FNA's `TouchPanel.GetState()` makes a new collection each call, with or without a touch device) |
| `MonoGameGum/Input/Keyboard.cs` | `IInputReceiverKeyboard.KeysTyped` returns an empty array when nothing was typed, else a list kept for the keyboard's life, instead of a `yield` iterator | about 40 per key combination checked, for the focused control each frame (Enter, Space, Tab, Shift+Tab...) |
| `GumRuntime/InteractiveGue.cs` | the focused control's preview pass reuses one `RoutedEventArgs` | 24 for each level above the focused control |
| `MonoGameGum/Forms/FormsUtilities.cs` | the loops that raise the modal and popup roots index the layers instead of a `foreach` over a `ReadOnlyCollection` | 40 while a modal screen is up |
| `GumRuntime/GraphicalUiElement.cs` | `FillColor`, `StrokeColor` and `DropshadowColor` report their channels by literal names | 96 each time such a colour is set |
| `GumRuntime/GraphicalUiElement.cs`, `.Suspension.cs`, `.UpdateLayout.cs` | the layout record a hidden element keeps (`DirtyState`) is reused: the one a layout clears is kept as a spare for the next `MakeDirty` | about 40 each time an element is hidden and shown again (a HUD line, a panel's rows), found by GTA-Like's phone (`frames` gate, scene `phone`) |
| `GumRuntime/GraphicalUiElement.Properties.cs` | `Visible`'s check for ratio-sized siblings indexes `Parent.Children` instead of a `foreach` over the `ObservableCollection` | an enumerator on each visibility change |
| `GumCommon/HostServices/GumHotReloadManager.cs` | `Update` makes its list of changed files only when a reload is due, not before it looks | 32 with hot reload on (dev builds), found by GTA-Like's C5 in the game's own frame |
| `GumCommon/HostServices/GumHotReloadManager.cs` | `Update` returns before it reads the clock when no change is pending (`_pendingReload`, the changed files' count, read without the lock) | 32 now and then with hot reload on: `DateTime.UtcNow` makes a new leap-second cache object each time its old one runs out, found by GTA-Like's `frames` gate (2026-12-21, scenes `junction` and `loopback`, more often on a loaded machine) |

Measured with `GtaLike.exe --ui <screen> --frames 600 --alloc` (Design/Ui.md 11 of GTA-Like): Gum allocated 0 bytes
a frame with no screen, the HUD and the modal pause menu, before 328, 328 and 328 + 256.

Sources, for scripts Gum does not lay out (off until `Ui/UiFonts.cs` installs itself):

| File | Change |
|---|---|
| `RenderingLibrary/Graphics/IWrappedText.cs` | `IWrappedTextExtensions.ComplexLayout`, asked before Gum wraps a text, and `CharactersShown` |
| `MonoGameGum/GueDeriving/TextRuntime.cs` | the check for characters a font lacks looks at `CharactersShown` |
| `RenderingLibrary/Graphics/Text.cs`, `MonoGameGum/Forms/Controls/TextBoxBase.cs` | `Text.IsEdited`, set for a text box's text, whose characters are counted |
