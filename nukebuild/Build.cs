using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Xml.Linq;
using Nuke.Common;
using Nuke.Common.Tooling;
using Nuke.Common.Tools.DotNet;
using static Nuke.Common.EnvironmentInfo;
using static Nuke.Common.Tools.DotNet.DotNetTasks;
using static Serilog.Log;
using NuGet.Configuration;
using NuGet.Versioning;
using Nuke.Common.CI.AzurePipelines;
using Nuke.Common.IO;

/*
 Before editing this file, install support plugin for your IDE,
 running and debugging a particular target (optionally without deps) would be way easier
 ReSharper/Rider - https://plugins.jetbrains.com/plugin/10803-nuke-support
 VSCode - https://marketplace.visualstudio.com/items?itemName=nuke.support

 */

partial class Build : NukeBuild
{
    BuildParameters Parameters { get; set; }

#nullable enable
    ApiDiffHelper.GlobalDiffInfo? GlobalDiff { get; set; }
#nullable restore

    [NuGetPackage("Microsoft.DotNet.ApiCompat.Tool", "Microsoft.DotNet.ApiCompat.Tool.dll", Framework = "net8.0")]
    Tool ApiCompatTool;

    [NuGetPackage("Microsoft.DotNet.ApiDiff.Tool", "Microsoft.DotNet.ApiDiff.Tool.dll", Framework = "net8.0")]
    Tool ApiDiffTool;

    [NuGetPackage("dotnet-ilrepack", "ILRepackTool.dll", Framework = "net8.0")]
    Tool IlRepackTool;

    [NuGetPackage("CycloneDX", "CycloneDX.dll", Framework = "net10.0")]
    Tool CycloneDxTool;

    protected override void OnBuildInitialized()
    {
        Parameters = new BuildParameters(this, ScheduledTargets.Contains(BuildToNuGetCache));

        Information("Building version {0} of Avalonia ({1}) using version {2} of Nuke.",
            Parameters.Version,
            Parameters.Configuration,
            typeof(NukeBuild).Assembly.GetName().Version.ToString());

        if (Parameters.IsLocalBuild)
        {
            Information("Repository Name: " + Parameters.RepositoryName);
            Information("Repository Branch: " + Parameters.RepositoryBranch);
        }

        Information("Configuration: " + Parameters.Configuration);
        Information("IsLocalBuild: " + Parameters.IsLocalBuild);
        Information("IsRunningOnUnix: " + Parameters.IsRunningOnUnix);
        Information("IsRunningOnWindows: " + Parameters.IsRunningOnWindows);
        Information("IsRunningOnGitHubActions: " + Parameters.IsRunningOnGitHubActions);
        Information("IsPullRequest: " + Parameters.IsPullRequest);
        Information("IsMainRepo: " + Parameters.IsMainRepo);
        Information("IsMasterBranch: " + Parameters.IsMasterBranch);
        Information("IsReleaseBranch: " + Parameters.IsReleaseBranch);
        Information("IsReleasable: " + Parameters.IsReleasable);
        Information("IsMyGetRelease: " + Parameters.IsMyGetRelease);
        Information("IsNuGetRelease: " + Parameters.IsNuGetRelease);

        void ExecWait(string preamble, string command, string args)
        {
            Console.WriteLine(preamble);
            Process.Start(new ProcessStartInfo(command, args) { UseShellExecute = false }).WaitForExit();
        }

        ExecWait("dotnet version:", "dotnet", "--info");
        ExecWait("dotnet workloads:", "dotnet", "workload list");
        Information("Processor count: " + Environment.ProcessorCount);
        Information("Available RAM: " + GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 0x100000 + "MB");

        if (Host is AzurePipelines azurePipelines)
            azurePipelines.UpdateBuildNumber(Parameters.Version);
    }

    DotNetConfigHelper ApplySettingCore(DotNetConfigHelper c)
    {
        if (Parameters.IsRunningOnGitHubActions)
            c.AddProperty("JavaSdkDirectory", GetVariable<string>("JAVA_HOME_11_X64"));
        c.AddProperty("PackageVersion", Parameters.Version)
            .SetConfiguration(Parameters.Configuration)
            .SetVerbosity(DotNetVerbosity.minimal);
        if (Parameters.IsPackingToLocalCache)
            c
                .AddProperty("ForcePackAvaloniaNative", "True")
                .AddProperty("SkipObscurePlatforms", "True")
                .AddProperty("SkipBuildingSamples", "True")
                .AddProperty("SkipBuildingTests", "True");
        return c;
    }

