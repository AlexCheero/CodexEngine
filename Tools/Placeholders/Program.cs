using System.Globalization;
using System.Text.Json;
using CodexEngine.Rendering.Procedural;
using CodexEngine.Runtime.Animation;

// Exit codes: 0 the clips are written, 1 they cannot be made for this skeleton, 2 the call is wrong.
const string Help = """
    codex-placeholders <skeleton.cxanim> [options]
      Makes stand-in clips for a two-armed, two-legged skeleton: the one of an imported model or of any clips' file.
      --out F             the file to write (else <skeleton>_placeholder.cxanim beside it). Clips it has stay as they are:
                          only those it lacks are added
      --replace           ... and the ones by these names are made anew
      --clips a,b,...     these clips (else all: --list names them)
      --machine           a state machine over them too, <out>.animator.json, unless there is one
      --content P         the folder the machine names the set from (else the file's own)
      --rate N            frames a second (30)
      --tuning F[:preset] a gait's numbers in place of the defaults
      --write-tuning F    writes the gait's numbers to a file to change, and ends
      --root-motion       the clips move the body (else the game does; the motion is in them either way)
      --bone Role=name    a bone the names do not tell, once for each (--bones shows what was told)
      --bones             says which bone was taken for what, and ends
      --list              names the clips, and ends
    """;

string from = null, to = null, tuning = null, content = null, only = null;
bool replace = false, machine = false, show = false;
var options = new PlaceholderOptions();
var named = new Dictionary<FigureBone, string>();
for (int i = 0; i < args.Length; i++)
    switch (args[i])
    {
        case "--help" or "-h": Console.WriteLine(Help); return 0;
        case "--list": foreach (var c in PlaceholderClips.All) Console.WriteLine($"{c.Name,-14}{(c.Loop ? "loop  " : "once  ")}{c.About}"); return 0;
        case "--write-tuning" when i + 1 < args.Length:
            try { new GaitTuning().Write(Path.GetFullPath(args[i + 1])); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return Wrong(e.Message); }
            Console.WriteLine($"{args[i + 1]}: the gait's numbers");
            return 0;
        case "--out" when i + 1 < args.Length: to = args[++i]; break;
        case "--clips" when i + 1 < args.Length: only = args[++i]; break;
        case "--content" when i + 1 < args.Length: content = args[++i]; break;
        case "--tuning" when i + 1 < args.Length: tuning = args[++i]; break;
        case "--rate" when i + 1 < args.Length && float.TryParse(args[i + 1], CultureInfo.InvariantCulture, out float rate) && rate is >= 1 and <= 240: options.Rate = rate; i++; break;
        case "--bone" when i + 1 < args.Length && args[i + 1].Split('=', 2) is [var role, var bone] && Enum.TryParse<FigureBone>(role, true, out var which) && Enum.IsDefined(which): named[which] = bone; i++; break;
        case "--replace": replace = true; break;
        case "--machine": machine = true; break;
        case "--root-motion": options.RootMotion = true; break;
        case "--bones": show = true; break;
        case var file when from == null && !file.StartsWith('-'): from = file; break;
        default: return Wrong($"{args[i]} is not known, or its value is missing or wrong");
    }
if (from == null) return Wrong("which skeleton?");

List<PlaceholderClip> clips;
try
{
    clips = only == null ? [.. PlaceholderClips.All] : only.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct().Select(PlaceholderClips.Find).ToList();
    if (tuning != null) options.Tuning = GaitTuning.Read(tuning);
}
catch (Exception e) when (e is IOException or KeyNotFoundException or JsonException or InvalidOperationException) { return Wrong(e.Message); }

const string Extension = AnimationSet.Extension;
to ??= Path.ChangeExtension(from, null) + "_placeholder" + Extension;
if (!to.EndsWith(Extension, StringComparison.OrdinalIgnoreCase)) to += Extension;
string plain = to[..^Extension.Length];
try
{
    var rig = new FigureRig(AnimationSet.LoadPlain(from).Skeleton, named);
    if (show)
    {
        foreach (var role in Enum.GetValues<FigureBone>()) Console.WriteLine($"{role,-14}{rig.Skeleton.Names[rig[role]]}");
        Console.WriteLine($"{rig.Scale:0.####} metres to a unit");
        return 0;
    }
    var set = File.Exists(to) ? AnimationSet.LoadPlain(to) : new AnimationSet(rig.Skeleton);
    if (!set.Skeleton.Matches(rig.Skeleton)) throw new InvalidDataException($"{to} is there already, for another skeleton");
    int made = 0;
    foreach (var clip in clips)
    {
        int there = set.IndexOf(clip.Name);
        if (there >= 0 && !replace) { Console.WriteLine($"{clip.Name}: kept as it is in {to}"); continue; }
        var fresh = PlaceholderClips.Make(rig, clip, options);
        if (there >= 0) set.Clips[there] = fresh; else set.Clips.Add(fresh);
        Console.WriteLine($"{clip.Name,-14}{fresh.Duration:0.00} s, {fresh.Frames} frames{(fresh.HasRootMotion ? $", {fresh.RootAt(fresh.Duration).Move.Length():0.00} a round" : "")}");
        made++;
    }
    if (made > 0) set.Save(to);
    Console.WriteLine($"{to}: {made} clips made, {set.Clips.Count} in it");
    if (machine)
    {
        string over = plain + AnimatorFile.Extension;
        if (File.Exists(over)) Console.WriteLine($"{over}: there already, kept");
        else
        {
            PlaceholderClips.Machine(set, Path.GetRelativePath(content ?? Path.GetDirectoryName(Path.GetFullPath(to)), plain).Replace('\\', '/'), rig.Scale).Save(over);
            Console.WriteLine($"{over}: a state machine over them");
        }
    }
    return 0;
}
catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { Console.Error.WriteLine("codex-placeholders: " + e.Message); return 1; }

static int Wrong(string why) { Console.Error.WriteLine("codex-placeholders: " + why); Console.Error.WriteLine(Help); return 2; }
