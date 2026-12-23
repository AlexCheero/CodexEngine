using CodexEngine.Editor;

namespace CodexEngine.Tests;

/// <summary>The editor's Gum files: what is not edited is written back as it was, and what a drag or a new unit makes of the numbers.</summary>
static class LayoutTests
{
    const string Pause = """
        <?xml version="1.0" encoding="utf-8"?>
        <ScreenSave xmlns:xsd="http://www.w3.org/2001/XMLSchema" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
          <Name>Pause</Name>
          <State>
            <Name>Default</Name>
            <Variable Type="float" Name="Panel.X" SetsValue="true">
              <Value xsi:type="xsd:float">60</Value>
            </Variable>
            <Variable Type="PositionUnitType" Name="Panel.XUnits" SetsValue="true">
              <Value xsi:type="xsd:int">4</Value>
            </Variable>
            <Variable Type="string" Name="Title.Text" SetsValue="true">
              <Value xsi:type="xsd:string">a &amp; b &lt;c&gt;</Value>
            </Variable>
            <Variable Type="string" Name="Title.Parent" SetsValue="true">
              <Value xsi:type="xsd:string">Panel</Value>
            </Variable>
            <VariableList xsi:type="VariableListSaveOfString">
              <Type>string</Type>
              <Name>Title.VariableReferences</Name>
              <Value>
                <string>Color = Components/Styles.Primary.FillColor</string>
              </Value>
            </VariableList>
          </State>
          <Category>
            <Name>Mood</Name>
            <State>
              <Name>Alarm</Name>
              <Variable Type="int" Name="Title.Red" SetsValue="true">
                <Value xsi:type="xsd:int">255</Value>
              </Variable>
            </State>
          </Category>
          <Instance Name="Panel" BaseType="Container" />
          <Instance Name="Title" BaseType="Box" Unknown="kept" />
          <SomethingNew when="later">  spaces  </SomethingNew>
          <Behaviors />
        </ScreenSave>

        """;
    const string Box = """
        <?xml version="1.0" encoding="utf-8"?>
        <ComponentSave xmlns:xsd="http://www.w3.org/2001/XMLSchema" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
          <Name>Box</Name>
          <BaseType>Container</BaseType>
          <State>
            <Name>Default</Name>
            <Variable Type="float" Name="Width" SetsValue="true">
              <Value xsi:type="xsd:float">120</Value>
            </Variable>
            <Variable Type="string" Name="Words.Text" ExposedAsName="Text" SetsValue="true">
              <Value xsi:type="xsd:string">usual</Value>
            </Variable>
          </State>
          <Category>
            <Name>Look</Name>
            <State>
              <Name>On</Name>
            </State>
          </Category>
          <Instance Name="Words" BaseType="Text" />
        </ComponentSave>
        """;
    const string Container = """
        <?xml version="1.0" encoding="utf-8"?>
        <StandardElementSave xmlns:xsd="http://www.w3.org/2001/XMLSchema" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
          <Name>Container</Name>
          <State>
            <Name>Default</Name>
            <Variable Type="float" Name="Height" SetsValue="true">
              <Value xsi:type="xsd:float">50</Value>
            </Variable>
          </State>
        </StandardElementSave>
        """;
    const string Project = """
        <?xml version="1.0" encoding="utf-8"?>
        <GumProjectSave>
          <Version>7</Version>
          <DefaultCanvasWidth>1920</DefaultCanvasWidth>
          <DefaultCanvasHeight>1080</DefaultCanvasHeight>
          <ScreenReference Name="Pause" />
          <ComponentReference Name="Box" />
          <StandardElementReference Name="Container" />
        </GumProjectSave>
        """;

