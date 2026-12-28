using System.Text;
using CodexEngine.Commands;
using CodexEngine.InputActions;
using CodexEngine.Localization;

namespace CodexEngine.Tests;

/// <summary>Words on screen: the text table and its translation back from formatted text, the console, the names of controls.</summary>
static class RuntimeTextTests
{
    static TextTable Table() => TextTable.Read("""
        {"Languages": [{"Code": "en", "Name": "English"}, {"Code": "ru", "Name": "Русский"}],
         "Strings": {
            "play": {"en": "Play", "ru": "Играть"}, "quit": {"en": "Quit"}, "empty": {"en": "Empty", "ru": ""}, "none": {"en": "None", "ru": null},
            "level": {"en": "Level {0} of {1}", "ru": "{1}: уровень {0}"}, "kills": {"en": "{1} kills", "ru": "убито {1}"}, "time": {"en": "Time {0:00}:{1:00} (best)", "ru": "Время {0}:{1} (лучшее)"},
            "any": {"en": "{0} of {1}", "ru": "{0} из {1}"}, "bad": {"en": "Bad {0}", "ru": "плохо {"}, "twice": {"en": "{0} and {0}", "ru": "дважды {0}"}
         }}
        """u8);

    [Test]
    public static void TextIsFoundByKey()
    {
        var table = Table();
        Check.That(table.Get("play") == "Play" && table.Get("nothing") == "nothing" && table.Get(null) == "" && table.Format("level", 2, 9) == "Level 2 of 9", "in its own language");
        int was = table.Revision;
        table.SetLanguage("ru");
        Check.That(table.Current == "ru" && table.Revision != was && table.Get("play") == "Играть" && table.Format("level", 2, 9) == "9: уровень 2", "in another");
        foreach (var (key, text) in new[] { ("quit", "Quit"), ("empty", "Empty"), ("none", "None") }) Check.That(table.Get(key) == text && table.Text(key, "ru") == null && !table.Has(key, "ru"), $"{key} has no translation, so the source's");
        Check.That(table.Missing("ru").Order().SequenceEqual(["empty", "none", "quit"]) && table.Has("play", "ru") && !table.Has("x") && !table.Has("x", "en") && table.Keys.Count() == 10, "what is missing");
        Check.That(table.Characters("ru").Contains('ж') && !table.Characters("ru").Contains('Q'), "its letters");
        was = table.Revision;
        table.SetLanguage("ru"); Check.That(table.Revision == was, "the same again changes nothing");
        table.SetLanguage("fr"); Check.That(table.Current == "en" && !table.Supports("fr") && table.Supports(TextTable.Pseudo), "an unknown one is the source's");
    }

    [Test]
    public static void TextIsFoundByItsSource()
    {
        var table = Table();
        Check.That(table.Translate("Play") == "Play", "in the source language as it is");
        table.SetLanguage("ru");
        foreach (var (from, to) in new[]
        {
            ("Play", "Играть"), ("  PLAY", "  Играть"), ("Unknown words", "Unknown words"), ("", ""), ("Quit", "Quit"), ("None", "None"), ("Level 3 of 12", "12: уровень 3"), ("7 kills", "убито 7"),
            ("Time 01:59 (best)", "Время 01:59 (лучшее)"), ("a+b of (c)", "a+b из (c)"), ("Bad day", "Bad day"), ("x and x", "x and x"),
        }) Check.That(table.Translate(from) == to, $"\"{from}\" is \"{table.Translate(from)}\", not \"{to}\"");
        table.Set("play", "en", "Start"); table.Merge(new("de", "Deutsch"), """{"play": "Los", "new": "Neu"}"""u8);
        Check.That(table.Translate("Start") == "Играть" && table.Translate("Play") == "Play", "a new source text is found, the old one no more");
        table.SetLanguage("de");
        Check.That(table.Translate("start") == "Los" && table.Get("new") == "Neu" && table.Languages.Count == 3, "a merged language");
        table.AddLanguage(new("de", "German"));
        Check.That(table.Languages.Count == 3 && table.Languages[2].Name == "German", "its name");
    }

