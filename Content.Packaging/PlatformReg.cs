namespace Content.Packaging;

public readonly record struct PlatformReg(string Rid, string TargetOs, bool BuildByDefault)
{
    public static readonly List<PlatformReg> Platforms = new()
    {
        new PlatformReg("win-x64", "Windows", true),
        new PlatformReg("win-arm64", "Windows", false),
        new PlatformReg("linux-x64", "Linux", true),
        new PlatformReg("linux-arm64", "Linux", false),
        new PlatformReg("osx-x64", "MacOS", false),
        new PlatformReg("osx-arm64", "MacOS", false),
        // Non-default platforms (i.e. for Watchdog Git)
        new PlatformReg("freebsd-x64", "FreeBSD", false),
    };

    public static List<string> PlatformRids => PlatformReg.Platforms
        .Select(o => o.Rid)
        .ToList();

    public static List<string> PlatformRidsDefault => PlatformReg.Platforms
        .Where(o => o.BuildByDefault)
        .Select(o => o.Rid)
        .ToList();
}
