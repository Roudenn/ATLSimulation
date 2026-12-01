using System.Diagnostics;
using System.IO.Compression;
using Robust.Packaging;
using Robust.Packaging.AssetProcessing;
using Robust.Packaging.AssetProcessing.Passes;
using Robust.Packaging.Utility;
using Robust.Shared.Timing;

namespace Content.Packaging;

public static class ClientPackaging
{
    /// <summary>
    /// Be advised this can be called from server packaging during a HybridACZ build.
    /// </summary>
    public static async Task PackageClient(bool skipBuild, bool logBuild, string configuration, IPackageLogger logger, List<string>? platforms = null)
    {
        platforms ??= PlatformReg.PlatformRidsDefault;

        // Good variable naming right here.
        foreach (var platform in PlatformReg.Platforms)
        {
            if (!platforms.Contains(platform.Rid))
                continue;

            await BuildPlatform(platform, skipBuild, logBuild, configuration, logger);
        }
    }

    private static async Task BuildPlatform(PlatformReg platform,
        bool skipBuild,
        bool logBuild,
        string configuration,
        IPackageLogger logger)
    {
        logger.Info($"Building client for {platform.TargetOs}...");

        if (!skipBuild)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = "dotnet",
                ArgumentList =
                {
                    "build",
                    Path.Combine("Content.Client", "Content.Client.csproj"),
                    "-c", configuration,
                    "--nologo",
                    "/v:m",
                    $"/p:TargetOs={platform.TargetOs}",
                    "/t:Rebuild",
                    "/p:FullRelease=true",
                    "/m"
                }
            };

            if (logBuild)
            {
                startInfo.ArgumentList.Add($"/bl:{Path.Combine("release", "client.binlog")}");
                startInfo.ArgumentList.Add("/p:ReportAnalyzer=true");
            }

            await ProcessHelpers.RunCheck(startInfo);

            await SharedPackaging.Publish(platform.Rid, platform.TargetOs, configuration, true);
        }

        logger.Info($"Packaging {platform.Rid} client...");

        var sw = RStopwatch.StartNew();
        {
            await using var zipFile =
                File.Open(Path.Combine("release", $"SS14.Client_{platform.Rid}.zip"), FileMode.Create, FileAccess.ReadWrite);
            using var zip = new ZipArchive(zipFile, ZipArchiveMode.Update);
            var writer = new AssetPassZipWriter(zip);

            await WriteResources(platform, "", writer, logger, default);
            await writer.FinishedTask;
        }

        logger.Info($"Finished packaging client in {sw.Elapsed}");
    }

    public static async Task WriteResources(
        PlatformReg platform,
        string contentDir,
        AssetPass pass,
        IPackageLogger logger,
        CancellationToken cancel)
    {
        var graph = new ClientAssetGraph();
        var passes = graph.AllPasses.ToList();
        pass.Dependencies.Add(new AssetPassDependency(graph.Output.Name));
        passes.Add(pass);

        var dropSvgPass = new AssetPassFilterDrop(f => f.Path.EndsWith(".svg"))
        {
            Name = "DropSvgPass",
        };
        dropSvgPass.AddDependency(graph.InputResources).AddBefore(graph.PresetPassesResources);
        passes.Add(dropSvgPass);

        AssetGraph.CalculateGraph(passes, logger);

        var inputPassCore = graph.InputCore;
        var inputPassResources = graph.InputResources;

        // Additional assemblies that need to be copied such as EFCore.
        var sourcePath = Path.Combine(contentDir, "bin", "Content.Client");

        var deps = DepsHandler.Load(Path.Combine(sourcePath, "Content.Client.deps.json"));

        var contentAssemblies = SharedPackaging.GetContentAssemblyNamesToCopy(deps, true);

        await RobustSharedPackaging.DoResourceCopy(
            Path.Combine("RobustToolbox", "bin", "Client",
                platform.Rid,
                "publish"),
            inputPassCore,
            SharedPackaging.BinSkipFolders,
            cancel: cancel);

        await RobustSharedPackaging.WriteContentAssemblies(
            inputPassResources,
            contentDir,
            "Content.Client",
            contentAssemblies,
            cancel: cancel);

        await WriteClientResources(
            contentDir,
            inputPassResources,
            SharedPackaging.AdditionalIgnoredResources,
            cancel);

        inputPassCore.InjectFinished();
        inputPassResources.InjectFinished();
    }

    // This exists because RobustClientPackaging doesn't copy engine resources by default.
    private static async Task WriteClientResources(
        string contentDir,
        AssetPass pass,
        IReadOnlySet<string> additionalIgnoredResources,
        CancellationToken cancel = default
    )
    {
        var ignoreSet = RobustSharedPackaging.SharedIgnoredResources;

        await RobustSharedPackaging.DoResourceCopy(
            Path.Combine(contentDir, "Resources"),
            pass,
            ignoreSet.Union(additionalIgnoredResources).ToHashSet(),
            cancel: cancel);

        await RobustSharedPackaging.DoResourceCopy(
            Path.Combine("RobustToolbox", "Resources"),
            pass,
            ignoreSet,
            cancel: cancel);
    }
}