    /// <summary>A project in a folder of its own while a test looks at it.</summary>
    static void With(Action<LayoutProject, string> test, string pause = Pause)
    {
        string folder = Directory.CreateTempSubdirectory("codex-layout").FullName;
        void Write(string path, string text)
        {
            path = Path.Combine(folder, path);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, text);
        }
        Write("Game.gumx", Project);
        Write("Screens/Pause.gusx", pause); Write("Components/Box.gucx", Box); Write("Standards/Container.gutx", Container);
        try { test(new LayoutProject(Path.Combine(folder, "Game.gumx")), Path.Combine(folder, "Screens", "Pause.gusx")); }
        finally { Directory.Delete(folder, true); }
    }

    static void Same<T>(T came, T wanted, string what) => Check.That(EqualityComparer<T>.Default.Equals(came, wanted), $"{what}: {came}, not {wanted}");
    static string Names(LayoutDocument document) => string.Join(" ", document.Instances.Select(i => i.Name));

    [Test]
    public static void AnEditChangesItsOwnLinesAndNoOthers()
    {
        foreach (string line in (string[])["\n", "\r\n"])
        {
            string before = Pause.ReplaceLineEndings(line);
            With((project, file) =>
            {
                var document = project.Open(true, "Pause");
                document.Set(LayoutState.Default, "Panel", "X", LayoutValue.Of(72.5f));
                Check.That(document.Save(false), "saved");
                Same(File.ReadAllText(file), before.Replace(">60<", ">72.5<"), "edited");
                document.Undo();
                Check.That(document.Save(false), "saved again");
                Same(File.ReadAllText(file), before, "taken back");
            }, before);
        }
    }

    [Test]
    public static void AVariableAddedAndTakenOutLeavesTheFileAsItWas() => With((project, file) =>
    {
        var document = project.Open(true, "Pause");
        document.Set(LayoutState.Default, "Panel", "Visible", LayoutValue.Of(false));
        Check.That(document.Now().Contains("    <Variable Type=\"bool\" Name=\"Panel.Visible\" SetsValue=\"true\">\n      <Value xsi:type=\"xsd:boolean\">false</Value>\n    </Variable>\n    <VariableList"), "written in its place: " + document.Now());
        document.Unset(LayoutState.Default, "Panel", "Visible");
        Same(document.Now(), Pause.ReplaceLineEndings("\n"), "without it");
        Check.That(!document.Dirty && document.CanUndo, "nothing to save, two steps to undo");
    }, Pause.ReplaceLineEndings("\n"));

    [Test]
    public static void AStatesValueIsItsOwn() => With((project, file) =>
    {
        var document = project.Open(true, "Pause");
        var alarm = new LayoutState("Mood", "Alarm");
        document.Set(alarm, "Title", "Red", LayoutValue.Of(128));
        Same(document.Get(alarm, "Title", "Red")?.Whole, 128, "in the state");
        Check.That(document.Get(LayoutState.Default, "Title", "Red") == null, "by default it says nothing");
        Same(project.Effective(document, alarm, "Panel", "X")?.Number, 60, "what the state leaves alone");
    });

    [Test]
    public static void WhatAFileDoesNotSayComesFromWhatAThingIsMadeOf() => With((project, file) =>
    {
        var document = project.Open(true, "Pause");
        LayoutValue? Of(string variable) => project.Effective(document, LayoutState.Default, "Title", variable);
        Same(Of("Width")?.Number, 120, "the component's");
        Same(Of("Height")?.Number, 50, "the standard element's");
        Same(Of("Text")?.Text, "a & b <c>", "its own");
        document.Unset(LayoutState.Default, "Title", "Text");
        Same(Of("Text")?.Text, "usual", "through the exposed name");
        Check.That(Of("Nothing") == null, "one that nobody has");
        var known = project.VariablesOf("Box").Select(v => v.Name).ToArray();
        Check.That(known.Contains("Text") && known.Contains("LookState") && known.Contains("Height"), "variables: " + string.Join(" ", known));
        Same(string.Join(" ", project.StatesOf("Box", "Look")), "On", "states");
    });

    [Test]
    public static void AnInstanceIsAddedAndDeletedWithAllThatIsSaidOfIt() => With((project, file) =>
    {
        var document = project.Open(true, "Pause");
        string name = document.Add("Box", "Panel");
        Same(document.ParentOf(name), "Panel", "parent");
        Same(Names(document), "Panel Title " + name, "added last");
        Check.That(document.Move(name, -1), "moved");
        Same(Names(document), $"Panel {name} Title", "moved back");
        Check.That(document.Kept("Panel") != null, "one with others on it stays");
        document.Delete(name);
        document.Delete("Title");
        string text = document.Now();
        Check.That(!text.Contains("Title") && !text.Contains(name), "nothing is left of them: " + text);
        Check.That(text.Contains("<SomethingNew when=\"later\">  spaces  </SomethingNew>"), "what is not known is kept");
        // (one step: nothing settled between)
        document.Undo();
        Check.That(document.Now().Contains("Unknown=\"kept\""), "undone");
    });

    [Test]
    public static void AFileChangedOutsideIsNotWrittenOver() => With((project, file) =>
    {
        var document = project.Open(true, "Pause");
        File.WriteAllText(file, File.ReadAllText(file).Replace(">60<", ">61<"));
        document.Set(LayoutState.Default, "Panel", "X", LayoutValue.Of(5f));
        Check.That(!document.Save(false) && File.ReadAllText(file).Contains(">61<"), "left as it is");
        document.Reload();
        Same(document.Get(LayoutState.Default, "Panel", "X")?.Number, 61, "taken up");
        document.Undo();
        Same(document.Get(LayoutState.Default, "Panel", "X")?.Number, 5, "undone");
    });

    [Test]
    public static void AThingStaysWhereItIsWithAnotherUnit()
    {
        foreach (var (unit, origin, number) in ((int, int, float)[])[(0, 0, 100), (0, 2, 150), (6, 1, -75), (4, 2, -250), (2, 0, 25), (8, 1, 75)])
            Check.Near(LayoutUnits.Position(unit, origin, 100, 50, 400), number, .001f, $"unit {unit} origin {origin}");
    }

    [Test]
    public static void ADragCountsInItsUnit()
    {
        Check.Near(LayoutUnits.Moved(4, 10, 400), 10, 0, "from the right");
        Check.Near(LayoutUnits.Moved(2, 10, 400), 2.5f, 0, "percent");
        Check.Near(LayoutUnits.Moved(8, 10, 400), -10, 0, "up");
        Check.Near(LayoutUnits.Grown(1, 10, 400), 2.5f, 0, "percent of the parent");
        Check.That(float.IsNaN(LayoutUnits.Grown(7, 10, 400)), "a share is not dragged");
        Check.Near(LayoutUnits.SizeFor(2, 300, 400), -100, 0, "more than the parent");
    }
}
