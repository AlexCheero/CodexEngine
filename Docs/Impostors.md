# Distant bodies as cards

A character far away costs a skinned mesh of thousands of triangles for a few dozen pixels. `CodexEngine.Rendering.Impostors` draws it as
a card for each rigid piece of the body (head, trunk, thighs and so on, a dozen or so): quads that face the eye and hold the piece's colour, normal,
depth and material as seen from there. The pieces move with the skeleton, so the body keeps its pose, whatever poses it: clips, blends, a ragdoll.

Nothing uses it until a game does. No part of the stock frame draws cards by itself.

## How it works

- **Pictures.** Each piece is pictured from 8 × `Rows` directions spread over the whole sphere by the octahedral map (`ImpostorViews`). Three textures
  hold them, or four:

  | Texture | rgb | a |
  |---|---|---|
  | Albedo | colour as displayed | the region of the body + 1, in 255ths; 0: none |
  | Normal and depth | normal in the bind pose, × .5 + .5 | height over the picture's plane, in the piece's diameters, + .5 |
  | Surface | metalness, smoothness, occlusion | coverage |
  | Emission (only where something glows) | light given off, as displayed | |

- **Drawing.** The card's fragment follows the eye's ray into the heights of the three pictures nearest the eye's direction, blends those that
  found the same surface, and writes its depth. So pieces cut into each other and into the world as the mesh does, and a turn shows no jump.
- **Poses.** Rows of the game's pose atlas, read by the vertex stage (`Add` with a row), or a palette on the CPU (`Add` with a palette).
- **Light.** The game's own: it writes the fragment stage and takes the surface from `TraceImpostor`.

## Using it

```csharp
// Once, while a level loads: outside a frame's passes.
using var capture = new ImpostorCapture(gpu);
var split = ImpostorSplit.FromPoses(positions, joints, someDozenPoses);   // or new ImpostorSplit(pieceOf) for a rig that is known
ImpostorModel model = capture.Take([part], split, new ImpostorSettings { MostTexels = 32 });
var cards = new ImpostorRenderer(gpu, effect);      // the game's effect, which includes Impostors.inc.slang

// Each frame.
cards.Add(model, 0, new ImpostorBody(world, fade), row, nextRow, share);
effect.Parameters["ViewProjection"].SetValue(viewProjection);
cards.Eye(eye);
cards.Draw(lit);
// The same bodies in another pass, nothing uploaded again:
cards.Sun(towardSun);
cards.Again(shadow);
```

```hlsl
#define IMPOSTOR_POSE(row, joint) BonePose(row, joint)   // a float3x4 out of the game's pose atlas
#include "Impostors.inc.slang"
ImpostorCard CardVertex(float2 corner : POSITION0, ImpostorInstance i) { return PlaceImpostor(corner, i, ViewProjection); }
Out CardFragment(ImpostorCard card)
{
    clip(card.state.y - DitherThreshold(card.clip.xy));       // the fade; before the trace
    ImpostorHit hit = TraceImpostor(card, ViewProjection);     // takes derivatives and clips: before any branch
    ...                                                        // the game's light from hit; SV_Depth = hit.depth
}
```

The options (`IMPOSTOR_STEPS`, `IMPOSTOR_REGIONS`, `IMPOSTOR_ORIGIN`, `IMPOSTOR_EMISSION`, the bindings) are listed at the head of
`Rendering/Shaders/Impostors.inc.slang`. A game without an effect of its own loads `Content/Impostors.cfx`: `ImpostorLit`, `ImpostorLitMoving`,
`ImpostorShadow`, `ImpostorPreview`, with its pose atlas in `ImpostorPoses`.

| Part | What it is |
|---|---|
| `ImpostorPart` | What is pictured together and drawn by its number: a body, a garment, a garment in one colourway |
| `ImpostorSplit` | Which piece each joint belongs to: a table, or found from how the joints move (`FromPoses`) |
| `ImpostorSettings` | Rows of views, texels, smaller levels, the least piece |
| `ImpostorCapture` | Takes the pictures on the GPU |
| `ImpostorModel`, `ImpostorData` | The pictures on the GPU; the same as data and as an `.impostor` file (`Read`, `Compressed` (BC7), `Save`, `Load`), for pictures baked ahead |
| `ImpostorRenderer` | Queues and draws; `Write` and `DrawKept` keep the cards of bodies that lie still in a buffer of the game's |
| `ImpostorBody` | A body: its world, fade, object number, hidden regions and four numbers for the game's fragment (`Look`) |

**Layers of clothes.** Parts over one another take a `Lift` toward the eye (metres) and a `Shrink`, so that the skin does not show through a sleeve.
`Regions` with `ImpostorBody.Hide` leave out the skin under what is worn over it, as the mesh does.

**Choosing a size.** A piece's picture should have about as many texels as the piece has pixels where the cards take over. `IMPOSTOR_STEPS 0` shades pictures of
16 texels or fewer flat: cheaper, and thin strands do not speckle.

**Crossing over.** Draw both over a short distance, the mesh dithered by the opposite threshold.

## Limits

- Rigid pieces: skin does not stretch at the joints. Cards are for bodies far enough away for that not to show.
- An orthographic view other than the sun's is not provided for.
- The pictures hold no uv: effects that need the model's own textures (decals, wear) are not on the cards. `ImpostorHit.onBody` gives a place that stays on the body.
- A card writes its depth, which turns off the GPU's early depth test for it.
- `Add` by row takes the palette of the atlas as it is: `ImpostorSegment.Bind` must be identity, as `ImpostorCapture` leaves it.
- An effect's bindings are laid out for all of its techniques together. Many drivers push 32 at most (`maxPushDescriptors`): in an effect that is near that, give the
  cards an effect of their own and hand the frame's parameters on with `EffectParameter.CopyFrom`.

## Moving a game's own cards over

1. The atlas. Bring the game's convention to the table above, or take the pictures anew with `ImpostorCapture`. An old baked file can stay: fill an `ImpostorData` from it.
2. The shader. Replace the placing, the views and the blend by the include; keep the light, the fade and the marks, fed from `ImpostorHit`.
3. The renderer. Replace the quads, instance layouts and atlas binding by `ImpostorRenderer`; what a body carries for the light goes in `Look`.
4. Compare. Pictures of the same moment before and after, near the distance where cards take over: outline, light, shadow, fade, and bodies that lie still.

## Tests

`Tests/CodexEngine.Tests/ImpostorTests.cs` (most need `--gpu`): cards against the mesh from all sides, poses from the atlas against palettes, hidden regions, small and compressed
pictures, light and shadow, a frame without garbage. `CODEX_IMPOSTOR_DUMP=<dir>` writes the pictures it compares.
