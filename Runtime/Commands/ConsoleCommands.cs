namespace CodexEngine.Commands;

/// <summary>A console command: its word (lower case), how it is written, what it does, its other words, and the work: the words after
/// the first, and the lines it answers with.</summary>
public sealed record ConsoleCommand(string Name, string Syntax, string Help, string[] Aliases, Action<string[], List<string>> Run);

/// <summary>
/// A game's console commands: runs a line, completes one, lists them. Knows no screen, so checks, capture scripts and a headless
/// server run the same lines. A command that only reads answers at once. One whose work the next tick does (an entity asked for between
/// ticks) counts in <see cref="Pending"/> until <see cref="Collect"/> words its answer: a game with such commands derives from this.
/// Allocates when a line runs; nothing otherwise.
/// </summary>
public class ConsoleCommands
{
    public readonly List<ConsoleCommand> Commands = new();

    public void Add(string name, string syntax, string help, Action<string[], List<string>> run, params string[] aliases) =>
        Commands.Add(new ConsoleCommand(name, syntax, help, aliases, run));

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

    /// <summary>Every command's syntax and help, a line each.</summary>
    public void List(List<string> into) { foreach (var c in Commands) into.Add($"  {c.Syntax,-48} {c.Help}"); }

    /// <summary>The commands run whose answers wait for a tick.</summary>
    public virtual int Pending => 0;

    /// <summary>After a tick: the answers it finished, in the order they were asked for.</summary>
    public virtual void Collect(List<string> into) { }
}
