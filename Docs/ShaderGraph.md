# Shader graphs

A material's own effect (`Docs/Materials.md`, "An effect of its own") put together of nodes in the editor, in place of Slang written by hand. A graph is a text file in the content folder, `Shaders/lava.shadergraph.json`. Its generator writes a `.slang` that keeps the contract at the top of `Rendering/Shaders/MaterialPasses.inc.slang`; compiled, that is `Shaders/lava.cfx` beside it. A material names the effect, as it would any other.

| Part | Where |
| --- | --- |
| The file, the kinds of nodes, the generator (no window, no device) | `Runtime/ShaderGraphs` |
| What the nodes call | `Rendering/Shaders/MaterialGraph.inc.slang` |
| The tool, the build step, three samples | `Tools/ShaderGraph` |
| The editor's `GRAPHS` (G) | `Editor/ShaderGraph*.cs`, `Docs/Editor.md`, "The shader graphs" |

## Making one

1. `GRAPHS` (G) in the editor. Type `Shaders/lava` in the box and press `NEW`. It has one node, the `Output`.
2. `A` adds a node; drag from pin to pin. The picture follows a few seconds after the last change (0.6 s of rest, then the compiler).
3. `PARAMETERS`, `+`: what a material may set, with its default, range and tooltip. Changing a default needs no compiler.
4. `SAVE` writes the graph and builds `Shaders/lava.cfx`. What is wrong is listed under the nodes; a click shows the node, also for what the Slang compiler says.
5. `MATERIAL` writes a `.material.json` with the effect, the parameters' defaults and the `Alpha` the graph asks for, and opens it.

## Building with the game

The `.cfx` is made of the graph and need not be kept in the repository. In the game's project:

```xml
<ItemGroup>
  <ProjectReference Include="Engine/Tools/ShaderGraph/CodexEngine.ShaderGraph.csproj" ReferenceOutputAssembly="false" />
</ItemGroup>
<Import Project="Engine/Tools/ShaderGraph/CompileGraphs.targets" />
```

Every build then makes the effects of the graphs in `Content/` that are not built as they are now. `ShaderGraphContent` names another content folder. `ShaderGraphCopy=true` is for a game whose build copies its content to the output: effects made in this very build go along. A mistake in a graph fails the build and names the graph and the node.

By hand:

```
dotnet run --project Tools/ShaderGraph -c Release -- --content <game>/Content            all that are out of date
dotnet run --project Tools/ShaderGraph -c Release -- --content <game>/Content Shaders/lava --anew
CodexEditor.exe --project <game> --build-graphs [Shaders/lava] [--anew]                  the same, without the SDK
```

