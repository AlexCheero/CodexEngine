using System.Numerics;

namespace CodexEngine.Runtime.ShaderGraphs;

/// <summary>An input of a kind of node: its type and what it is when nothing is given.</summary>
/// <param name="Unset">Numbers, one for each part.</param>
/// <param name="Code">In their place an expression of the surface's (<c>p.uv</c>); <paramref name="Says"/> is what an editor calls it.</param>
/// <param name="Must">It has to be linked.</param>
public sealed record GraphPort(string Name, GraphType Type, Vector4 Unset = default, string Code = null, string Says = null, bool Must = false, string Help = null);

/// <summary>An output: its type and its code (see <see cref="GraphNodeKind"/>).</summary>
public sealed record GraphOut(string Name, GraphType Type, string Code);

/// <summary>Something a node is told that is no value of the shader's: one of <paramref name="Choices"/>, or a text of its own when that is null.</summary>
/// <param name="Codes">What each choice is in the node's code; null: as it is.</param>
public sealed record GraphSetting(string Name, string[] Choices, string[] Codes = null, string Help = null, string Text = "")
{
    public string Default => Choices?[0] ?? Text;
}

/// <summary>What <see cref="ShaderGraphWriter"/> does itself, and not by the node's code.</summary>
public enum GraphSpecial { None, Output, Result, Parameter, Subgraph, Custom, Ramp, Split, Swizzle }

/// <summary>
/// A kind of node. Its code is Slang with names in braces: <c>{A}</c> an input, already of the port's type, <c>{T}</c> the type its
/// <see cref="GraphType.Any"/> ports came to, <c>{#Mode}</c> a setting, <c>{self}</c> the outcome of <see cref="Body"/>, which is worked
/// out once for all outputs. <c>p</c> is the point: MaterialPoint, or MaterialCorner where a vertex is moved.
/// </summary>
public sealed class GraphNodeKind
{
    public string Name { get; init; }
    public string Group { get; init; }
    public string Help { get; init; }
    public GraphPort[] In { get; init; } = [];
    public GraphOut[] Out { get; init; } = [];
    public GraphSetting[] Settings { get; init; } = [];
    public (GraphType Type, string Code) Body { get; init; }
    /// <summary>It asks how something changes from pixel to pixel, or for what only a pixel knows: not for the vertices' <c>Offset</c>.</summary>
    public bool PixelOnly { get; init; }
    public GraphSpecial Special { get; init; }
}

/// <summary>All kinds of nodes. A new one is a line here, with its function in Rendering/Shaders/MaterialGraph.inc.slang when it is more than an expression.</summary>
public static class ShaderGraphNodes
{
    public static int Width(GraphType type) => type switch { GraphType.Float => 1, GraphType.Float2 => 2, GraphType.Float3 => 3, GraphType.Float4 or GraphType.Color => 4, _ => 0 };

    static GraphPort In(string name, GraphType type = GraphType.Any, float unset = 0, string help = null) => new(name, type, new(unset), Help: help);
    static GraphPort Uv(string name = "UV") => new(name, GraphType.Float2, Code: "p.uv", Says: "mesh uv");
    static GraphPort Place(string name = "At") => new(name, GraphType.Float3, Code: "p.position", Says: "position");
    static GraphPort Facing(string name = "Normal") => new(name, GraphType.Float3, Code: "p.normal", Says: "mesh normal");
    static GraphPort Clock(string name = "Time") => new(name, GraphType.Float, Code: "Seconds", Says: "seconds");
    static GraphPort Map(string name = "Texture") => new(name, GraphType.Texture, Must: true, Help: "From a Parameter of type Texture");
    static GraphOut Out(string code, GraphType type = GraphType.Any, string name = "Value") => new(name, type, code);