    [Test]
    public static void ThePseudoLanguageShowsWhatIsNotTranslated()
    {
        var table = Table();
        table.SetLanguage(TextTable.Pseudo);
        Check.That(table.Get("play") == "[Plàý]" && table.Format("level", 2, 9) == "[Lévél 2 öf 9]" && table.Translate("Any <color=red>One</color>\n") == "[Àñý <color=red>Öñé</color>\n]", table.Translate("Any <color=red>One</color>\n"));
        Check.That(new TextTable("en").Languages.Single().Code == "en" && TextTable.Placeholders("{2} {0:00} {2} {x}").SequenceEqual([0, 2]), "a table has its source language; fields");
    }

    // ---------------------------------------------------------------- the console
    sealed class Commands : ConsoleCommands
    {
        readonly List<string> waiting = new();
        public Commands()
        {
            Add("give", "give <thing>", "gives", (w, to) => to.Add("given " + string.Join(' ', w)), "g");
            Add("god", "god", "no harm", (_, _) => throw new InvalidOperationException("not now"));
            Add("spawn", "spawn", "next tick", (_, _) => waiting.Add("spawned"));
        }
        protected override IEnumerable<string> Options(ConsoleCommand c) => c.Name == "give" ? ["Hammerhead RPG", "hammer", "Shotgun"] : [];
        public override int Pending => waiting.Count;
        public override void Collect(List<string> into) { into.AddRange(waiting); waiting.Clear(); }
    }

    [Test]
    public static void CommandsRunAndAreCompleted()
    {
        var c = new Commands();
        Check.That(c.Run("  GIVE  a   b ").Single() == "given a b" && c.Run("g x").Single() == "given x" && c.Run(" ").Count == 0, "by a word or another");
        Check.That(c.Run("fly").Single().Contains("unknown command 'fly'") && c.Run("god").Single() == "god failed: not now", "a wrong one answers");
        Check.That(c.Complete("g").SequenceEqual(["give", "god"]) && c.Complete("give ham").SequenceEqual(["give Hammerhead RPG", "give hammer"]) && c.Complete("give hammerhead_r").Single() == "give Hammerhead RPG" && c.Complete("fly x").Count == 0, "completions");
        var all = new List<string>(); c.List(all);
        Check.That(all.Count == 5 && all[0].Contains("help [word]") && all[2].Contains("give <thing>") && all[2].Contains("gives") && c.Find("spawn").Name == "spawn" && c.Find("x") == null, "the list");
        var plain = new ConsoleCommands(); plain.Collect(all);
        Check.That(plain.Pending == 0 && plain.Complete("").SequenceEqual(["help", "clear"]), "one with none of its own");
    }

    [Test]
    public static void AConsoleIsTypedInto()
    {
        var s = new ConsoleSession(new Commands(), "hello") { Most = 12 };
        var heard = new List<string>(); s.Listener = heard.Add;
        void Type(string text) { foreach (char ch in text) s.Type(ch); }
        Type("givex"); s.Backspace(); Type(" a"); s.Submit();
        Check.That(s.Output.SequenceEqual(["hello", "> give a", "given a"]) && s.Line == "" && heard.SequenceEqual(["> give a", "given a"]), "a line is said and answered");
        s.Submit(); s.Backspace();
        Check.That(s.Output.Count == 3, "an empty one is none");
        Type("god"); s.Submit(); Type("god"); s.Submit();
        s.Recall(-1); Check.That(s.Line == "god", "the last");
        s.Recall(-1); Check.That(s.Line == "give a", "the same twice is one");
        s.Recall(-5); Check.That(s.Line == "give a", "no further back");
        s.Recall(1); s.Recall(1); Check.That(s.Line == "", "past the newest an empty one");
        Type("g"); s.Complete(); Check.That(s.Line == "give" && s.Output.TakeLast(2).SequenceEqual(["  give", "  god"]), "the first of several, which are listed");
        int said = s.Output.Count;
        s.Complete(); Check.That(s.Line == "god" && s.Output.Count == said, "then the next");
        s.Complete(); Check.That(s.Line == "give", "and round");
        s.Line = ""; s.Backspace(); Type("sp"); s.Complete(); Check.That(s.Line == "spawn ", "the only one");
        s.Line = ""; s.Backspace(); Type("zz"); s.Complete(); Check.That(s.Line == "zz", "or none");
        s.Line = "";
        s.Paused = true; s.Run("spawn"); Check.That(s.Output[^1] == s.PausedNote, "what waits says so while no tick runs");
        s.AfterTick(); Check.That(s.Output[^1] == "spawned", "its answer comes with the tick");
        said = s.Changes; s.AfterTick(); Check.That(s.Changes == said, "once");
        for (int i = 0; i < 30; i++) s.Say("line " + i);
        Check.That(s.Output.Count == 12 && s.Output[^1] == "line 29", "only so many are kept");
        s.ScrollBy(5); Check.That(s.Scroll == 5, "up"); s.ScrollBy(100); Check.That(s.Scroll == 11, "to the oldest"); s.ScrollBy(-50); Check.That(s.Scroll == 0, "and down");
        s.Run("clear"); Check.That(s.Output.Count == 0, "cleared");
        var echo = new List<string>();
        s.RunScripted([" give b ", "", "spawn"], echo.Add); s.RunScripted(["give c"], echo.Add); s.AfterTick();
        Check.That(echo.SequenceEqual(["console> give b", "  given b", "console> spawn", "  spawned"]), "a script's lines, once: " + string.Join("|", echo));
    }

