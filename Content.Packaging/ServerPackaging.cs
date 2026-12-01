using System.Diagnostics;
using System.IO.Compression;
using Robust.Packaging;
using Robust.Packaging.AssetProcessing;
using Robust.Packaging.AssetProcessing.Passes;
using Robust.Packaging.Utility;
using Robust.Shared.Timing;

namespace Content.Packaging;

public static class ServerPackaging
{
    private static IReadOnlySet<string> ServerContentIgnoresResources { get; } = new HashSet<string>
    {
        "ServerInfo",
        "Changelog",
    };

    public static async Task PackageServer(bool skipBuild, bool hybridAcz, bool logBuild, IPackageLogger logger, string configuration, List<string>? platforms = null)
    {
        platforms ??= PlatformReg.PlatformRidsDefault;

        // Good variable naming right here.
        foreach (var platform in PlatformReg.Platforms)
        {
            if (!platforms.Contains(platform.Rid))
                continue;

            if (hybridAcz)
            {
                // Hybrid ACZ involves a file "Content.Client.zip" in the server executable directory.
                // Rather than hosting the client ZIP on the watchdog or on a separate server,
                //  Hybrid ACZ uses the ACZ hosting functionality to host it as part of the status host,
                //  which means that features such as automatic UPnP forwarding still work properly.
                await ClientPackaging.PackageClient(skipBuild, logBuild, configuration, logger);
            }

            await BuildPlatform(platform, skipBuild, hybridAcz, logBuild, configuration, logger);
        }
    }

    private static async Task BuildPlatform(PlatformReg platform,
        bool skipBuild,
        bool hybridAcz,
        bool logBuild,
        string configuration,
        IPackageLogger logger)
    {
        logger.Info($"Building project for {platform.TargetOs}...");

        if (!skipBuild)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = "dotnet",
                ArgumentList =
                {
                    "build",
                    Path.Combine("Content.Server", "Content.Server.csproj"),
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
                startInfo.ArgumentList.Add($"/bl:{Path.Combine("release", $"server-{platform.Rid}.binlog")}");
                startInfo.ArgumentList.Add("/p:ReportAnalyzer=true");
            }

            await ProcessHelpers.RunCheck(startInfo);

            await SharedPackaging.Publish(platform.Rid, platform.TargetOs, configuration, false);
        }

        logger.Info($"Packaging {platform.Rid} server...");

        var sw = RStopwatch.StartNew();
        {
            await using var zipFile =
                File.Open(Path.Combine("release", $"SS14.Server_{platform.Rid}.zip"), FileMode.Create, FileAccess.ReadWrite);
            using var zip = new ZipArchive(zipFile, ZipArchiveMode.Update);
            var writer = new AssetPassZipWriter(zip);

            await WriteServerResources(platform, "", writer, logger, hybridAcz, default);
            await writer.FinishedTask;
        }

        logger.Info($"Finished packaging server in {sw.Elapsed}");
    }

    private static async Task WriteServerResources(
        PlatformReg platform,
        string contentDir,
        AssetPass pass,
        IPackageLogger logger,
        bool hybridAcz,
        CancellationToken cancel)
    {
        var graph = new RobustServerAssetGraph();
        var passes = graph.AllPasses.ToList();

        pass.Dependencies.Add(new AssetPassDependency(graph.Output.Name));
        passes.Add(pass);

        AssetGraph.CalculateGraph(passes, logger);

        var inputPassCore = graph.InputCore;
        var inputPassResources = graph.InputResources;

        // Additional assemblies that need to be copied such as EFCore.
        var sourcePath = Path.Combine(contentDir, "bin", "Content.Server");

        var deps = DepsHandler.Load(Path.Combine(sourcePath, "Content.Server.deps.json"));

        var contentAssemblies = SharedPackaging.GetContentAssemblyNamesToCopy(deps, false);

        await RobustSharedPackaging.DoResourceCopy(
            Path.Combine("RobustToolbox", "bin", "Server",
            platform.Rid,
            "publish"),
            inputPassCore,
            SharedPackaging.BinSkipFolders,
            cancel: cancel);

        await RobustSharedPackaging.WriteContentAssemblies(
            inputPassResources,
            contentDir,
            "Content.Server",
            contentAssemblies,
            cancel: cancel);

        await RobustServerPackaging.WriteServerResources(
            contentDir,
            inputPassResources,
            ServerContentIgnoresResources.Concat(SharedPackaging.AdditionalIgnoredResources).ToHashSet(),
            cancel);

        if (hybridAcz)
        {
            inputPassCore.InjectFileFromDisk("Content.Client.zip", Path.Combine("release", "SS14.Client.zip"));
        }

        inputPassCore.InjectFinished();
        inputPassResources.InjectFinished();
    }
}

public readonly record struct PlatformReg(string Rid, string TargetOs, bool BuildByDefault)
{
    public static readonly List<PlatformReg> Platforms = new()
    {
        new PlatformReg("win-x64", "Windows", false),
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
