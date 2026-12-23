using System.Reflection;
using CodexEngine.ApiDocs;

const string Help = """
    codex-apidocs [--out DIR] [assembly name ...]
      Writes the public API with its comments as Markdown, a file per namespace and README.md as the index.
      --out DIR   the folder (artifacts/api of the engine); the .md files an earlier run wrote there are replaced
      names       assemblies beside this program, without .dll (else the engine's own)
    """;
string[] engine = ["CodexECS", "CodexNetworking", "CodexEngine.Runtime", "CodexEngine.Framework", "CodexEngine.Rendering", "CodexEngine.Devices", "CodexEngine.Import", "CodexEngine.Ui", "CodexEngine.EditorApi"];
string to = null;
var names = new List<string>();
for (int i = 0; i < args.Length; i++)
    switch (args[i])
    {
        case "--help" or "-h": Console.WriteLine(Help); return 0;
        case "--out" when i + 1 < args.Length: to = Path.GetFullPath(args[++i]); break;
        case var name when !name.StartsWith('-'): names.Add(name); break;
        default: Console.Error.WriteLine($"codex-apidocs: {args[i]} is not known"); Console.Error.WriteLine(Help); return 2;
    }
if (to == null)
{
    var at = new DirectoryInfo(AppContext.BaseDirectory);
    while (at != null && !File.Exists(Path.Combine(at.FullName, "CodexEngine.sln"))) at = at.Parent;
    if (at == null) { Console.Error.WriteLine("codex-apidocs: name a folder with --out"); return 2; }
    to = Path.Combine(at.FullName, "artifacts", "api");
}
try
{
    var assemblies = new List<Assembly>();
    var comments = new Comments();
    foreach (string name in names.Count > 0 ? names.ToArray() : engine)
    {
        // (only looked at: nothing of it runs)
        assemblies.Add(Assembly.Load(new AssemblyName(name)));
        string xml = Path.Combine(AppContext.BaseDirectory, name + ".xml");
        if (File.Exists(xml)) comments.Read(xml);
        else Console.WriteLine($"{name}: no {name}.xml, so only its signatures are written: build with -p:CodexDocs=true");
    }
    var (types, files) = new ApiWriter(assemblies, comments).Write(to);
    Console.WriteLine($"{types} types in {files} namespaces: {Path.Combine(to, "README.md")}");
    return 0;
}
catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Xml.XmlException or BadImageFormatException) { Console.Error.WriteLine($"codex-apidocs: {e.Message}"); return 1; }
