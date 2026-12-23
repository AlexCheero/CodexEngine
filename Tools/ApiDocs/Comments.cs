using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace CodexEngine.ApiDocs;

/// <summary>The comments of the XML files the compiler writes, by member, as Markdown.</summary>
sealed partial class Comments
{
    readonly Dictionary<string, XElement> members = new();
    /// <summary>Where a type's own text is, by its id, or null for one that is not written about.</summary>
    public Func<string, string> Place = _ => null;

    public void Read(string file)
    {
        foreach (var member in XDocument.Load(file, LoadOptions.PreserveWhitespace).Descendants("member")) members[(string)member.Attribute("name")] = member;
    }

    /// <summary>A member's comment; with <c>inheritdoc</c> or none, that of what it overrides or carries out.</summary>
    public XElement Of(MemberInfo member)
    {
        for (int deep = 0; member != null && deep < 8; deep++)
        {
            var own = members.GetValueOrDefault(Signatures.Id(member));
            if (own != null && own.Element("inheritdoc") == null) return own;
            // (a type without a comment is not what its base is)
            if (own == null && member is Type) return null;
            member = Above(member);
        }
        return null;
    }

    static MemberInfo Above(MemberInfo member)
    {
        if (member is Type type) return type.BaseType is { } b && b != typeof(object) ? Open(b) : null;
        if (member.DeclaringType is not { IsInterface: false, IsEnum: false } its) return null;
        if (member is MethodInfo method)
        {
            var first = method.GetBaseDefinition();
            if (first.DeclaringType != its) return Open(first);
            foreach (var its1 in its.GetInterfaces())
            {
                if (its.IsGenericTypeDefinition || its.IsInterface) break;
                var map = its.GetInterfaceMap(its1);
                int at = Array.IndexOf(map.TargetMethods, method);
                if (at >= 0) return Open(map.InterfaceMethods[at]);
            }
            return null;
        }
        if (member is PropertyInfo property)
        {
            if (property.GetIndexParameters().Length > 0) return null;
            const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;
            for (var b = its.BaseType; b != null; b = b.BaseType) if (Open(b).GetProperty(member.Name, All) is { } over) return over;
            foreach (var i in its.GetInterfaces()) if (Open(i).GetProperty(member.Name, All) is { } over) return over;
        }
        return null;
    }

    static Type Open(Type type) => type.IsConstructedGenericType ? type.GetGenericTypeDefinition() : type;
    static MethodInfo Open(MethodInfo m) => m.DeclaringType.IsConstructedGenericType ? (MethodInfo)m.Module.ResolveMethod(m.MetadataToken) : m;

    public string Text(XElement comment, string part)
    {
        var made = new StringBuilder();
        foreach (var element in comment?.Elements(part) ?? []) Write(made, element);
        return Tidy(made.ToString());
    }

    public IEnumerable<(string Name, string Text)> Named(XElement comment, string part) =>
        (comment?.Elements(part) ?? []).Select(e => { var made = new StringBuilder(); Write(made, e); return ((string)e.Attribute("name"), Tidy(made.ToString()).Replace("\n\n", " ")); }).Where(p => p.Item2.Length > 0);

    /// <summary>Runs of blanks are one; an empty line stays between paragraphs; code keeps its lines.</summary>
    static string Tidy(string text)
    {
        var parts = text.Split('\u0001');
        // (every other part is a block of code)
        for (int i = 0; i < parts.Length; i += 2) parts[i] = Blanks().Replace(parts[i].Replace("\u0002", "\u0003"), " ").Replace(" \u0003", "\u0003").Replace("\u0003 ", "\u0003").Replace("\u0003", "\n\n").TrimEnd(' ');
        return string.Concat(parts).Trim();
    }

    void Write(StringBuilder to, XElement element)
    {
        foreach (var node in element.Nodes())
        {
            if (node is XText text) { to.Append(Safe(text.Value)); continue; }
            if (node is not XElement e) continue;
            switch (e.Name.LocalName)
            {
                case "see" or "seealso":
                    if ((string)e.Attribute("cref") is { } cref) to.Append(Link(cref));
                    else if ((string)e.Attribute("href") is { } address) to.Append($"[{(e.Value.Length > 0 ? Safe(e.Value) : address)}]({address})");
                    else to.Append($"`{(string)e.Attribute("langword")}`");
                    break;
                case "paramref" or "typeparamref": to.Append($"`{(string)e.Attribute("name")}`"); break;
                case "c": to.Append(Code(e.Value)); break;
                case "code": to.Append("\u0001\n\n```\n").Append(e.Value.Trim('\r', '\n').TrimEnd()).Append("\n```\n\n\u0001"); break;
                case "para" or "item": to.Append('\u0002'); if (e.Name == "item") to.Append("- "); Write(to, e); to.Append('\u0002'); break;
                case "br": to.Append('\u0002'); break;
                default: Write(to, e); break;
            }
        }
    }

    static string Code(string text) => text.Contains('`') ? $"`` {text} ``" : $"`{Blanks().Replace(text, " ")}`";
    static string Safe(string text) => text.Replace("<", "&lt;").Replace("*", "\\*").Replace("|", "\\|").Replace("[", "\\[").Replace("_", "\\_");

    string Link(string cref)
    {
        if (cref.Length < 3 || cref[1] != ':') return $"`{cref}`";
        string path = cref[2..], name = path.IndexOf('(') is > 0 and var open ? path[..open] : path;
        var parts = name.Split('.');
        bool type = cref[0] == 'T';
        string shown = type || parts.Length < 2 ? parts[^1] : $"{parts[^2]}.{parts[^1]}";
        shown = Ticks().Replace(shown.Replace(".#ctor", ""), "");
        string place = Place(type ? path : name[..Math.Max(0, name.LastIndexOf('.'))]);
        return place == null ? $"`{shown}`" : $"[`{shown}`]({place})";
    }

    [GeneratedRegex(@"\s+")] private static partial Regex Blanks();
    [GeneratedRegex(@"`+\d+")] private static partial Regex Ticks();
}
