namespace CodexEngine.Export;

/// <summary>What an export is made for.</summary>
public enum ExportPlatform
{
    /// <summary>64-bit Windows: a folder with the program.</summary>
    Windows,
    /// <summary>64-bit Linux on Intel and AMD: a folder with the program.</summary>
    Linux,
    /// <summary>macOS on Apple's own processors: an .app.</summary>
    MacOS,
    /// <summary>Android on 64-bit ARM: an .apk and an .aab.</summary>
    Android,
    /// <summary>iPhone and iPad: an .ipa. Its last step needs a Mac.</summary>
    IOS,
}

/// <summary>The names of the platforms.</summary>
public static class ExportPlatforms
{
    /// <summary>Every platform, in the order of their numbers.</summary>
    public static IReadOnlyList<ExportPlatform> All { get; } = Enum.GetValues<ExportPlatform>();

    /// <summary>.NET's name of the platform.</summary>
    public static string Runtime(this ExportPlatform platform) => platform switch
    {
        ExportPlatform.Windows => "win-x64", ExportPlatform.Linux => "linux-x64", ExportPlatform.MacOS => "osx-arm64", ExportPlatform.Android => "android-arm64", ExportPlatform.IOS => "ios-arm64",
        _ => throw new ArgumentOutOfRangeException(nameof(platform)),
    };

    /// <summary>The word for it on a command line and in the names of folders.</summary>
    public static string Word(this ExportPlatform platform) => platform.ToString().ToLowerInvariant();

    public static bool IsMobile(this ExportPlatform platform) => platform is ExportPlatform.Android or ExportPlatform.IOS;

    /// <summary>The platform a word names, in capitals or not.</summary>
    public static bool TryParse(string word, out ExportPlatform platform)
    {
        // (a number would pass for one too)
        platform = default;
        return word != null && word.Length > 0 && char.IsAsciiLetter(word[0]) && Enum.TryParse(word, ignoreCase: true, out platform) && Enum.IsDefined(platform);
    }
}
