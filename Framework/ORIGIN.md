# Framework: forked from FNA 26.11

`Xna/` holds the managed API of FNA 26.11, forked as the engine's own framework (`CodexEngine.Framework.csproj`,
`Docs/Vulkan-port.md`). The release archive SHA-256 was `6F48A205F32E2160032FC49E7CB0B0CFB820F5761D2A5AFEB01FCA894BD448D6`.
[FNA 26.11 release](https://github.com/FNA-XNA/FNA/releases/tag/26.11)

FNA's native libraries (FNA3D, FAudio, the FNA build of SDL3, Theorafile) are no longer used: the GPU backend is
`Vulkan/` on BRUTAL's Vulkan bindings, audio is OpenAL Soft (`Brutal.OpenAl`) and SDL3 comes with `Brutal.Sdl`.
`Reference/FNA3D.cs.txt` keeps FNA's FNA3D binding as the reference for the `Gpu` facade that replaced it.

The FNA licence (MS-PL) and the notices of what ships are in `Notices/` and go to the player's `Content/Licenses`.

## Engine changes to the FNA sources

- `Xna/Input/Touch/TouchPanel.cs`: `CopyState(TouchLocation[] into)` added. It copies the touches `GetState()` would
  return into the caller's buffer and returns how many, allocating nothing (`GetState()` makes a new collection every
  call). Gum's cursor reads touches through it (`ThirdParty/Gum/ORIGIN.md`). `GetState()` is unchanged.