    [Test]
    public static void HelpListsEveryFormOnALineToPick()
    {
        var ran = new List<string>();
        var c = new ConsoleCommands();
        void Has(string name, string syntax, string help) => c.Add(name, syntax, help, (words, _) => ran.Add(name + "(" + string.Join(' ', words) + ")"));
        Has("door", "door | door on|off | door go [club | bar] | knock <n>", "the doors");
        Has("ammo", "ammo [magazines]", "rounds");
        Has("long", "long <" + new string('x', 60) + ">", "much to say");
        static string Forms(string syntax) => string.Join(";", new ConsoleCommand("kit", syntax, "", [], null).Forms());
        Check.That(Forms("kit [go | list [slot] | off <slot>]") == "kit;kit go;kit list [slot];kit off <slot>" && Forms("kit [a | b] [n]") == "kit [a | b] [n]" && Forms("kit [n]") == "kit [n]" && Forms("kit") == "kit",
            Forms("kit [go | list [slot] | off <slot>]"));
        c.Notes.Add("keys: none");
        var s = new ConsoleSession(c, greeting: null);
        s.Run("help");
        var lines = s.Output;
        string Line(string form) => lines.Single(l => (l + "  ").StartsWith("  " + form + "  ", StringComparison.Ordinal));
        Check.That(lines.Select(l => l.Trim().Split("  ")[0]).SequenceEqual(["> help", "help [word]", "clear", "door", "door on|off", "door go [club | bar]", "door knock <n>", "ammo [magazines]",
            "long <" + new string('x', 60) + ">", "much to say", "keys: none", lines[^1]]), string.Join("\n", lines));
        Check.That(Line("door").EndsWith("the doors") && !Line("door on|off").Contains("the doors"), "what it does, once");
        s.Line = "half";
        Check.That(s.Pick(Line("door")) && s.Pick(Line("door go [club | bar]")) && s.Pick(Line("ammo [magazines]")) && ran.SequenceEqual(["door()", "door(go)", "ammo()"]) && s.Line == "half", "run: " + string.Join(", ", ran));
        Check.That(s.Pick(Line("door on|off")) && s.Line == "door " && s.Pick(Line("door knock <n>")) && s.Line == "door knock " && ran.Count == 3, "begun");
        Check.That(!s.Pick("keys: none") && !s.Pick(new string(Line("door"))) && !s.Pick(null), "other lines offer nothing");
        s.Recall(-1); Check.That(s.Line == "ammo", "what was picked is in the history");
        Check.That(c.Run("help oo").Count == 4 && c.Run("help m").Single().Contains("ammo"), "a part of a name");
        Check.That(c.Run("help DOOR").Count == 4 && c.Run("? zz").Single().Contains("zz"), "one, and none");
        c.Add("help", "help", "mine", (_, o) => o.Add("own"));
        Check.That(c.Run("help").SequenceEqual(["own"]) && c.Commands.Count(x => x.Name == "help") == 1, "a game's own in its place");
    }

