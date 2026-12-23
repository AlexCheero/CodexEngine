using System.Text.Json.Nodes;
using CodexEngine.Editor;
using CodexEngine.Rendering;
using CodexEngine.Rendering.Frame;
using CodexEngine.Runtime.Content;
using CodexEngine.Runtime.Entities;
using N = System.Numerics;

namespace CodexEngine.Tests;

/// <summary>Materials without a device: their files, what a child has from its parents, the rows for the shader and the editor's document.</summary>
static class MaterialTests
{
    static void Refused(Action act, string says)
    {
        try { act(); }
        catch (InvalidDataException e) { Check.That(e.Message.Contains(says), $"it says \"{says}\": {e.Message}"); return; }
        Check.That(false, $"refused with \"{says}\"");
    }

    static Func<string, string> Files(params (string Name, string Text)[] files) => name =>
    {
        foreach (var (its, text) in files) if (its == name) return text;
        throw new InvalidDataException("no file " + name);
    };

    static void InFolder(Action<string> what)
    {
        string folder = Path.Combine(Path.GetTempPath(), "codex-materials-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try { what(folder); } finally { Directory.Delete(folder, true); }
    }

    // ---------------------------------------------------------------- the file
    [Test]
    public static void AFileOfTheFirstVersionLooksAsItDid()
    {
        var f = MaterialFile.Parse("""{"Version": 1, "Name": "old", "BaseColor": [0.5, 0.25, 1, 0.5], "Unlit": true}""");
        Check.That(f.Version == MaterialFile.CurrentVersion && f.Shading == MaterialShading.Unlit, "unlit is a shading now");
        Check.That(f.MeshColors && f.MeshColorBase == new N.Vector4(.5f, .25f, 1, 1), $"the base colour was in the mesh's colours, opaque: {f.MeshColorBase}");
        var seen = MaterialFile.Parse("""{"Version": 1, "BaseColor": [1, 1, 1, 0.5], "Alpha": "Blend"}""");
        Check.That(seen.MeshColorBase.W == .5f && seen.SeenThrough, "with its alpha where that counted");
        Refused(() => MaterialFile.Parse("""{"Version": 99}"""), "version 99");
    }

    [Test]
    public static void MistakesInAFileAreToldOf()
    {
        Refused(() => MaterialFile.Parse("""{"Rougness": 1}"""), "Rougness");
        Refused(() => MaterialFile.Parse("""{"Rougness": null}"""), "Rougness");
        Refused(() => MaterialFile.Parse("[]"), "object");
        Refused(() => MaterialFile.Parse("""{"Shader": "Shaders/a.cfx", "Parameters": {"A": [1, 2, 3, 4, 5]}}"""), "4 numbers");
    }

    [Test]
    public static void AChildHasWhatItDoesNotSayFromItsParents()
    {
        var read = Files(
            ("a.material.json", """{"Version": 2, "Name": "a", "Roughness": 0.3, "Metallic": 1, "BaseColorMap": {"Texture": "a.btex"}, "Shader": "s.cfx", "Parameters": {"Heat": 2, "Way": [1, 2]}}"""),
            ("b.material.json", """{"Version": 2, "Name": "b", "Parent": "a.material.json", "Metallic": 0, "Parameters": {"Heat": 5}}"""),
            ("c.material.json", """{"Version": 2, "Name": "c", "Parent": "b.material.json", "BaseColorMap": null, "Parameters": {"Way": null}}"""));
        var b = MaterialFile.Whole("b.material.json", read);
        Check.That(b.Name == "b" && b.Parent == "a.material.json" && b.Roughness == .3f && b.Metallic == 0 && b.BaseColorMap.Texture == "a.btex", "its own over its parent's");
        Check.That(b.Parameters["Heat"] == MaterialValue.Of(5) && b.Parameters["Way"] == MaterialValue.Of(new N.Vector2(1, 2)), "parameters one by one");
        var c = MaterialFile.Whole("c.material.json", read);
        Check.That(c.BaseColorMap == null && c.Metallic == 0 && c.Roughness == .3f, "null takes away, the rest comes from further up");
        Check.That(!c.Parameters.ContainsKey("Way") && c.Parameters["Heat"] == MaterialValue.Of(5), "of the parameters too");
    }

    [Test]
    public static void ParentsInACircleAreRefused()
    {
        var read = Files(("a.material.json", """{"Parent": "b.material.json"}"""), ("b.material.json", """{"Parent": "a.material.json"}"""));
        Refused(() => MaterialFile.Whole("a.material.json", read), "among its own parents");
        Refused(() => MaterialFile.Whole("a.material.json", Files(("a.material.json", """{"Parent": "gone.material.json"}"""))), "gone.material.json");
    }

    [Test]
    public static void AChildsFileHoldsOnlyWhatDiffers()
    {
        var read = Files(("a.material.json", """{"Name": "a", "Roughness": 0.3, "NormalMap": {"Texture": "n.btex"}, "Parameters": {"Heat": 2, "Way": [1, 2]}}"""));
        var parent = MaterialFile.Whole("a.material.json", read);
        var child = MaterialFile.Whole("b.material.json", """{"Name": "b", "Parent": "a.material.json"}""", read);
        Check.That(child.Changed(parent).Count == 0, "nothing at first");
        child.Emissive = new(4, 0, 0); child.NormalMap = null;
        child.Parameters["Heat"] = MaterialValue.Of(3); child.Parameters.Remove("Way");
        string text = child.ToText(parent);
        var fields = JsonNode.Parse(text).AsObject();
        Check.That(!fields.ContainsKey("Roughness") && fields.ContainsKey("NormalMap") && fields["NormalMap"] == null, "a cleared one is written as null: " + text);
        Check.That(child.Changed(parent).SetEquals(["Emissive", "NormalMap", "Parameters"]), "what changed: " + string.Join(", ", child.Changed(parent)));
        var again = MaterialFile.Whole("b.material.json", text, read);
        Check.That(again.ToText(parent) == text && again.NormalMap == null && again.Emissive.X == 4 && again.Parameters.Count == 1 && again.Parameters["Heat"] == MaterialValue.Of(3), "and reads as it was");
    }

    [Test]
    public static void ValuesOfAnEffectKeepTheirKind()
    {
        var f = MaterialFile.Parse("""{"Shader": "s.cfx", "Parameters": {"A": 1.5, "B": [1, 2, 3], "C": true, "D": "Textures/d.btex"}}""");
        Check.That(f.Parameters["A"].Count == 1 && f.Parameters["B"].Count == 3 && f.Parameters["C"].Numbers.X == 1 && f.Parameters["D"].IsTexture, "numbers, a switch and a texture");
        var again = MaterialFile.Parse(f.ToText());
        foreach (var (name, value) in f.Parameters) Check.That(again.Parameters[name] == value, name + " as it was");
    }

    [Test]
    public static void AChoiceForAMeshLiesOverItsImport() => InFolder(folder =>
    {
        new MeshMaterials { Materials = ["", "Materials/red.material.json"] }.Save(Path.Combine(folder, MeshMaterials.FileOf("crate.brm")));
        var all = MeshMaterials.Of(folder, "crate.brm");
        Check.That(all.Length == 2 && all[0] == "" && all[1] == "Materials/red.material.json", "one surface has another, the other what the import gave: nothing");
        Check.That(MeshMaterials.Of(folder, "barrel.brm").Length == 0, "a mesh without either has none");
    });

    [Test]
    public static void AnOverrideIsKeptInAPrefab()
    {
        var one = new MaterialOverride { Material = Symbol.Of("a.material.json") };
        one.Slots[2] = Symbol.Of("b.material.json");
        var again = (MaterialOverride)ComponentJson.Read(ComponentJson.Write(one), default(MaterialOverride));
        Check.That(again.Material == one.Material && again.Slots[2] == one.Slots[2] && again.Slots[0].IsEmpty, "all of it and a surface");
    }

    // ---------------------------------------------------------------- for the shader
    static readonly int[] noPlaces = [-1, -1, -1, -1, -1, -1, -1, -1, -1, -1];
    static int Bits(float x) => BitConverter.SingleToInt32Bits(x);

    [Test]
    public static void ARowHoldsTheMaterial()
    {
        var row = new Microsoft.Xna.Framework.Vector4[MaterialLibrary.RowSize];
        int[] places = [7, -1, 9, -1, -1, -1, -1, -1, -1, -1];
        var f = new MaterialFile
        {
            BaseColor = new(.5f, .5f, 0, 1), MeshColors = true, MeshColorBase = new(.5f, 1, 0, 1), Roughness = .4f, Alpha = MaterialAlpha.Mask, AlphaCutoff = .3f,
            Shading = MaterialShading.Foliage, HeightDepth = 5, BaseColorMap = new() { Texture = "a.btex", Scale = new(2, 3), Offset = new(.25f, 0) },
        };
        MaterialLibrary.Pack(f, places, row);
        Check.That(row[0].X == 1 && row[0].Y == .5f && row[0].Z == 0, "the colour that is in the mesh already is taken out");
        Check.That(row[1].W == .3f && row[2].Y == .4f && row[3].Z == MaterialFile.MostDepth, "the cut, the roughness and a depth within its limit");
        Check.That(Bits(row[5].X) == 7 && Bits(row[5].Y) == -1 && Bits(row[5].Z) == 9, "the places of its textures");
        Check.That(Bits(row[7].W) == (int)MaterialShading.Foliage && (Bits(row[7].Z) & 1) == 1 && (Bits(row[7].Z) & 4) == 4 && (Bits(row[7].Z) & 8) == 0, "its shading and switches");
        Check.That(row[8].X == 2 && row[8].W == 3 && row[18].X == .25f, "how its map lies");
        MaterialLibrary.Pack(null, noPlaces, row);
        Check.That((Bits(row[7].Z) & 16) == 16 && Bits(row[5].X) == -1, "one that cannot be read says so");
    }

    [Test]
    public static void WhatGoesTogetherSortsTogether()
    {
        var a = new Material("a") { Row = 1 }; var b = new Material("b") { Row = 2 };
        Check.That(MaterialDraws.KeyOf(a, 0, 5, 0) == MaterialDraws.KeyOf(b, 0, 5, 0), "two stock materials on one surface of a mesh are one draw");
        Check.That(MaterialDraws.KeyOf(a, 0, 5, 0) < MaterialDraws.KeyOf(a, 0, 5, 1) && MaterialDraws.KeyOf(a, 0, 5, 9) < MaterialDraws.KeyOf(a, 0, 6, 0), "by mesh, then surface");
        Check.That(MaterialDraws.KeyOf(a, 0, 6, 0) < MaterialDraws.KeyOf(a, 1, 5, 0), "those that refuse decals apart");
    }

    [Test]
    public static void ATweakIsInTheInstance()
    {
        var item = new DrawItem { World = Microsoft.Xna.Framework.Matrix.CreateTranslation(1, 2, 3), Tint = new(.5f, 1, 1), Opacity = 1 };
        var made = MaterialDraws.InstanceOf(in item, 4, new MaterialTweak { Color = new(1, .5f, 1), Emissive = new(2, 2, 2), Roughness = .5f, Custom = new(1, 2, 3, 4) });
        Check.That(made.WorldX.W == 1 && made.WorldY.W == 2 && made.WorldZ.W == 3 && made.Row == 4, "its place and row");
        Check.That(made.Tint.X == .5f && made.Tint.Y == .5f && made.Glow.W == .5f && made.Glow.X == 2 && made.Custom.W == 4, "tints multiplied, the rest handed on");
    }

    // ---------------------------------------------------------------- the editor
    [Test]
    public static void AMaterialIsEditedInSteps() => InFolder(folder =>
    {
        string Read(string name) => File.ReadAllText(Path.Combine(folder, name));
        File.WriteAllText(Path.Combine(folder, "a.material.json"), """{"Version": 2, "Name": "a", "Roughness": 0.25}""");
        var d = new MaterialDocument(folder, "b.material.json", Read);
        Check.That(d.Dirty && !d.CanUndo, "a new one is not in a file yet");
        d.File.Metallic = 1; d.Touch(); d.File.Metallic = .5f; d.Touch(); d.Settle();
        d.SetParent("a.material.json");
        Check.That(d.File.Metallic == .5f && d.Changed.Contains("Metallic") && d.Parent != null, "what was changed stays over the parent");
        d.Undo();
        Check.That(d.Parent == null && d.File.Metallic == .5f, "the parent was a step");
        d.Undo();
        Check.That(d.File.Metallic == 0 && !d.CanUndo, "one drag was one step");
        d.Redo(); d.Redo();
        d.Reset("Metallic");
        Check.That(d.File.Metallic == 0 && !d.Changed.Contains("Metallic"), "back to the parent's");
        d.Save();
        Check.That(!d.Dirty && d.Pending() == null && Read("b.material.json").Contains("a.material.json"), "written");
        try { d.SetParent("b.material.json"); Check.That(false, "not its own parent"); }
        catch (InvalidDataException) { Check.That(d.File.Parent == "a.material.json" && !d.Dirty, "left as it was"); }
    });

    [Test]
    public static void ThePreviewsMeshesFaceOutward()
    {
        foreach (string name in PreviewShapes.Names)
        {
            var g = PreviewShapes.Of(name);
            Check.That(g.Surfaces.Length == 1 && g.Surfaces[0].Count == g.Indices.Length && g.Tangents.Length == g.Colors.Length * 4, name + ": one surface, whole");
            for (int v = 0; v < g.Colors.Length; v++)
            {
                N.Vector3 at = new(g.Positions[3 * v], g.Positions[3 * v + 1], g.Positions[3 * v + 2]), normal = new(g.Normals[3 * v], g.Normals[3 * v + 1], g.Normals[3 * v + 2]);
                Check.That(MathF.Abs(normal.Length() - 1) < 1e-4f, name + ": normals of length 1");
                Check.That(name == "plane" ? normal.Y > .99f : N.Vector3.Dot(at - new N.Vector3(0, .5f, 0), normal) > .4f, name + ": away from its middle");
            }
        }
    }
}