    static GraphNodeKind Of(string group, string name, string help, GraphPort[] ins, params GraphOut[] outs) => new() { Group = group, Name = name, Help = help, In = ins, Out = outs };
    static GraphNodeKind Pixel(string group, string name, string help, GraphPort[] ins, params GraphOut[] outs) => new() { Group = group, Name = name, Help = help, In = ins, Out = outs, PixelOnly = true };
    static GraphNodeKind One(string name, string help, string code) => Of("Maths", name, help, [In("X")], Out(code));
    static GraphNodeKind Two(string name, string help, string code, float a = 0, float b = 0) => Of("Maths", name, help, [In("A", unset: a), In("B", unset: b)], Out(code));

    static readonly GraphOut[] rgba =
        [new("RGBA", GraphType.Color, "{self}"), new("RGB", GraphType.Float3, "{self}.rgb"), new("R", GraphType.Float, "{self}.r"), new("G", GraphType.Float, "{self}.g"), new("B", GraphType.Float, "{self}.b"), new("A", GraphType.Float, "{self}.a")];
    static readonly GraphSetting read = new("Read", ["Colour", "Data"], ["GraphColour", ""], "Colour: a display-encoded picture, made linear; Data: numbers as they are (roughness, normals, heights)");
    static readonly string[] types = [nameof(GraphType.Float), nameof(GraphType.Float2), nameof(GraphType.Float3), nameof(GraphType.Float4), nameof(GraphType.Color)];