A graph is out of date when the source made of it is another than the one kept from the last build (`obj/shadergraphs`; the editor's `.codex/graphs`), or the engine's shaders or the tool are newer than the effect. An effect takes about five seconds, less in a run that makes several. Subgraphs have none.

## The file

```json
{
  "Version": 1,
  "Kind": "Material",
  "Parameters": [
    { "Name": "Hot", "Type": "Color", "Default": [1, 0.2, 0, 1], "Tooltip": "The colour of the cracks" },
    { "Name": "Glow", "Type": "Float", "Default": 6, "Min": 0, "Max": 40 },
    { "Name": "Map", "Type": "Texture", "Default": "Textures/rock.btex", "Filter": "Linear", "Address": "Wrap" }
  ],
  "Nodes": [
    { "Id": 1, "Kind": "Output", "At": [600, 0], "Inputs": { "BaseColor": "3.RGBA", "Roughness": 0.9, "Emission": "4.Value" } },
    { "Id": 2, "Kind": "Parameter", "Settings": { "Name": "Map" } },
    { "Id": 3, "Kind": "Texture", "Inputs": { "Texture": "2.Value" } },
    { "Id": 4, "Kind": "Multiply", "Inputs": { "A": "5.Value", "B": "6.Value" } },
    { "Id": 5, "Kind": "Parameter", "Settings": { "Name": "Hot" } },
    { "Id": 6, "Kind": "Parameter", "Settings": { "Name": "Glow" } }
  ]
}
```

| Field | |
| --- | --- |
| `Version` | 1. A newer one is refused |
| `Kind` | `Material`: it ends in one `Output`. `Subgraph`: a node for other graphs |
| `Skinned` | `true`: builds `lava.skinned.cfx` too, for meshes with bones |
| `Tooltip` | what it is for; the add menu shows a subgraph's |
| `Parameters` | `Name`, `Type` (`Float`, `Float2`, `Float3`, `Float4`, `Color`, `Texture`), `Default`, `Min`, `Max`, `Tooltip`; a texture's `Filter` (`Anisotropic`, `Linear`, `Point`) and `Address` (`Wrap`, `Clamp`, `Mirror`) |
| `Nodes` | `Id` (from 1), `Kind`, `At` (its place in the editor), `Inputs`, `Settings`; a `Custom`'s `Ports`, a `Ramp`'s `Stops` (`[place, r, g, b]`) |
| an input | `"3.RGBA"`: node 3's output `RGBA`. A number, or 2 to 4 in brackets. Left out: the port's own default (uv, the mesh's normal, ...) |
| `Comments` | `At`, `Size`, `Text`: frames in the editor |

A kind, input, setting or field that does not exist is an error that names it.

## Rules

- **Types.** One number serves as many as are asked for (as a colour: grey, alpha 1). Three become four with 1 as the last. Of more than are asked for, the first are taken. Two do not become three: `Combine` says what the third is. The maths nodes take whatever comes and work with as many parts as the widest input has.
- **Colours are linear.** `Texture` reads a picture as `Colour` (display-encoded, made linear) or as `Data` (roughness, normals, heights).
- **The Output.** What is given nothing is as the material's own fields and maps say (`Rest`: `Material`), or white, rough and not metal (`Plain`, which reads none of them and is cheaper). The entity's `MaterialTweak` still tints, glows and roughens what the graph gives. `Alpha` counts by the material's `Alpha` field; with `Cutoff` the graph cuts by itself. Either way the shadow has the same holes.
- **Vertices.** `Offset` moves them, in the picture and in the shadow. It runs before there are pixels, so nodes marked "Pixels only" are refused there, with a message at the node. `TextureLevel` reads a texture where `Texture` cannot.
- **`Custom`** holds Slang: an expression of its inputs, or lines that end in a `return`. It may call what `MaterialSurface.inc.slang` and `MaterialGraph.inc.slang` have, and `Seconds`. Set `Stage` to `Pixel` when it uses `ddx`, `ddy` or `Sample`.
- **Subgraphs.** Its parameters are the node's inputs, each `Result` an output. One may hold others, not itself. They are written into the graph that uses them, so they cost no call.
- **What is written.** Only nodes the Output needs, equal work once, always the same text for the same graph. Each line ends in the number and kind of its node (`12/3`: node 3 of the subgraph that is node 12). `SLANG` in the editor shows it. A parameter nothing uses is not in the effect.

## The nodes

*Slanted*: a setting, not an input. `CodexEngine.ShaderGraph --nodes` prints this table.

| Node | Inputs | Outputs | |
| --- | --- | --- | --- |
| **Ends** | | | |
| `Output` | BaseColor, Alpha, Cutoff, Normal, Roughness, Metalness, Occlusion, Emission, Clearcoat, ClearcoatRoughness, Scatter, Offset, *Rest* |  | The surface. What is given nothing is as the material's own fields say |
| `Result` | Value, *Name*, *Type* |  | An output of the node this graph is in others |
| **Values** | | | |
| `Parameter` | *Name* | Value | One of the graph's parameters |
| `Float` | Value | Value | A number |
| `Float2` | Value | Value | Two numbers |
| `Float3` | Value | Value | Three numbers |
| `Float4` | Value | Value | Four numbers |
| `Color` | Value | Value | A colour, linear, with alpha |
| `Time` |  | Seconds, Sine, Cosine | The frame's clock, seconds, and waves of it |
| **Surface** | | | |
| `Position` |  | World, Object, Origin | Where the point is: in the world, in the mesh (before turn and size), and where the entity stands |
| `Normal` |  | Value | The mesh's normal, in the world |
| `UV` |  | Value | The mesh's uv |
| `VertexColor` |  | RGBA, R, G, B, A | The mesh's own colour, as it is displayed |
| `EntityValues` |  | XYZW, X, Y, Z, W | The entity's MaterialTweak.Custom: four numbers that mean what this graph makes of them |
| `Tint` |  | Tint, Glow, Roughness | The entity's changes: Tint over the displayed colour, Glow over what shines. The Output has them in already. Pixels only |
| `View` |  | ToEye, Distance | The way to the eye, unit, and how far it is, metres. Pixels only |
| `Fresnel` | Normal, Power | Value | 0 where the surface faces the eye, 1 at its rim. Pixels only |
| `DepthFade` | Metres | Value | 0 where the surface cuts into what is behind it, 1 from Metres before that. For Blend and Glass in a view with perspective; else 1. Pixels only |
| **Maths** | | | |
| `Add` | A, B | Value | A + B |
| `Subtract` | A, B | Value | A - B |
| `Multiply` | A, B | Value | A * B |
| `Divide` | A, B | Value | A / B |
| `Power` | A, B | Value | A to the power of B; A below 0 is 0 |
| `Modulo` | A, B | Value | What is left of A over whole times B, never below 0 for a B above it |
| `Min` | A, B | Value | The smaller |
| `Max` | A, B | Value | The larger |
| `Absolute` | X | Value | Without its sign |
| `Negate` | X | Value | -X |
| `OneMinus` | X | Value | 1 - X |
| `Reciprocal` | X | Value | 1 / X |
| `Sign` | X | Value | -1, 0 or 1 |
| `Floor` | X | Value | Down to a whole number |
| `Ceiling` | X | Value | Up to a whole number |
| `Round` | X | Value | To the nearest whole number |
| `Fraction` | X | Value | What is after the point |
| `SquareRoot` | X | Value | Of what is below 0: 0 |
| `Exponential` | X | Value | e to the power of X |
| `Logarithm` | X | Value | To the base e; of what is not above 0: of a very small number |
| `Sine` | X | Value | X in radians |
| `Cosine` | X | Value | X in radians |
| `Tangent` | X | Value | X in radians |
| `ArcSine` | X | Value | Radians |
| `ArcCosine` | X | Value | Radians |
| `ArcTangent` | Y, X | Value | The angle of the direction X, Y; radians |
| `Saturate` | X | Value | Held between 0 and 1 |
| `Clamp` | X, Min, Max | Value | Held between two values |
| `Lerp` | A, B, Share | Value | From A to B by the share |
| `InverseLerp` | A, B, X | Value | How far X is from A to B: 0 at A, 1 at B |
| `Smoothstep` | From, To, X | Value | 0 below From, 1 above To, and an S between. To is the larger one |
| `Step` | Edge, X | Value | 0 below the edge, 1 from it on |
| `Remap` | X, From, To, NewFrom, NewTo | Value | X, which goes from From to To, made to go from NewFrom to NewTo |
| `Posterize` | X, Steps | Value | In so many steps |
| `Select` | A, B, Yes, No, *Test* | Value | Yes where A compares so with B, else No |
| **Vectors** | | | |
| `Split` | In | X, Y, Z, W | Its parts |
| `Combine` | X, Y, Z, W | XY, XYZ, XYZW | Put together of parts |
| `Swizzle` | In, *Mask* | Value | Its parts in another order: 1 to 4 letters of xyzw or rgba |
| `Dot` | A, B | Value | The dot product |
| `Cross` | A, B | Value | The cross product |
| `Length` | In | Value | How long it is |
| `Distance` | A, B | Value | How far apart they are |
| `Normalize` | In | Value | As long as 1; nothing stays nothing |
| `Reflect` | In, Normal | Value | In, mirrored on a surface with that normal |
| **Colours** | | | |
| `Luminance` | Color | Value | How bright a linear colour is |
| `Saturation` | Color, Amount | Value | 0: grey, 1: as it is, above: stronger |
| `Contrast` | Color, Amount, Middle | Value | About a middle that stays |
| `Hue` | Color, Turn | Value | Turned round the circle of colours: 1 is once round |
| `Blend` | Under, Over, Share, *Mode* | Value | One colour laid over another |
| `ToLinear` | Color | Value | A colour as it is displayed, made linear |
| `ToDisplay` | Color | Value | A linear colour as it is displayed |
| `Ramp` | X | Color | Colours from left to right, by a number from 0 to 1 |
| **UV** | | | |
| `Tiling` | UV, Tiling, Offset | Value | So many times over, and shifted |
| `Panner` | UV, Speed, Time | Value | Moving, by so much a second |
| `Rotate` | UV, Angle, Center | Value | Turned about a point; radians |
| `Polar` | UV, Center | Value | x: how far from the middle, y: how far round, 0 to 1 |
| `Flipbook` | UV, Columns, Rows, Frame | Value | One picture of many in a texture, by its number from the upper left |
| `Parallax` | Heights, UV, Metres | Value | The uv shifted so that the eye looks into a height map: red, 1 the surface. Pixels only |
| **Textures** | | | |
| `Texture` | Texture, UV, *Read* | RGBA, RGB, R, G, B, A | A texture at a uv. Pixels only |
| `TextureLevel` | Texture, UV, Level, *Read* | RGBA, RGB, R, G, B, A | The same at a level of its own (0 the finest): the only one that can move vertices |
| `Triplanar` | Texture, At, Normal, Tiling, Sharpness, *Read* | RGBA, RGB, R, G, B, A | A texture laid on from three sides by a place, for a mesh without a good uv. Pixels only |
| **Normals** | | | |
| `NormalMap` | Texture, UV, Strength | Value | The mesh's normal bent by a normal map (green up): for the Output. Pixels only |
| `NormalUnpack` | Color | Value | The bump in a normal map's colour, read as Data: x along u, y up, z out of the surface |
| `NormalStrength` | Bump, Strength | Value | A bump made flatter or steeper |
| `NormalBlend` | A, B | Value | Two bumps together, the second on the first |
| `NormalToWorld` | Bump, UV | Value | A bump on the mesh's surface, along the uv it was read at: for the Output. Pixels only |
| `NormalFromHeight` | Height | Value | The mesh's normal bent by a height in metres, any pattern: for the Output. Pixels only |
| `TriplanarNormal` | Texture, At, Tiling, Sharpness, Strength | Value | The mesh's normal bent by a normal map laid on from three sides: for the Output. Pixels only |
| **Patterns** | | | |
| `Random` | At | Value | 0 to 1, another for each uv |
| `ValueNoise` | At, Scale | Value | Soft patches, 0 to 1 |
| `GradientNoise` | At, Scale | Value | Hills and hollows, 0 to 1 about .5 |
| `Noise3` | At, Scale | Value | Soft patches in space, 0 to 1: no seams, whatever the uv |
| `Fbm` | At, Scale, Gain, *Octaves* | Value | Gradient noise with finer noise over it, 0 to 1 about .5 |
| `Voronoi` | At, Scale, Scatter | Distance, Edge, Cell | Cells round scattered points: how far the nearest is, how far the edge to the next cell is, and a number of the cell's own |
| `Checker` | At, Scale | Value | 0 and 1 by turns |
| **Own** | | | |
| `Custom` | *Code*, *Type*, *Stage* | Value | Slang of one's own: an expression of its inputs, or lines that end in a return |
| `Subgraph` | *Graph* |  | Another graph, of the kind Subgraph, as a node |

## Adding a kind of node

1. A line in `ShaderGraphNodes.All` (`Runtime/ShaderGraphs/ShaderGraphNodes.cs`): group, name, help, inputs with what they are when unset, outputs with their code. In the code `{A}` is an input, `{T}` the type the open inputs came to, `{#Mode}` a setting, `{self}` the outcome of `Body`, which is worked out once for all outputs. `p` is the point.
2. When it is more than an expression, a function `Graph...` in `Rendering/Shaders/MaterialGraph.inc.slang`.
3. `PixelOnly` when it uses `ddx`, `ddy` or `Sample`, or a field `MaterialCorner` has not.
4. `CodexEngine.ShaderGraph --every-node <an empty folder>` compiles graphs that use every kind, output and choice, with inputs of one to four parts, for pixels and for vertices.
5. Print the table above anew.

The editor's menu, the fields and the file need nothing more. In code: `ShaderGraphFile.Load`, `ShaderGraphWriter.Write(file, name, read)`, then `GeneratedShader.Text`, `Problems`, `MakeMaterial`.

## Limits

- Eight textures of its own (bindings 24 to 31), seven with `DepthFade`. The material's own maps do not count.
- `DepthFade` needs the frame's `Occlusion` (its depth) and a view with perspective, and works for what is drawn over the scene (`Blend`, `Shading` `Glass`). Else it is 1.
- No node reads the picture behind the surface: the stock frame gives materials no copy of it, so there is no refraction.
- A graph makes a material's surface: no particles, post effects, terrain or interface.
- Loops, branches and texture arrays: in a `Custom` node.
- `Offset` does not change the normal, nor the bounds a mesh is culled by: keep it small against the mesh. What moves only by it leaves no motion vector of its own.
- The editor compiles with the Slang compiler it brings along (about 40 MB) in a process of its own; its licence texts are in `Content/Licenses`.
