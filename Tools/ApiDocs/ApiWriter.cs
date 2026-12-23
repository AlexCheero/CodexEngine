using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Xml.Linq;

namespace CodexEngine.ApiDocs;

/// <summary>Writes the public types of some assemblies, a Markdown file per namespace.</summary>
sealed class ApiWriter
{
    const BindingFlags Own = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
    /// <summary>The first line of each file, and how a file of an earlier run is known.</summary>
    const string Mark = "<!-- written by Tools/ApiDocs -->";
    readonly Comments comments;
    readonly List<IGrouping<string, Type>> spaces;

    public ApiWriter(IEnumerable<Assembly> assemblies, Comments comments)
    {
        this.comments = comments;
        spaces = assemblies.SelectMany(a => a.GetExportedTypes()).Where(t => !Made(t)).OrderBy(Signatures.Of, StringComparer.OrdinalIgnoreCase).GroupBy(t => t.Namespace ?? "global").OrderBy(g => g.Key, StringComparer.Ordinal).ToList();
        var places = new Dictionary<string, string>();
        foreach (var space in spaces) foreach (var type in space) places[Signatures.Id(type)[2..]] = $"{space.Key}.md#{Anchor(type)}";
        comments.Place = places.GetValueOrDefault;
    }

    static string Anchor(Type type) => string.Concat(Signatures.Of(type).ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-')).Trim('-');
    /// <summary>By the compiler, not by a person.</summary>
    static bool Made(MemberInfo m) => m.IsDefined(typeof(CompilerGeneratedAttribute), false) || m.Name.Contains('<');

    /// <returns>How many types and files.</returns>
    public (int Types, int Files) Write(string to)
    {
        Directory.CreateDirectory(to);
        foreach (string file in Directory.GetFiles(to, "*.md")) if (File.ReadLines(file).FirstOrDefault() == Mark) File.Delete(file);
        var index = new StringBuilder($"{Mark}\n# CodexEngine API\n\n");
        int types = 0;
        foreach (var space in spaces)
        {
            var text = new StringBuilder($"{Mark}\n# {space.Key}\n\n[All namespaces](README.md)\n");
            index.Append($"## [{space.Key}]({space.Key}.md)\n\nIn {string.Join(", ", space.Select(t => t.Assembly.GetName().Name).Distinct().Order(StringComparer.Ordinal))}\n\n");
            foreach (var type in space)
            {
                types++;
                Write(text, type);
                string first = First(comments.Text(comments.Of(type), "summary"));
                index.Append($"- [`{Signatures.Of(type)}`]({space.Key}.md#{Anchor(type)}){(first.Length > 0 ? ": " + first : "")}\n");
            }
            index.Append('\n');
            File.WriteAllText(Path.Combine(to, space.Key + ".md"), text.ToString());
        }
        File.WriteAllText(Path.Combine(to, "README.md"), index.ToString());
        return (types, spaces.Count);
    }

    /// <summary>The first sentence.</summary>
    static string First(string text)
    {
        int line = text.IndexOf('\n');
        if (line >= 0) text = text[..line];
        int end = text.IndexOf(". ", StringComparison.Ordinal);
        return end < 0 ? text : text[..(end + 1)];
    }

    void Write(StringBuilder to, Type type)
    {
        to.Append($"\n<a id=\"{Anchor(type)}\"></a>\n## {Signatures.Of(type).Replace("<", "\\<")}\n\n```csharp\n{Signatures.Declaration(type)}\n```\n");
        Comment(to, comments.Of(type));
        if (type.BaseType == typeof(MulticastDelegate)) return;
        Part(to, "Values", type.IsEnum ? type.GetFields(BindingFlags.Public | BindingFlags.Static) : []);
        if (type.IsEnum) return;
        Part(to, "Constructors", type.GetConstructors(Own).Where(c => !c.IsStatic && (c.IsPublic || c.IsFamily || c.IsFamilyOrAssembly) && (c.GetParameters().Length > 0 || comments.Of(c) != null)));
        Part(to, "Fields", type.GetFields(Own).Where(f => f.IsPublic || f.IsFamily || f.IsFamilyOrAssembly));
        Part(to, "Properties", type.GetProperties(Own).Where(p => Signatures.Seen(p.GetMethod) != null || Signatures.Seen(p.SetMethod) != null));
        Part(to, "Events", type.GetEvents(Own).Where(e => Signatures.Seen(e.AddMethod) != null));
        Part(to, "Methods", type.GetMethods(Own).Where(m => Signatures.Seen(m) != null && (!m.IsSpecialName || m.Name.StartsWith("op_"))));
    }

    void Part(StringBuilder to, string title, IEnumerable<MemberInfo> members)
    {
        bool any = false;
        foreach (var member in members.Where(m => !Made(m)))
        {
            if (!any) to.Append($"\n**{title}**\n");
            any = true;
            to.Append($"\n- `{Signatures.Of(member)}`");
            var comment = comments.Of(member);
            Under(to, comments.Text(comment, "summary"));
            foreach (string part in new[] { "typeparam", "param" }) foreach (var (name, text) in comments.Named(comment, part)) Under(to, $"`{name}`: {text}");
            if (comments.Text(comment, "returns") is { Length: > 0 } returns) Under(to, "Returns: " + returns);
            foreach (string part in new[] { "value", "remarks" }) Under(to, comments.Text(comment, part));
        }
        if (any) to.Append('\n');
    }

    /// <summary>A paragraph in the item above it.</summary>
    static void Under(StringBuilder to, string text) { if (text.Length > 0) to.Append("\n\n  ").Append(text.Replace("\n", "\n  ")); }

    void Comment(StringBuilder to, XElement comment)
    {
        foreach (string part in new[] { "summary", "typeparam", "param", "returns", "remarks", "example" })
            if (part is "typeparam" or "param") foreach (var (name, text) in comments.Named(comment, part)) to.Append($"\n- `{name}`: {text}\n");
            else if (comments.Text(comment, part) is { Length: > 0 } text) to.Append('\n').Append(part == "returns" ? "Returns: " : "").Append(text).Append('\n');
    }
}