    DotNetBuildSettings ApplySetting(DotNetBuildSettings c, Configure<DotNetBuildSettings> configurator = null) =>
        ApplySettingCore(c).Build.Apply(configurator);

    DotNetPackSettings ApplySetting(DotNetPackSettings c, Configure<DotNetPackSettings> configurator = null) =>
        ApplySettingCore(c).Pack.Apply(configurator);

    DotNetTestSettings ApplySetting(DotNetTestSettings c, Configure<DotNetTestSettings> configurator = null) =>
        ApplySettingCore(c).Test.Apply(configurator);

    DotNetRunSettings ApplySetting(DotNetRunSettings c, Configure<DotNetRunSettings> configurator = null) =>
        ApplySettingCore(c).Run.Apply(configurator);

    Target Clean => _ => _.Executes(() =>
    {
        foreach (var buildDir in Parameters.BuildDirs)
        {
            Information("Deleting {Directory}", buildDir);
            buildDir.DeleteDirectory();
        }

        CleanDirectory(Parameters.ArtifactsDir);
        CleanDirectory(Parameters.NugetIntermediateRoot);
        CleanDirectory(Parameters.NugetRoot);
        CleanDirectory(Parameters.ZipRoot);
        CleanDirectory(Parameters.TestResultsRoot);

        void CleanDirectory(AbsolutePath path)
        {
            Information("Cleaning {Path}", path);
            path.CreateOrCleanDirectory();
        }
    });

    Target CompileNative => _ => _
        .DependsOn(Clean)
        .OnlyWhenStatic(() => EnvironmentInfo.IsOsx)
        .Executes(() =>
        {
            DotNetBuild(c => ApplySetting(c)
                .SetProjectFile(RootDirectory / "native" / "Avalonia.Native" / "Avalonia.Native.macOS.proj")
                .AddProperty("BuildAvaloniaNativeXcodeProject", "True"));
        });

    Target Compile => _ => _
        .DependsOn(Clean)
        .Executes(() =>
        {
            DotNetBuild(c => ApplySetting(c)
                .SetProjectFile(Parameters.MSBuildSolution)
            );
        });

    void RunCoreTest(string projectName)
    {
        RunCoreTest(projectName, (project, tfm) =>
        {
            // NOTE: Nuke DotNetTest doesn't support Microsoft.Testing.Platform yet.
            // Issue: https://github.com/nuke-build/nuke/issues/1584.
            // However, we can easily use DotNetRun instead since MTP projects are executables.
            DotNetRun(c => ApplySetting(c, project, tfm));
        });
    }

