using System.Runtime.CompilerServices;

namespace CodexEngine.Commands;

/// <summary>A console command: its word (lower case), how it is written, what it does, its other words, and the work: the words after
/// the first, and the lines it answers with. A syntax of several forms has " | " between them ("door | door on|off | door go [club]").</summary>
public sealed record ConsoleCommand(string Name, string Syntax, string Help, string[] Aliases, Action<string[], List<string>> Run)
{
    /// <summary>The forms of <see cref="Syntax"/>, each from the command's word on ("race start | stop": "race start", "race stop";
    /// "race [start | stop]": those and "race" alone). A bar inside other brackets, or with no spaces round it, stays: it is a choice of words.</summary>
    public IEnumerable<string> Forms()
    {
        string syntax = Opened(Syntax, Name.Length + 1);
        int depth = 0, from = 0;
        for (int i = 0; i <= syntax.Length; i++)
        {
            if (i < syntax.Length)
            {
                char c = syntax[i];
                if (c is '<' or '[' or '(') depth++;
                else if (c is '>' or ']' or ')') depth--;
                if (c != '|' || depth > 0 || i == 0 || syntax[i - 1] != ' ' || i + 1 >= syntax.Length || syntax[i + 1] != ' ') continue;
            }
            string form = syntax[from..i].Trim();
            from = i + 1;
            if (form.Length == 0) continue;
            int end = form.IndexOf(' ');
            string word = end < 0 ? form : form[..end];
            yield return word == Name || Array.IndexOf(Aliases, word) >= 0 ? form : $"{Name} {form}";
        }
    }

    /// <summary>"race [start | stop]" as "race | start | stop": one pair of brackets round all that follows the word (at <paramref name="at"/>).</summary>
    static string Opened(string syntax, int at)
    {
        if (at >= syntax.Length || syntax[at] != '[' || syntax[^1] != ']' || !syntax.Contains(" | ")) return syntax;
        int depth = 0;
        for (int i = at; i < syntax.Length - 1; i++)
            if (syntax[i] == '[') depth++;
            else if (syntax[i] == ']' && --depth == 0) return syntax;
        return $"{syntax[..(at - 1)]} | {syntax[(at + 1)..^1]}";
    }
}

/// <summary>What a said line offers to do when it is picked (a double click): <paramref name="Line"/> run, or, not
/// <paramref name="Whole"/>, put in the line being typed for the rest of its words.</summary>
public sealed record ConsoleOffer(string Line, bool Whole)
{
    /// <summary>What a command's form offers: its words up to the first the player has to choose ("give &lt;thing&gt;" is begun, as is
    /// "door on|off"); what is in square brackets may be left out ("ammo [magazines]" is run as "ammo").</summary>
    public static ConsoleOffer Of(string form)
    {
        int at = 0;
        while (at < form.Length)
        {
            int end = form.IndexOf(' ', at);
            if (end < 0) end = form.Length;
            var word = form.AsSpan(at, end - at);
            if (word.StartsWith("[")) return new(form[..at].TrimEnd(), true);
            if (word.IndexOfAny('<', '|', '[') >= 0) return new(form[..at].TrimEnd(), false);
            at = end + 1;
        }
        return new(form, true);
    }
}

/// <summary>
/// A game's console commands: runs a line, completes one, lists them. Knows no screen, so checks, capture scripts and a headless
/// server run the same lines. A command that only reads answers at once. One whose work the next tick does (an entity asked for between
/// ticks) counts in <see cref="Pending"/> until <see cref="Collect"/> words its answer: a game with such commands derives from this.
/// Every game has <c>help [word]</c> (all the commands there are, or those with the word in their names) and <c>clear</c>.
/// Allocates when a line runs; nothing otherwise.
/// </summary>
public class ConsoleCommands
{
    const int FormWidth = 40;
    public readonly List<ConsoleCommand> Commands = new();
    /// <summary>Lines of the game's own under the whole help (its keys...).</summary>
    public readonly List<string> Notes = new();
    // By the string itself, not its letters: the lines that offer something, for as long as somebody keeps them.
    readonly ConditionalWeakTable<string, ConsoleOffer> offers = new();

    public ConsoleCommands()
    {
        Add("help", "help [word]", "this list, or the commands with the word in their names", Help, "?");
        // (the session that holds the lines empties them)
        Add("clear", "clear", "empties the console", (_, _) => { }, "cls");
    }

