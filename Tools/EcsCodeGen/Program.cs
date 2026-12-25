using CodexEngine.Tools;

// codex-ecsgen [--check] [folder of CodexECS]: writes CodexECS's generated files, or says which are not what the templates give.
bool check = args.Contains("--check");
string folder = args.FirstOrDefault(a => !a.StartsWith("--")) ?? Find();
int differ = 0;
foreach (var (file, text) in EcsTemplates.All())
{
    string path = Path.Combine(folder, file);
    if (File.Exists(path) && File.ReadAllText(path).ReplaceLineEndings("\n") == text) continue;
    differ++;
    Console.WriteLine(check ? $"{file} is not what the templates give: run Tools/EcsCodeGen" : $"wrote {path}");
    if (!check) File.WriteAllText(path, text);
}
return check && differ > 0 ? 1 : 0;

static string Find()
{
    for (var at = new DirectoryInfo(Environment.CurrentDirectory); at != null; at = at.Parent)
        if (File.Exists(Path.Combine(at.FullName, "CodexECS", "CodexECS.csproj"))) return Path.Combine(at.FullName, "CodexECS");
    throw new DirectoryNotFoundException("no CodexECS folder here or above: name it");
}