    public static readonly GraphNodeKind[] All =
    [
        // ---------------------------------------------------------------- the ends
        new()
        {
            Name = "Output", Group = "Ends", Special = GraphSpecial.Output, Help = "The surface. What is given nothing is as the material's own fields say",
            In =
            [
                new("BaseColor", GraphType.Color, new(1), Help: "Linear. The entity's tint multiplies it"),
                In("Alpha", GraphType.Float, 1, "By the material's Alpha: cut out below its AlphaCutoff (Mask), or seen through (Blend)"),
                In("Cutoff", GraphType.Float, .5f, "Cut out where Alpha is below this, whatever the material's Alpha says. Needs Alpha"),
                new("Normal", GraphType.Float3, new(0, 0, 1, 0), Help: "In the world, of any length: NormalMap, NormalToWorld or NormalFromHeight give one"),
                In("Roughness", GraphType.Float, 1), In("Metalness", GraphType.Float), In("Occlusion", GraphType.Float, 1),
                new("Emission", GraphType.Color, Help: "Linear, above 1: brighter than white. Alpha is not looked at"),
                In("Clearcoat", GraphType.Float), In("ClearcoatRoughness", GraphType.Float, .1f), In("Scatter", GraphType.Float, .5f, "How far light goes through Skin and Foliage"),
                new("Offset", GraphType.Float3, Help: "Moves the vertices, metres in the world: only of nodes that need no pixel"),
            ],
            Settings = [new("Rest", ["Material", "Plain"], Help: "What is given nothing here. Material: from the material's fields and maps; Plain: white, rough, not metal, without reading them")],
        },
        new() { Name = "Result", Group = "Ends", Special = GraphSpecial.Result, Help = "An output of the node this graph is in others", In = [In("Value")],
            Settings = [new("Name", null, Help: "The output's name", Text: "Value"), new("Type", types)] },

        // ---------------------------------------------------------------- values
        new() { Name = "Parameter", Group = "Values", Special = GraphSpecial.Parameter, Help = "One of the graph's parameters", Out = [Out(null)], Settings = [new("Name", null, Help: "Which one")] },
        Of("Values", "Float", "A number", [In("Value", GraphType.Float)], Out("{Value}", GraphType.Float)),
        Of("Values", "Float2", "Two numbers", [In("Value", GraphType.Float2)], Out("{Value}", GraphType.Float2)),
        Of("Values", "Float3", "Three numbers", [In("Value", GraphType.Float3)], Out("{Value}", GraphType.Float3)),
        Of("Values", "Float4", "Four numbers", [In("Value", GraphType.Float4)], Out("{Value}", GraphType.Float4)),
        Of("Values", "Color", "A colour, linear, with alpha", [new("Value", GraphType.Color, new(1))], Out("{Value}", GraphType.Color)),
        Of("Values", "Time", "The frame's clock, seconds, and waves of it", [], Out("Seconds", GraphType.Float, "Seconds"), Out("sin(Seconds)", GraphType.Float, "Sine"), Out("cos(Seconds)", GraphType.Float, "Cosine")),

        // ---------------------------------------------------------------- the surface
        Of("Surface", "Position", "Where the point is: in the world, in the mesh (before turn and size), and where the entity stands", [],
            Out("p.position", GraphType.Float3, "World"), Out("p.local", GraphType.Float3, "Object"), Out("p.origin", GraphType.Float3, "Origin")),
        Of("Surface", "Normal", "The mesh's normal, in the world", [], Out("p.normal", GraphType.Float3)),
        Of("Surface", "UV", "The mesh's uv", [], Out("p.uv", GraphType.Float2)),
        Of("Surface", "VertexColor", "The mesh's own colour, as it is displayed", [], Out("p.color", GraphType.Color, "RGBA"), Out("p.color.r", GraphType.Float, "R"), Out("p.color.g", GraphType.Float, "G"), Out("p.color.b", GraphType.Float, "B"), Out("p.color.a", GraphType.Float, "A")),
        Of("Surface", "EntityValues", "The entity's MaterialTweak.Custom: four numbers that mean what this graph makes of them", [], Out("p.custom", GraphType.Float4, "XYZW"), Out("p.custom.x", GraphType.Float, "X"), Out("p.custom.y", GraphType.Float, "Y"), Out("p.custom.z", GraphType.Float, "Z"), Out("p.custom.w", GraphType.Float, "W")),
        Pixel("Surface", "Tint", "The entity's changes: Tint over the displayed colour, Glow over what shines. The Output has them in already", [], Out("p.tint", GraphType.Float3, "Tint"), Out("p.glow", GraphType.Float3, "Glow"), Out("p.roughness", GraphType.Float, "Roughness")),
        Pixel("Surface", "View", "The way to the eye, unit, and how far it is, metres", [], Out("p.toEye", GraphType.Float3, "ToEye"), Out("p.distance", GraphType.Float, "Distance")),
        Pixel("Surface", "Fresnel", "0 where the surface faces the eye, 1 at its rim", [Facing(), In("Power", GraphType.Float, 5)], Out("GraphFresnel({Normal}, p.toEye, {Power})", GraphType.Float)),
        Pixel("Surface", "DepthFade", "0 where the surface cuts into what is behind it, 1 from Metres before that. For Blend and Glass in a view with perspective; else 1", [In("Metres", GraphType.Float, .5f)], Out("GraphDepthFade(p, {Metres})", GraphType.Float)),

        // ---------------------------------------------------------------- maths
        Two("Add", "A + B", "{A} + {B}"), Two("Subtract", "A - B", "{A} - {B}"), Two("Multiply", "A * B", "{A} * {B}", 1, 1), Two("Divide", "A / B", "{A} / {B}", 1, 1),
        Two("Power", "A to the power of B; A below 0 is 0", "pow(max({A}, 0.0), {B})", 1, 1), Two("Modulo", "What is left of A over whole times B, never below 0 for a B above it", "{A} - {B} * floor({A} / {B})", 0, 1),
        Two("Min", "The smaller", "min({A}, {B})"), Two("Max", "The larger", "max({A}, {B})"),
        One("Absolute", "Without its sign", "abs({X})"), One("Negate", "-X", "-{X}"), One("OneMinus", "1 - X", "1.0 - {X}"), One("Reciprocal", "1 / X", "1.0 / {X}"), One("Sign", "-1, 0 or 1", "sign({X})"),
        One("Floor", "Down to a whole number", "floor({X})"), One("Ceiling", "Up to a whole number", "ceil({X})"), One("Round", "To the nearest whole number", "round({X})"), One("Fraction", "What is after the point", "frac({X})"),
        One("SquareRoot", "Of what is below 0: 0", "sqrt(max({X}, 0.0))"), One("Exponential", "e to the power of X", "exp({X})"), One("Logarithm", "To the base e; of what is not above 0: of a very small number", "log(max({X}, 1e-20))"),
        One("Sine", "X in radians", "sin({X})"), One("Cosine", "X in radians", "cos({X})"), One("Tangent", "X in radians", "tan({X})"), One("ArcSine", "Radians", "asin(clamp({X}, -1.0, 1.0))"), One("ArcCosine", "Radians", "acos(clamp({X}, -1.0, 1.0))"),
        Of("Maths", "ArcTangent", "The angle of the direction X, Y; radians", [In("Y"), In("X", unset: 1)], Out("atan2({Y}, {X})")),
        One("Saturate", "Held between 0 and 1", "saturate({X})"),
        Of("Maths", "Clamp", "Held between two values", [In("X"), In("Min"), In("Max", unset: 1)], Out("clamp({X}, {Min}, {Max})")),
        Of("Maths", "Lerp", "From A to B by the share", [In("A"), In("B", unset: 1), In("Share", unset: .5f)], Out("lerp({A}, {B}, {Share})")),
        Of("Maths", "InverseLerp", "How far X is from A to B: 0 at A, 1 at B", [In("A"), In("B", unset: 1), In("X")], Out("({X} - {A}) / ({B} - {A})")),
        Of("Maths", "Smoothstep", "0 below From, 1 above To, and an S between. To is the larger one", [In("From"), In("To", unset: 1), In("X")], Out("smoothstep({From}, {To}, {X})")),
        Of("Maths", "Step", "0 below the edge, 1 from it on", [In("Edge", unset: .5f), In("X")], Out("step({Edge}, {X})")),
        Of("Maths", "Remap", "X, which goes from From to To, made to go from NewFrom to NewTo", [In("X"), In("From"), In("To", unset: 1), In("NewFrom"), In("NewTo", unset: 1)], Out("{NewFrom} + ({X} - {From}) / ({To} - {From}) * ({NewTo} - {NewFrom})")),
        Of("Maths", "Posterize", "In so many steps", [In("X"), In("Steps", unset: 4)], Out("floor({X} * {Steps}) / {Steps}")),
        new() { Group = "Maths", Name = "Select", Help = "Yes where A compares so with B, else No", In = [In("A", GraphType.Float), In("B", GraphType.Float), In("Yes", unset: 1), In("No")],
            Settings = [new("Test", ["Greater", "GreaterOrEqual", "Less", "LessOrEqual", "Equal"], [">", ">=", "<", "<=", "=="])], Out = [Out("({A} {#Test} {B} ? {Yes} : {No})")] },

        // ---------------------------------------------------------------- vectors
        new() { Group = "Vectors", Name = "Split", Special = GraphSpecial.Split, Help = "Its parts", In = [In("In")], Out = [Out("x", GraphType.Float, "X"), Out("y", GraphType.Float, "Y"), Out("z", GraphType.Float, "Z"), Out("w", GraphType.Float, "W")] },
        Of("Vectors", "Combine", "Put together of parts", [In("X", GraphType.Float), In("Y", GraphType.Float), In("Z", GraphType.Float), In("W", GraphType.Float)],
            Out("float2({X}, {Y})", GraphType.Float2, "XY"), Out("float3({X}, {Y}, {Z})", GraphType.Float3, "XYZ"), Out("float4({X}, {Y}, {Z}, {W})", GraphType.Float4, "XYZW")),
        new() { Group = "Vectors", Name = "Swizzle", Special = GraphSpecial.Swizzle, Help = "Its parts in another order: 1 to 4 letters of xyzw or rgba", In = [In("In")], Out = [Out(null)], Settings = [new("Mask", null, Help: "zyx, xx, bgra, ...", Text: "xyz")] },
        Of("Vectors", "Dot", "The dot product", [In("A"), In("B")], Out("dot({A}, {B})", GraphType.Float)),
        Of("Vectors", "Cross", "The cross product", [In("A", GraphType.Float3), In("B", GraphType.Float3)], Out("cross({A}, {B})", GraphType.Float3)),
        Of("Vectors", "Length", "How long it is", [In("In")], Out("length({In})", GraphType.Float)),
        Of("Vectors", "Distance", "How far apart they are", [In("A"), In("B")], Out("distance({A}, {B})", GraphType.Float)),
        Of("Vectors", "Normalize", "As long as 1; nothing stays nothing", [In("In", GraphType.Float3)], Out("{In} * rsqrt(max(dot({In}, {In}), 1e-20))", GraphType.Float3)),
        Of("Vectors", "Reflect", "In, mirrored on a surface with that normal", [In("In", GraphType.Float3), Facing()], Out("reflect({In}, {Normal})", GraphType.Float3)),

        // ---------------------------------------------------------------- colours
        Of("Colours", "Luminance", "How bright a linear colour is", [new("Color", GraphType.Float3)], Out("dot({Color}, float3(0.2126, 0.7152, 0.0722))", GraphType.Float)),
        Of("Colours", "Saturation", "0: grey, 1: as it is, above: stronger", [new("Color", GraphType.Float3), In("Amount", GraphType.Float, 1)], Out("max(lerp((float3)dot({Color}, float3(0.2126, 0.7152, 0.0722)), {Color}, {Amount}), 0.0)", GraphType.Float3)),
        Of("Colours", "Contrast", "About a middle that stays", [new("Color", GraphType.Float3), In("Amount", GraphType.Float, 1), In("Middle", GraphType.Float, .18f)], Out("max(({Color} - {Middle}) * {Amount} + {Middle}, 0.0)", GraphType.Float3)),
        Of("Colours", "Hue", "Turned round the circle of colours: 1 is once round", [new("Color", GraphType.Float3), In("Turn", GraphType.Float)], Out("GraphHue({Color}, {Turn})", GraphType.Float3)),
        new() { Group = "Colours", Name = "Blend", Help = "One colour laid over another", In = [new("Under", GraphType.Float3), new("Over", GraphType.Float3), In("Share", GraphType.Float, 1)],
            Settings = [new("Mode", ["Multiply", "Screen", "Overlay", "Add", "Darken", "Lighten"], ["GraphMultiply", "GraphScreen", "GraphOverlay", "GraphAdd", "min", "max"])], Out = [Out("lerp({Under}, {#Mode}({Under}, {Over}), {Share})", GraphType.Float3)] },
        Of("Colours", "ToLinear", "A colour as it is displayed, made linear", [new("Color", GraphType.Float3)], Out("SrgbToLinear({Color})", GraphType.Float3)),
        Of("Colours", "ToDisplay", "A linear colour as it is displayed", [new("Color", GraphType.Float3)], Out("LinearToSrgb({Color})", GraphType.Float3)),
        new() { Group = "Colours", Name = "Ramp", Special = GraphSpecial.Ramp, Help = "Colours from left to right, by a number from 0 to 1", In = [In("X", GraphType.Float)], Out = [Out(null, GraphType.Float3, "Color")] },

        // ---------------------------------------------------------------- uvs
        Of("UV", "Tiling", "So many times over, and shifted", [Uv(), In("Tiling", GraphType.Float2, 1), In("Offset", GraphType.Float2)], Out("{UV} * {Tiling} + {Offset}", GraphType.Float2)),
        Of("UV", "Panner", "Moving, by so much a second", [Uv(), new("Speed", GraphType.Float2, new(.1f, 0, 0, 0)), Clock()], Out("{UV} + {Speed} * {Time}", GraphType.Float2)),
        Of("UV", "Rotate", "Turned about a point; radians", [Uv(), In("Angle", GraphType.Float), In("Center", GraphType.Float2, .5f)], Out("GraphTurned({UV}, {Angle}, {Center})", GraphType.Float2)),
        Of("UV", "Polar", "x: how far from the middle, y: how far round, 0 to 1", [Uv(), In("Center", GraphType.Float2, .5f)], Out("GraphPolar({UV} - {Center})", GraphType.Float2)),
        Of("UV", "Flipbook", "One picture of many in a texture, by its number from the upper left", [Uv(), In("Columns", GraphType.Float, 4), In("Rows", GraphType.Float, 4), In("Frame", GraphType.Float)], Out("GraphFlipbook({UV}, {Columns}, {Rows}, {Frame})", GraphType.Float2)),
        Pixel("UV", "Parallax", "The uv shifted so that the eye looks into a height map: red, 1 the surface", [Map("Heights"), Uv(), In("Metres", GraphType.Float, .02f, "How deep 0 lies")], Out("{UV} + GraphParallax(p, {Heights}, {UV}, {Metres})", GraphType.Float2)),

        // ---------------------------------------------------------------- textures
        new() { Group = "Textures", Name = "Texture", PixelOnly = true, Help = "A texture at a uv", In = [Map(), Uv()], Settings = [read], Body = (GraphType.Float4, "{#Read}({Texture}.Sample({UV}))"), Out = rgba },
        new() { Group = "Textures", Name = "TextureLevel", Help = "The same at a level of its own (0 the finest): the only one that can move vertices", In = [Map(), Uv(), In("Level", GraphType.Float)], Settings = [read],
            Body = (GraphType.Float4, "{#Read}({Texture}.SampleLevel({UV}, {Level}))"), Out = rgba },
        new() { Group = "Textures", Name = "Triplanar", PixelOnly = true, Help = "A texture laid on from three sides by a place, for a mesh without a good uv", Settings = [read],
            In = [Map(), Place(), Facing(), In("Tiling", GraphType.Float, 1, "How often in a metre"), In("Sharpness", GraphType.Float, 4)], Body = (GraphType.Float4, "{#Read}(GraphTriplanar({Texture}, {At} * {Tiling}, {Normal}, {Sharpness}))"), Out = rgba },

        // ---------------------------------------------------------------- normals
        Pixel("Normals", "NormalMap", "The mesh's normal bent by a normal map (green up): for the Output", [Map(), Uv(), In("Strength", GraphType.Float, 1)], Out("GraphToWorld(p, GraphStrength(GraphUnpack({Texture}.Sample({UV}).rgb), {Strength}), {UV})", GraphType.Float3)),
        Of("Normals", "NormalUnpack", "The bump in a normal map's colour, read as Data: x along u, y up, z out of the surface", [new("Color", GraphType.Float3, new(.5f, .5f, 1, 0))], Out("GraphUnpack({Color})", GraphType.Float3)),
        Of("Normals", "NormalStrength", "A bump made flatter or steeper", [new("Bump", GraphType.Float3, new(0, 0, 1, 0)), In("Strength", GraphType.Float, 1)], Out("GraphStrength({Bump}, {Strength})", GraphType.Float3)),
        Of("Normals", "NormalBlend", "Two bumps together, the second on the first", [new("A", GraphType.Float3, new(0, 0, 1, 0)), new("B", GraphType.Float3, new(0, 0, 1, 0))], Out("normalize(float3({A}.xy * {B}.z + {B}.xy * {A}.z, {A}.z * {B}.z))", GraphType.Float3)),
        Pixel("Normals", "NormalToWorld", "A bump on the mesh's surface, along the uv it was read at: for the Output", [new("Bump", GraphType.Float3, new(0, 0, 1, 0)), Uv()], Out("GraphToWorld(p, {Bump}, {UV})", GraphType.Float3)),
        Pixel("Normals", "NormalFromHeight", "The mesh's normal bent by a height in metres, any pattern: for the Output", [In("Height", GraphType.Float)], Out("GraphFromHeight(p, {Height})", GraphType.Float3)),
        Pixel("Normals", "TriplanarNormal", "The mesh's normal bent by a normal map laid on from three sides: for the Output", [Map(), Place(), In("Tiling", GraphType.Float, 1), In("Sharpness", GraphType.Float, 4), In("Strength", GraphType.Float, 1)],
            Out("GraphTriplanarNormal({Texture}, {At} * {Tiling}, p.normal, {Sharpness}, {Strength})", GraphType.Float3)),

        // ---------------------------------------------------------------- patterns
        Of("Patterns", "Random", "0 to 1, another for each uv", [Uv("At")], Out("GraphRandom({At})", GraphType.Float)),
        Of("Patterns", "ValueNoise", "Soft patches, 0 to 1", [Uv("At"), In("Scale", GraphType.Float, 10)], Out("GraphValueNoise({At} * {Scale})", GraphType.Float)),
        Of("Patterns", "GradientNoise", "Hills and hollows, 0 to 1 about .5", [Uv("At"), In("Scale", GraphType.Float, 10)], Out("GraphGradientNoise({At} * {Scale})", GraphType.Float)),
        Of("Patterns", "Noise3", "Soft patches in space, 0 to 1: no seams, whatever the uv", [Place(), In("Scale", GraphType.Float, 4)], Out("GraphNoise3({At} * {Scale})", GraphType.Float)),
        new() { Group = "Patterns", Name = "Fbm", Help = "Gradient noise with finer noise over it, 0 to 1 about .5", In = [Uv("At"), In("Scale", GraphType.Float, 4), In("Gain", GraphType.Float, .5f, "How strong each finer one is")],
            Settings = [new("Octaves", ["4", "1", "2", "3", "5", "6", "7", "8"], Help: "How many")], Out = [Out("GraphFbm({At} * {Scale}, {#Octaves}, {Gain})", GraphType.Float)] },
        new() { Group = "Patterns", Name = "Voronoi", Help = "Cells round scattered points: how far the nearest is, how far the edge to the next cell is, and a number of the cell's own", In = [Uv("At"), In("Scale", GraphType.Float, 5), In("Scatter", GraphType.Float, 1, "0: a grid")],
            Body = (GraphType.Float3, "GraphVoronoi({At} * {Scale}, {Scatter})"), Out = [new("Distance", GraphType.Float, "{self}.x"), new("Edge", GraphType.Float, "{self}.y"), new("Cell", GraphType.Float, "{self}.z")] },
        Of("Patterns", "Checker", "0 and 1 by turns", [Uv("At"), In("Scale", GraphType.Float, 8)], Out("GraphChecker({At} * {Scale})", GraphType.Float)),

        // ---------------------------------------------------------------- one's own
        new() { Name = "Custom", Group = "Own", Special = GraphSpecial.Custom, Help = "Slang of one's own: an expression of its inputs, or lines that end in a return", Out = [Out(null)],
            Settings = [new("Code", null, Text: "0.0"), new("Type", types), new("Stage", ["Any", "Pixel"], Help: "Pixel: it uses ddx, ddy or Sample")] },
        new() { Name = "Subgraph", Group = "Own", Special = GraphSpecial.Subgraph, Help = "Another graph, of the kind Subgraph, as a node", Settings = [new("Graph", null, Help: "Its file, from the content folder")] },
    ];

    static readonly Dictionary<string, GraphNodeKind> byName = All.ToDictionary(k => k.Name, StringComparer.Ordinal);
    /// <summary>A kind by its name, or null.</summary>
    public static GraphNodeKind Find(string name) => name != null && byName.TryGetValue(name, out var kind) ? kind : null;
}
