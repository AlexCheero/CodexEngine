namespace CodexEngine.Runtime.Entities;

/// <summary>
/// A text held as a number, so a component that names something (a mesh file, a part) stays unmanaged. Equal texts are the
/// same number in one process; the number means nothing in another, so it is never sent or saved: the text is.
/// </summary>
public readonly struct Symbol : IEquatable<Symbol>
{
    static readonly object gate = new();
    static readonly Dictionary<string, int> ids = new(StringComparer.Ordinal) { [""] = 0 };
    static string[] texts = [""];
    static int count = 1;

    /// <summary>0: the empty text.</summary>
    public readonly int Id;
    Symbol(int id) => Id = id;

    public static Symbol Of(string text)
    {
        if (string.IsNullOrEmpty(text)) return default;
        lock (gate)
        {
            if (ids.TryGetValue(text, out int id)) return new(id);
            if (count == texts.Length)
            {
                // (a copy: readers use the array without the lock)
                var more = new string[count * 2];
                Array.Copy(texts, more, count);
                Volatile.Write(ref texts, more);
            }
            texts[count] = text;
            ids[text] = count;
            return new(count++);
        }
    }

    public bool IsEmpty => Id == 0;
    public override string ToString() => Volatile.Read(ref texts)[Id];
    public static implicit operator Symbol(string text) => Of(text);
    public bool Equals(Symbol other) => Id == other.Id;
    public override bool Equals(object obj) => obj is Symbol s && s.Id == Id;
    public override int GetHashCode() => Id;
    public static bool operator ==(Symbol a, Symbol b) => a.Id == b.Id;
    public static bool operator !=(Symbol a, Symbol b) => a.Id != b.Id;
}