    [Test]
    public static void LinesWrapUnderTheirColumn()
    {
        static string Rows(string line, int width) { var rows = new List<string>(); ConsoleText.Wrap(line, width, rows); return string.Join("|", rows); }
        Check.That(Rows("", 10) == "" && Rows("short", 5) == "short" && Rows("one two three", 8) == "one two|three", Rows("one two three", 8));
        Check.That(Rows("abcdefghij", 4) == "abcd|efgh|ij", "a word wider than a row");
        Check.That(Rows("  give  one two three four", 16) == "  give  one two|        three|        four", Rows("  give  one two three four", 16));
        Check.That(Rows("a\nb c", 10) == "a|b c" && Rows("            far off", 10) == "far off", "its own breaks, and a margin with no room");
        foreach (int width in new[] { 1, 2, 7, 20, 33 })
        {
            var rows = new List<string>(); string line = "  tp <x> <z>   teleport to world x, z, or tothewaypointwhichisalongword  there";
            ConsoleText.Wrap(line, width, rows);
            Check.That(rows.All(r => r.Length <= width) && string.Concat(rows).Replace(" ", "") == line.Replace(" ", ""), $"nothing is lost at {width}: {string.Join("|", rows)}");
        }
    }

    // ---------------------------------------------------------------- controls
    [Test]
    public static void ControlsHaveNames()
    {
        var names = new InputNames();
        foreach (var (control, name) in new[] { (InputControl.D7, "7"), (InputControl.NumPad3, "Num 3"), (InputControl.OemQuestion, "/"), (InputControl.Space, "Space"), (InputControl.MouseWheelUp, "Mouse wheel up"), (InputControl.PadA, "A"), (InputControl.PadRightTrigger, "RT"), (InputControl.None, "") })
            Check.That(names.Of(control) == name, $"{control} is {names.Of(control)}");
        foreach (var c in Enum.GetValues<InputControl>()) if (c != 0) Check.That(!string.IsNullOrWhiteSpace(names.Of(c)), $"{c} has a name");
        names.Signs = PadSigns.PlayStation; Check.That(names.Of(InputControl.PadA) == "Cross" && names.Of(InputControl.PadStart) == "Options", "PlayStation's");
        names.Signs = PadSigns.Nintendo; Check.That(names.Of(InputControl.PadA) == "B" && names.Of(InputControl.PadB) == "A" && names.Of(InputControl.PadX) == "Y" && names.Of(InputControl.PadY) == "X", "Nintendo's stand the other way");
        names.KeyName = c => c == InputControl.Q ? "A" : c == InputControl.Space ? "never" : "";
        names.Word = n => n switch { "Hold" => "Halten", "Shift" => "Umschalt", _ => null };
        Check.That(names.Of(InputControl.Q) == "A" && names.Of(InputControl.W) == "W" && names.Of(InputControl.Space) == "Space", "the layout's sign, for keys that have one");
        Check.That(names.Of(new InputBinding { Control = InputControl.E, Gesture = InputGesture.Hold, With = InputControl.LeftShift }) == "Halten Umschalt + E", names.Of(new InputBinding { Control = InputControl.E, Gesture = InputGesture.Hold, With = InputControl.LeftShift }));
        Check.That(names.Of(new InputBinding { Control = InputControl.F, Gesture = InputGesture.DoubleTap }) == "2 × F" && names.Of(new InputBinding { Up = InputControl.W, Left = InputControl.A, Down = InputControl.S, Right = InputControl.D }) == "W A S D" && names.Of(default(InputBinding)) == "", "gestures and parts");
    }

    [Test]
    public static void AScriptedConsoleIsHeardAndCompletesInEveryCulture()
    {
        var before = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new("hu-HU"); // (where "cs" is a letter of its own)
            var commands = new ConsoleCommands(); commands.Add("csay", "csay <what>", "says", (w, to) => to.Add("said " + string.Join(' ', w)));
            var session = new ConsoleSession(commands);
            var heard = new List<string>(); session.Listener = heard.Add;
            session.RunScripted(["csay hello", " "], _ => { });
            Check.That(heard.SequenceEqual(["> csay hello", "said hello"]), string.Join("; ", heard));
            Check.That(session.Commands.Complete("c").SequenceEqual(["clear", "csay"]), "a word that begins with half a letter");
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = before; }
    }
}
