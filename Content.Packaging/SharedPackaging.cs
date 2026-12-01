using System.Diagnostics;
using Robust.Packaging.Utility;

namespace Content.Packaging;

public sealed class SharedPackaging
{
    public static readonly IReadOnlySet<string> AdditionalIgnoredResources = new HashSet<string>
    {
        // MapRenderer outputs into Resources. Avoid these getting included in packaging.
        "MapImages",
    };

    public static readonly HashSet<string> BinSkipFolders = new()
    {
        // Roslyn localization files, screw em.
        "cs",
        "de",
        "es",
        "fr",
        "it",
        "ja",
        "ko",
        "pl",
        "pt-BR",
        "ru",
        "tr",
        "zh-Hans",
        "zh-Hant"
    };

    private static readonly List<string> NotExtraAssemblies = new()
    {
        "JetBrains.Annotations",
    };

    // This returns both content assemblies (e.g. Content.Server.dll) and dependencies (e.g. Npgsql)
    public static IEnumerable<string> GetContentAssemblyNamesToCopy(DepsHandler deps, bool isClient)
    {
        IEnumerable<string> depsContent;
        IEnumerable<string> depsRobust;
        if (isClient)
        {
            depsContent = deps.RecursiveGetLibrariesFrom("Content.Client").SelectMany(GetLibraryNames);
            depsRobust = deps.RecursiveGetLibrariesFrom("Robust.Client").SelectMany(GetLibraryNames);
        }
        else
        {
            depsContent = deps.RecursiveGetLibrariesFrom("Content.Server").SelectMany(GetLibraryNames);
            depsRobust = deps.RecursiveGetLibrariesFrom("Robust.Server").SelectMany(GetLibraryNames);
        }

        var depsContentExclusive = depsContent.Except(depsRobust).ToHashSet();

        // Remove .dll suffix and apply filtering.
        var names = depsContentExclusive.Select(p => p[..^4]).Where(p => !NotExtraAssemblies.Any(p.StartsWith));

        return names;

        IEnumerable<string> GetLibraryNames(string library) => deps.Libraries[library].GetDllNames();
    }

    public static async Task Publish(string runtime, string targetOs, string configuration, bool isClient)
    {
        var suffix = isClient ? "Client" : "Server";
        await ProcessHelpers.RunCheck(new ProcessStartInfo
        {
            FileName = "dotnet",
            ArgumentList =
            {
                "publish",
                "--runtime", runtime,
                "--no-self-contained",
                "-c", configuration,
                $"/p:TargetOs={targetOs}",
                "/p:FullRelease=True",
                "/m",
                $"RobustToolbox/Robust.{suffix}/Robust.{suffix}.csproj"
            }
        });
    }
}