public sealed class ClientAssetGraph
{
    /// <summary>
    /// Input pass for core files.
    /// </summary>
    /// <seealso cref="InputResources"/>
    public AssetPassPipe InputCore { get; }

    public AssetPassPipe PresetPassesCore { get; }

    /// <summary>
    /// Input pass for server resource files. Everything that will go into <c>Resources/</c>.
    /// </summary>
    /// <remarks>
    /// Do not prefix file paths with <c>Resources/</c>, the asset pass will automatically remap them.
    /// </remarks>
    /// <seealso cref="InputCore"/>
    public AssetPassPipe InputResources { get; }

    public AssetPassPipe PresetPassesResources { get; }

    public AssetPassPipe Output { get; }
    public AssetPassNormalizeText NormalizeText { get; }
    public AssetPassMergeTextDirectories MergePrototypeDirectories { get; }
    public AssetPassMergeTextDirectories MergeLocaleDirectories { get; }
    public AssetPassPackRsis PackRsis { get; }

    /// <summary>
    /// Responsible for putting resources into the "<c>Resources/</c>" folder.
    /// </summary>
    public AssetPassPrefix PrefixResources { get; }

    /// <summary>
    /// Collection of all passes in this preset graph.
    /// </summary>
    public IReadOnlyCollection<AssetPass> AllPasses { get; }

    /// <param name="parallel">Should inputs be run in parallel. Should only be turned off for debugging.</param>
    public ClientAssetGraph(bool parallel = true)
    {
        // The code injecting the list of source files is assumed to be pretty single-threaded.
        // We use a parallelizing input to break out all the work on files coming in onto multiple threads.
        InputCore = new AssetPassPipe { Name = "RobustClientAssetGraphInput", Parallelize = parallel };
        PresetPassesCore = new AssetPassPipe { Name = "RobustClientAssetGraphPresetPasses" };

        InputResources = new AssetPassPipe { Name = "RobustClientAssetGraphInputResources", Parallelize = parallel };
        PresetPassesResources = new AssetPassPipe { Name = "RobustClientAssetGraphPresetPassesResources" };

        PresetPassesCore.AddDependency(InputCore);

        Output = new AssetPassPipe { Name = "RobustClientAssetGraphOutput", CheckDuplicates = true };
        NormalizeText = new AssetPassNormalizeText { Name = "RobustClientAssetGraphNormalizeText" };
        MergePrototypeDirectories = new AssetPassMergeTextDirectories(
            "Prototypes",
            "yml",
            // Separate each merged YAML file with a document to provide proper isolation.
            formatterHead: file => $"--- # BEGIN {file}",
            formatterTail: file => $"# END {file}")
        {
            Name = "RobustClientAssetGraphMergePrototypeDirectories"
        };
        MergeLocaleDirectories = new AssetPassMergeTextDirectories(
            "Locale",
            "ftl",
            formatterHead: file => $"# BEGIN {file}",
            formatterTail: file => $"# END {file}")
        {
            Name = "RobustClientAssetGraphMergeLocaleDirectories"
        };
        PackRsis = new AssetPassPackRsis
        {
            Name = "RobustClientAssetGraphPackRsis",
        };
        PrefixResources = new AssetPassPrefix("Resources/") { Name = "RobustClientAssetGraphPrefixResources" };

        PresetPassesResources.AddDependency(InputResources);
        PackRsis.AddDependency(PresetPassesResources).AddBefore(NormalizeText);
        MergePrototypeDirectories.AddDependency(PresetPassesResources).AddBefore(NormalizeText);
        MergeLocaleDirectories.AddDependency(PresetPassesResources).AddBefore(NormalizeText);
        NormalizeText.AddDependency(PresetPassesResources);
        // RSI packing goes through text normalization,
        // to catch meta.jsons that have been skipped by the RSI packing pass.
        NormalizeText.AddDependency(PackRsis);

        PrefixResources.AddDependency(PresetPassesResources);
        PrefixResources.AddDependency(NormalizeText);
        PrefixResources.AddDependency(MergePrototypeDirectories);
        PrefixResources.AddDependency(MergeLocaleDirectories);
        PrefixResources.AddDependency(PackRsis);
        Output.AddDependency(PrefixResources);

        AllPasses = new AssetPass[]
        {
            InputCore,
            PresetPassesCore,
            InputResources,
            PresetPassesResources,
            Output,
            NormalizeText,
            MergePrototypeDirectories,
            MergeLocaleDirectories,
            PrefixResources,
            PackRsis,
        };
    }
}