    /// <summary>Adds a command; one of the same name, such as the built-in help, is replaced.</summary>
    public void Add(string name, string syntax, string help, Action<string[], List<string>> run, params string[] aliases)
    {
        var command = new ConsoleCommand(name, syntax, help, aliases, run);
        int at = Commands.FindIndex(c => c.Name == name);
        if (at >= 0) Commands[at] = command; else Commands.Add(command);
    }

    /// <summary>The command of a word or one of its other words (null none).</summary>
    public ConsoleCommand Find(string word)
    {
        foreach (var c in Commands)
        {
            if (c.Name == word) return c;
            foreach (string alias in c.Aliases) if (alias == word) return c;
        }
        return null;
    }

    /// <summary>Runs one line: what it prints at once. An unknown word and a command that throws are answers too.</summary>
    public List<string> Run(string line)
    {
        var lines = new List<string>();
        var words = line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return lines;
        var command = Find(words[0].ToLowerInvariant());
        if (command == null) { lines.Add($"unknown command '{words[0]}' (help lists them)"); return lines; }
        try { command.Run(words[1..], lines); }
        catch (Exception e) { lines.Add($"{command.Name} failed: {e.Message}"); }
        return lines;
    }

    /// <summary>The whole lines a part of one may become: the commands' words, or for a command that has them its <see cref="Options"/>
    /// (compared by their letters and digits alone).</summary>
    public List<string> Complete(string line)
    {
        var found = new List<string>();
        var words = line.TrimStart().Split(' ');
        if (words.Length <= 1)
        {
            var w = words[0].ToLowerInvariant();
            foreach (var c in Commands) if (c.Name.StartsWith(w, StringComparison.Ordinal)) found.Add(c.Name);
            return found;
        }
        if (Find(words[0].ToLowerInvariant()) is not { } command) return found;
        string part = Letters(string.Join(" ", words[1..]));
        foreach (string option in Options(command)) if (Letters(option).StartsWith(part, StringComparison.Ordinal)) found.Add($"{command.Name} {option}");
        return found;
    }

    /// <summary>What may follow a command's word (a game's weapons, places...).</summary>
    protected virtual IEnumerable<string> Options(ConsoleCommand command) => [];

    /// <summary>A name's letters and digits in lower case, so "Hammerhead RPG" and hammerhead_rpg are one.</summary>
    public static string Letters(string s) => string.Concat(s.ToLowerInvariant().Where(char.IsLetterOrDigit));

    void Help(string[] words, List<string> into)
    {
        if (words.Length == 0)
        {
            List(into);
            into.AddRange(Notes);
            into.Add("double click a command to run it, or to begin it when it takes more words; the wheel and PgUp/PgDn scroll, Tab completes, Up/Down the lines before");
            return;
        }
        string word = words[0].ToLowerInvariant();
        if (Find(word) is { } one) { List(one, into); return; }
        int before = into.Count;
        foreach (var c in Commands) if (c.Name.Contains(word, StringComparison.Ordinal)) List(c, into);
        if (into.Count == before) into.Add($"no command has '{word}' in its name (help lists them all)");
    }

    /// <summary>Every command: a line for each of its forms, what it does beside the first. Each line offers its form
    /// (<see cref="Offered"/>).</summary>
    public void List(List<string> into) { foreach (var c in Commands) List(c, into); }

    void List(ConsoleCommand command, List<string> into)
    {
        bool first = true;
        foreach (string form in command.Forms())
        {
            bool beside = first && form.Length <= FormWidth;
            into.Add(Offer(beside ? $"  {form.PadRight(FormWidth)}  {command.Help}" : "  " + form, form));
            if (first && !beside) into.Add(Offer(new string(' ', FormWidth + 4) + command.Help, form));
            first = false;
        }
    }

    /// <summary>Makes a line an answer says one to pick: a double click runs <paramref name="form"/>, or begins it when it needs more words
    /// (<see cref="ConsoleOffer.Of"/>). The line to say: this very string, not one made from it.</summary>
    public string Offer(string line, string form)
    {
        offers.AddOrUpdate(line, ConsoleOffer.Of(form));
        return line;
    }

    /// <summary>What a said line offers (null nothing).</summary>
    public ConsoleOffer Offered(string line) => line != null && offers.TryGetValue(line, out var offer) ? offer : null;

    /// <summary>The commands run whose answers wait for a tick.</summary>
    public virtual int Pending => 0;

    /// <summary>After a tick: the answers it finished, in the order they were asked for.</summary>
    public virtual void Collect(List<string> into) { }
}