    void RunCoreTest(string projectName, Action<string, string> runTest)
    {
        Information($"Running tests from {projectName}");
        var project = RootDirectory.GlobFiles(@$"**\{projectName}.csproj").FirstOrDefault()
            ?? throw new InvalidOperationException($"Project {projectName} doesn't exist");

        // Nuke and MSBuild tools have build-in helpers to get target frameworks from the project.
        // Unfortunately, it gets broken with every second SDK update, so we had to do it manually.
        var fileXml = XDocument.Parse(File.ReadAllText(project));
        var targetFrameworks = fileXml.Descendants("TargetFrameworks")
            .FirstOrDefault()?.Value.Split(';').Select(f => f.Trim());
        if (targetFrameworks is null)
        {
            var targetFramework = fileXml.Descendants("TargetFramework").FirstOrDefault()?.Value;
            if (targetFramework is not null)
            {
                targetFrameworks = new[] { targetFramework };
            }
        }
        if (targetFrameworks is null)
        {
            throw new InvalidOperationException("No target frameworks were found in the test project");
        }

        foreach (var fw in targetFrameworks)
        {
            var tfm = fw;
            if (tfm == "$(AvsCurrentTargetFramework)")
            {
                tfm = "net10.0";
            }
            if (tfm == "$(AvsLegacyTargetFrameworks)")
            {
                tfm = "net8.0";
            }
            if (tfm == "$(AvsCurrentWindowsTargetFramework)")
            {
                tfm = "net10.0-windows";
            }
            
            if (tfm.StartsWith("net4")
                && (RuntimeInformation.IsOSPlatform(OSPlatform.Linux) || RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
                && Environment.GetEnvironmentVariable("FORCE_LINUX_TESTS") != "1")
            {
                Information($"Skipping {projectName} ({tfm}) tests on *nix - https://github.com/mono/mono/issues/13969");
                continue;
            }

            Information($"Running for {projectName} ({tfm}) ...");

            runTest(project, tfm);
        }
    }

    DotNetRunSettings ApplySetting(DotNetRunSettings settings, string project, string tfm) =>
        ApplySetting(settings)
        .SetProjectFile(project)
        .SetFramework(tfm)
        .EnableNoBuild()
        .EnableNoRestore()
        // Disable progress output (works like terminal logger which isn't so nice in CI).
        // See https://github.com/microsoft/testfx/issues/7056
        .AddApplicationArguments("--no-progress")
        .When(_ => Parameters.PublishTestResults, _ => _
            .AddApplicationArguments("--report-trx", "--results-directory", Parameters.TestResultsRoot));

    Target RunHtmlPreviewerTests => _ => _
        .OnlyWhenStatic(() => !(Parameters.SkipTests))
        .Executes(() =>
        {
            var webappTest = RootDirectory / "tests" / "Avalonia.DesignerSupport.Tests";

            DotNetMSBuild(o => o
                .SetProcessWorkingDirectory(webappTest)
                .SetTargets("BunRunTests"));
        });

    Target RunCoreLibsTests => _ => _
        .OnlyWhenStatic(() => !Parameters.SkipTests)
        .DependsOn(Compile)
        .Executes(() =>
        {
            RunCoreTest("Avalonia.Base.UnitTests");
            RunCoreTest("Avalonia.Controls.UnitTests");
            RunCoreTest("Avalonia.Markup.UnitTests");
            RunCoreTest("Avalonia.Markup.Xaml.UnitTests");
            RunCoreTest("Avalonia.Skia.UnitTests");
            RunCoreTest("Avalonia.Themes.UnitTests");
            RunCoreTest("Avalonia.Headless.NUnit.PerAssembly.UnitTests");
            RunCoreTest("Avalonia.Headless.NUnit.PerTest.UnitTests");
            RunCoreTest("Avalonia.Headless.XUnit.PerAssembly.UnitTests");
            RunCoreTest("Avalonia.Headless.XUnit.PerTest.UnitTests");

            if (Parameters.IsRunningOnWindows)
                RunCoreTest("Avalonia.UnitTests.WpfCompare");
        });

    Target RunRenderTests => _ => _
        .OnlyWhenStatic(() => !Parameters.SkipTests)
        .DependsOn(Compile)
        .Executes(() =>
        {
            RunCoreTest("Avalonia.Skia.RenderTests");
        });

    Target RunToolsTests => _ => _
        .OnlyWhenStatic(() => !Parameters.SkipTests)
        .DependsOn(Compile)
        .Executes(() =>
        {
            RunCoreTest("Avalonia.Generators.Tests");
            if (Parameters.IsRunningOnWindows)
                RunCoreTest("Avalonia.DesignerSupport.Tests");
        });

    Target RunLeakTests => _ => _
        .OnlyWhenStatic(() => !Parameters.SkipTests && Parameters.IsRunningOnWindows)
        .DependsOn(Compile)
        .Executes(() =>
        {
            RunCoreTest("Avalonia.LeakTests");
        });

    Target RunWin32IntegrationTests => _ => _
        .OnlyWhenStatic(() => !Parameters.SkipTests && Parameters.IsRunningOnWindows)
        .DependsOn(Compile)
        .Executes(() =>
        {
            RunCoreTest("Avalonia.IntegrationTests.Win32");
        });


    Target CreateIntermediateNugetPackages => _ => _
        .DependsOn(Compile)
        .After(RunTests)
        .Executes(() =>
        {
            DotNetPack(c => ApplySetting(c).SetProject(Parameters.MSBuildSolution));
        });

    Target CreateNugetPackages => _ => _
        .DependsOn(CreateIntermediateNugetPackages)
        .Executes(() =>
        {
            BuildTasksPatcher.PatchBuildTasksInPackage(Parameters.NugetIntermediateRoot / "Avalonia.Build.Tasks." +
                                                       Parameters.Version + ".nupkg",
                                                       IlRepackTool);
            var config = Numerge.MergeConfiguration.LoadFile(RootDirectory / "nukebuild" / "numerge.json");
            Parameters.NugetRoot.CreateOrCleanDirectory();
            if(!Numerge.NugetPackageMerger.Merge(Parameters.NugetIntermediateRoot, Parameters.NugetRoot, config,
                new NumergeNukeLogger()))
                throw new Exception("Package merge failed");
            RefAssemblyGenerator.GenerateRefAsmsInPackage(
                Parameters.NugetRoot / $"Avalonia.{Parameters.Version}.nupkg",
                Parameters.NugetRoot / $"Avalonia.{Parameters.Version}.snupkg");
        });

    Target PackSylinkoAvalonia => _ => _
        .Executes(() =>
        {
            var baseVersion = XDocument.Load(RootDirectory / "build" / "SharedVersion.props")
                .Descendants()
                .First(x => x.Name.LocalName == "Version")
                .Value;
            var packageVersion = GetSylinkoPackageVersion();
            var assemblyVersion = $"{baseVersion}.0";
            var outputDir = RootDirectory / "artifacts" / "sylinko-avalonia";

            Parameters.NugetIntermediateRoot.CreateOrCleanDirectory();
            outputDir.CreateOrCleanDirectory();

            DotNetBuild(c => c
                .SetProjectFile(RootDirectory / "src" / "tools" / "Avalonia.Designer.HostApp" / "Avalonia.Designer.HostApp.csproj")
                .SetConfiguration("Release")
                .SetVerbosity(DotNetVerbosity.minimal)
                .AddProperty("PackageVersion", packageVersion)
                .AddProperty("AssemblyVersion", assemblyVersion)
                .AddProperty("RepositoryUrl", "https://github.com/Sylinko/Avalonia"));

            string[] projects =
            [
                "src/Avalonia.Build.Tasks/Avalonia.Build.Tasks.csproj",
                "src/Avalonia.Base/Avalonia.Base.csproj",
                "src/Avalonia.Controls/Avalonia.Controls.csproj",
                "src/Avalonia.DesignerSupport/Avalonia.DesignerSupport.csproj",
                "src/Avalonia.OpenGL/Avalonia.OpenGL.csproj",
                "src/Avalonia.Metal/Avalonia.Metal.csproj",
                "src/Avalonia.Vulkan/Avalonia.Vulkan.csproj",
                "src/Avalonia.Dialogs/Avalonia.Dialogs.csproj",
                "src/Markup/Avalonia.Markup/Avalonia.Markup.csproj",
                "src/Markup/Avalonia.Markup.Xaml/Avalonia.Markup.Xaml.csproj",
                "src/Avalonia.MicroCom/Avalonia.MicroCom.csproj",
                "src/Avalonia.Remote.Protocol/Avalonia.Remote.Protocol.csproj",
                "src/tools/Avalonia.Generators/Avalonia.Generators.csproj",
                "src/tools/Avalonia.Analyzers.CSharp/Avalonia.Analyzers.CSharp.csproj",
                "src/tools/Avalonia.Analyzers.VisualBasic/Avalonia.Analyzers.VisualBasic.csproj",
                "src/tools/Avalonia.Analyzers.CodeFixes.CSharp/Avalonia.Analyzers.CodeFixes.CSharp.csproj",
                "packages/Avalonia/Avalonia.csproj",
            ];

            foreach (var relativeProject in projects)
            {
                DotNetPack(c => c
                    .SetProject(RootDirectory / relativeProject)
                    .SetConfiguration("Release")
                    .SetVerbosity(DotNetVerbosity.minimal)
                    .AddProperty("PackageVersion", packageVersion)
                    .AddProperty("AssemblyVersion", assemblyVersion)
                    .AddProperty("RepositoryUrl", "https://github.com/Sylinko/Avalonia"));
            }

            BuildTasksPatcher.PatchBuildTasksInPackage(
                Parameters.NugetIntermediateRoot / $"Avalonia.Build.Tasks.{packageVersion}.nupkg",
                IlRepackTool);

            var config = Numerge.MergeConfiguration.LoadFile(RootDirectory / "nukebuild" / "numerge.json");
            config.Packages.RemoveAll(p => !string.Equals(p.Id, "Avalonia", StringComparison.Ordinal));
            if (!Numerge.NugetPackageMerger.Merge(
                Parameters.NugetIntermediateRoot,
                outputDir,
                config,
                new NumergeNukeLogger()))
            {
                throw new Exception("Sylinko Avalonia package merge failed");
            }

            RefAssemblyGenerator.GenerateRefAsmsInPackage(
                outputDir / $"Avalonia.{packageVersion}.nupkg",
                outputDir / $"Avalonia.{packageVersion}.snupkg");

            if (!string.Equals(packageVersion, baseVersion, StringComparison.Ordinal))
            {
                PinRemoteProtocolDependencyVersion(outputDir / $"Avalonia.{packageVersion}.nupkg", packageVersion, baseVersion);
                PinRemoteProtocolDependencyVersion(outputDir / $"Avalonia.{packageVersion}.snupkg", packageVersion, baseVersion);
            }

            foreach (var extraPackage in outputDir.GlobFiles("Avalonia.Remote.Protocol.*"))
            {
                extraPackage.DeleteFile();
            }
        });

    string GetSylinkoPackageVersion()
    {
        var version = XDocument.Load(RootDirectory / "build" / "SylinkoRelease.props")
            .Descendants().First(x => x.Name.LocalName == "SylinkoPackageVersion").Value;
        if (!string.IsNullOrEmpty(ForceNugetVersion) && ForceNugetVersion != version)
            throw new InvalidOperationException("Select the release version in build/SylinkoRelease.props.");
        return version;
    }

    Target PackSylinkoWin32 => _ => _
        .Executes(() =>
        {
            var packageVersion = GetSylinkoPackageVersion();
            var baseVersion = XDocument.Load(RootDirectory / "build" / "SharedVersion.props")
                .Descendants().First(x => x.Name.LocalName == "Version").Value;
            var outputDir = RootDirectory / "artifacts" / "sylinko-win32";
            Parameters.NugetIntermediateRoot.CreateOrCleanDirectory();
            outputDir.CreateOrCleanDirectory();

            foreach (var project in new[] { "Avalonia.Win32.Automation", "Avalonia.Win32" })
            {
                DotNetPack(c => c
                    .SetProject(RootDirectory / "src" / "Windows" / project / $"{project}.csproj")
                    .SetConfiguration("Release")
                    .AddProperty("PackageVersion", packageVersion)
                    .AddProperty("AssemblyVersion", $"{baseVersion}.0")
                    .AddProperty("RepositoryUrl", "https://github.com/Sylinko/Avalonia"));
            }

            var config = Numerge.MergeConfiguration.LoadFile(RootDirectory / "nukebuild" / "numerge.json");
            config.Packages.RemoveAll(p => p.Id != "Avalonia.Win32");
            if (!Numerge.NugetPackageMerger.Merge(Parameters.NugetIntermediateRoot, outputDir,
                    config, new NumergeNukeLogger()))
                throw new InvalidOperationException("Sylinko Win32 package merge failed.");

            RefAssemblyGenerator.GenerateRefAsmsInPackage(
                outputDir / $"Avalonia.Win32.{packageVersion}.nupkg",
                outputDir / $"Avalonia.Win32.{packageVersion}.snupkg");
        });

    static void PinRemoteProtocolDependencyVersion(AbsolutePath packagePath, string fromVersion, string toVersion)
    {
        using var archive = ZipFile.Open(packagePath, ZipArchiveMode.Update);
        var entry = archive.GetEntry("Avalonia.nuspec")
            ?? throw new InvalidOperationException($"Avalonia.nuspec missing from package '{packagePath}'.");

        XDocument document;
        using (var readStream = entry.Open())
        {
            document = XDocument.Load(readStream);
        }

        var ns = document.Root?.Name.Namespace ?? XNamespace.None;
        var updated = false;
        foreach (var dependency in document.Descendants(ns + "dependency"))
        {
            var idAttribute = dependency.Attribute("id");
            var versionAttribute = dependency.Attribute("version");
            if (idAttribute is not null &&
                versionAttribute is not null &&
                string.Equals(idAttribute.Value, "Avalonia.Remote.Protocol", StringComparison.Ordinal) &&
                string.Equals(versionAttribute.Value, fromVersion, StringComparison.Ordinal))
            {
                versionAttribute.Value = toVersion;
                updated = true;
            }
        }

        if (!updated)
        {
            return;
        }

        using var writeStream = entry.Open();
        writeStream.SetLength(0);
        document.Save(writeStream);
    }

    Target EmbedSbom => _ => _
        .DependsOn(CreateNugetPackages)
        .Executes(() =>
        {
            SbomGenerator.Generate(
                CycloneDxTool,
                RootDirectory,
                Parameters.NugetRoot,
                Parameters.NugetIntermediateRoot,
                RootDirectory / "nukebuild" / "numerge.json",
                Parameters.SbomRoot,
                Parameters.Version);
        });

    Target DownloadApiBaselinePackages => _ => _
        .DependsOn(CreateNugetPackages)
        .Executes(async () =>
        {
            var apiDiffPath = Parameters.ArtifactsDir / "api-diff";
            apiDiffPath.DeleteDirectory();

            GlobalDiff = await ApiDiffHelper.DownloadAndExtractPackagesAsync(
                Directory.EnumerateFiles(Parameters.NugetRoot, "*.nupkg").Select(path => (AbsolutePath)path),
                NuGetVersion.Parse(Parameters.Version),
                Parameters.IsReleaseBranch,
                apiDiffPath / "assemblies",
                Parameters.ForceApiValidationBaseline is { } forcedBaseline ? NuGetVersion.Parse(forcedBaseline) : null);
        });

    Target ValidateApiDiff => _ => _
        .DependsOn(DownloadApiBaselinePackages)
        .Executes(() =>
        {
            var globalDiff = GlobalDiff!;

            Parallel.ForEach(
                globalDiff.Packages,
                packageDiff => ApiDiffHelper.ValidatePackage(
                    ApiCompatTool,
                    packageDiff,
                    Parameters.ArtifactsDir / "api-diff" / "assemblies",
                    Parameters.ApiValidationSuppressionFiles,
                    Parameters.UpdateApiValidationSuppression));
        });
    
    Target OutputApiDiff => _ => _
        .DependsOn(DownloadApiBaselinePackages)
        .Executes(() =>
        {
            var globalDiff = GlobalDiff!;
            var outputFolderPath = Parameters.ArtifactsDir / "api-diff" / "markdown";
            var baselineDisplay = globalDiff.BaselineVersion.ToString();
            var currentDisplay = globalDiff.CurrentVersion.ToString();

            Parallel.ForEach(
                globalDiff.Packages,
                packageDiff => ApiDiffHelper.GenerateMarkdownDiff(
                    ApiDiffTool,
                    packageDiff,
                    outputFolderPath,
                    baselineDisplay,
                    currentDisplay));

            ApiDiffHelper.MergePackageMarkdownDiffFiles(outputFolderPath, baselineDisplay, currentDisplay);
        });

    Target RunTests => _ => _
        .DependsOn(RunCoreLibsTests)
        .DependsOn(RunWin32IntegrationTests)
        .DependsOn(RunRenderTests)
        .DependsOn(RunToolsTests)
        .DependsOn(RunHtmlPreviewerTests)
        .DependsOn(RunLeakTests);

    Target Package => _ => _
        .DependsOn(RunTests)
        .DependsOn(CreateNugetPackages)
        .DependsOn(ValidateApiDiff);

    Target CiLinux => _ => _
        .DependsOn(RunTests);

    Target CiMacOS => _ => _
        .DependsOn(Package)
        .DependsOn(EmbedSbom);

    Target CiWindows => _ => _
        .DependsOn(Package)
        .DependsOn(VerifyXamlCompilation)
        .DependsOn(EmbedSbom);

    Target BuildToNuGetCache => _ => _
        .DependsOn(CreateNugetPackages)
        .Executes(() =>
        {
            if (!Parameters.IsPackingToLocalCache)
                throw new InvalidOperationException();

            var globalPackagesFolder = SettingsUtility.GetGlobalPackagesFolder(
                Settings.LoadDefaultSettings(RootDirectory));
            
            foreach (var path in Parameters.NugetRoot.GlobFiles("*.nupkg"))
            {
                var packageId = SbomGenerator.ReadPackageId(path);

                using var f = File.Open(path.ToString(), FileMode.Open, FileAccess.Read);
                using var zip = new ZipArchive(f, ZipArchiveMode.Read);

                var packagePath = Path.Combine(
                    globalPackagesFolder,
                    packageId.ToLowerInvariant(),
                    BuildParameters.LocalBuildVersion);

                if (Directory.Exists(packagePath))
                    Directory.Delete(packagePath, true);
                Directory.CreateDirectory(packagePath);
                zip.ExtractToDirectory(packagePath);
                File.WriteAllText(Path.Combine(packagePath, ".nupkg.metadata"), @"{
  ""version"": 2,
  ""contentHash"": ""e900dFK7jHJ2WcprLcgJYQoOMc6ejRTwAAMi0VGOFbSczcF98ZDaqwoQIiyqpAwnja59FSbV+GUUXfc3vaQ2Jg=="",
  ""source"": ""https://api.nuget.org/v3/index.json""
}");
            }
        });

    Target GenerateUnicodeData => _ => _.Executes(() =>
    {
        var project = RootDirectory / "src" / "tools" / "Avalonia.UnicodeTrieGenerator"
                      / "Avalonia.UnicodeTrieGenerator.csproj";
        var output = RootDirectory / "src" / "Avalonia.Base" / "Media" / "TextFormatting" / "Unicode";
        var cache = RootDirectory / "artifacts" / "ucd-cache";

        DotNetRun(c => ApplySettingCore(c).Run
            .SetProjectFile(project)
            .AddApplicationArguments("--output", output, "--cache", cache));
    });

    Target VerifyXamlCompilation => _ => _
        .DependsOn(CreateNugetPackages)
        .Executes(() =>
        {
            var buildTestsDirectory = RootDirectory / "tests" / "BuildTests";
            var artifactsDirectory = buildTestsDirectory / "artifacts";
            var nugetCacheDirectory = artifactsDirectory / "nuget-cache";

            artifactsDirectory.DeleteDirectory();
            BuildTestsAndVerify("Debug");
            BuildTestsAndVerify("Release");

            void BuildTestsAndVerify(string configuration)
            {
                var configName = configuration.ToLowerInvariant();

                DotNetBuild(settings => settings
                    .SetConfiguration(configuration)
                    .SetProperty("AvaloniaVersion", Parameters.Version)
                    .SetProperty("NuGetPackageRoot", nugetCacheDirectory)
                    .SetPackageDirectory(nugetCacheDirectory)
                    .SetProjectFile(buildTestsDirectory / "BuildTests.slnx")
                    .SetProcessAdditionalArguments("--nodeReuse:false"));

                // Standard compilation - should have compiled XAML
                VerifyBuildTestAssembly("bin", "BuildTests");
                VerifyBuildTestAssembly("bin", "BuildTests.Android");
                VerifyBuildTestAssembly("bin", "BuildTests.Browser");
                VerifyBuildTestAssembly("bin", "BuildTests.Desktop");
                VerifyBuildTestAssembly("bin", "BuildTests.FSharp");
                VerifyBuildTestAssembly("bin", "BuildTests.iOS");
                VerifyBuildTestAssembly("bin", "BuildTests.WpfHybrid");

                // Publish previously built project without rebuilding - should have compiled XAML
                PublishBuildTestProject("BuildTests.Desktop", noBuild: true);
                VerifyBuildTestAssembly("publish", "BuildTests.Desktop");

                // Publish NativeAOT build, then run it - should not crash and have the expected output
                PublishBuildTestProject("BuildTests.NativeAot");
                var exeExtension = OperatingSystem.IsWindows() ? ".exe" : null;
                XamlCompilationVerifier.VerifyNativeAot(
                    GetBuildTestOutputPath("publish", "BuildTests.NativeAot", exeExtension));

                void PublishBuildTestProject(string projectName, bool? noBuild = null)
                    => DotNetPublish(settings => settings
                        .SetConfiguration(configuration)
                        .SetProperty("AvaloniaVersion", Parameters.Version)
                        .SetProperty("NuGetPackageRoot", nugetCacheDirectory)
                        .SetPackageDirectory(nugetCacheDirectory)
                        .SetNoBuild(noBuild)
                        .SetProject(buildTestsDirectory / projectName / (projectName + ".csproj"))
                        .SetProcessAdditionalArguments("--nodeReuse:false"));

                void VerifyBuildTestAssembly(string folder, string projectName)
                    => XamlCompilationVerifier.VerifyAssemblyCompiledXaml(
                        GetBuildTestOutputPath(folder, projectName, ".dll"));

                AbsolutePath GetBuildTestOutputPath(string folder, string projectName, string extension)
                    => artifactsDirectory / folder / projectName / configName / (projectName + extension);
            }
        });

    public static int Main() =>
        RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? Execute<Build>(x => x.Package)
            : Execute<Build>(x => x.RunTests);

}

public static class ToolSettingsExtensions
{
    public static T Apply<T>(this T settings, Configure<T> configurator)
    {
        return configurator != null ? configurator(settings) : settings;
    }
}
