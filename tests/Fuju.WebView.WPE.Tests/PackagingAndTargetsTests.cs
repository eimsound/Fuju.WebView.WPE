using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;

[assembly: Parallelize(Workers = 2, Scope = ExecutionScope.MethodLevel)]

namespace Fuju.WebView.WPE.Tests;

[TestClass]
public sealed class PackagingAndTargetsTests
{
    private static string FindRepoRoot()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "wpe", "versions.env")))
                return dir.FullName;
        }

        throw new DirectoryNotFoundException("Could not locate Fuju.WebView.WPE repository root from BaseDirectory.");
    }

    private static async Task<string> RunDotnet(string workingDir, params string[] args)
    {
        var psi = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = workingDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (string arg in args)
            psi.ArgumentList.Add(arg);

        using Process process = Process.Start(psi)!;
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        string stdout = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.AreEqual(0, process.ExitCode, stdout + "\n" + await stderr);
        return stdout.Trim();
    }

    [TestMethod]
    public async Task PackageVersionFollowsThePinnedReleaseAndRevision()
    {
        string root = FindRepoRoot();
        const string prefix = "WPE_VERSION=";
        string version = File.ReadLines(Path.Combine(root, "wpe", "versions.env"))
            .Single(line => line.StartsWith(prefix, StringComparison.Ordinal))[prefix.Length..];
        string project = Path.Combine("src", "Fuju.WebView.WPE", "Fuju.WebView.WPE.csproj");

        Assert.AreEqual($"{version}-dev", await RunDotnet(root, "msbuild", project, "-getProperty:PackageVersion"));
        Assert.AreEqual($"{version}.2", await RunDotnet(root, "msbuild", project, "-getProperty:PackageVersion",
            "-p:FujuRevision=2", "-p:FujuRelease=true"));
    }

    private static readonly string s_library = Path.Combine("lib", "libWPEWebKit-2.0.so.1");
    private static readonly string s_helper = Path.Combine("libexec", "wpe-webkit-2.0", "WPENetworkProcess");
    private static readonly string s_resource = Path.Combine("share", "wpe-webkit-2.0", "inspector.gresource");

    // A runtime whose files hold their own names.
    private static void WriteRuntime(string runtime)
    {
        foreach (string file in new[] { s_library, s_helper, s_resource, "manifest.txt" })
        {
            string path = Path.Combine(runtime, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, file);
        }
    }

    private static string WriteConsumer(string temp, string targets, string properties = "")
    {
        string consumer = Directory.CreateDirectory(Path.Combine(temp, "consumer")).FullName;
        File.WriteAllText(Path.Combine(consumer, "Consumer.csproj"),
            $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net11.0</TargetFramework>
                <EnableDefaultItems>false</EnableDefaultItems>
                {properties}
              </PropertyGroup>
              <Import Project="{targets}" />
            </Project>
            """);
        return consumer;
    }

    // The build and publish outputs hold the runtime, with the licences of what is in it.
    private static async Task PublishAndCheckAsync(string temp, string consumer)
    {
        string notices = File.ReadAllText(Path.Combine(FindRepoRoot(), "THIRD-PARTY-NOTICES"));
        string output = Path.Combine(temp, "out");
        string publish = Path.Combine(temp, "publish");
        await RunDotnet(consumer, "publish", "-p:RuntimeIdentifier=linux-x64",
            $"-p:OutputPath={output}", $"-p:PublishDir={publish}");
        foreach (string dir in new[] { output, publish })
        {
            string wpe = Path.Combine(dir, "wpe");
            foreach (string file in new[] { s_library, s_helper, s_resource })
                Assert.AreEqual(file, File.ReadAllText(Path.Combine(wpe, file)));
            Assert.AreEqual(notices, File.ReadAllText(Path.Combine(wpe, "THIRD-PARTY-NOTICES")));
            Assert.IsFalse(File.Exists(Path.Combine(wpe, "manifest.txt")));
            if (!OperatingSystem.IsWindows())
                Assert.IsTrue(File.GetUnixFileMode(Path.Combine(wpe, s_helper)).HasFlag(UnixFileMode.UserExecute));
        }
    }

    [TestMethod]
    public async Task ThePackageBringsTheRuntimeAndItsLicencesIntoTheApplication()
    {
        string temp = Directory.CreateTempSubdirectory("fuju-wpe-").FullName;
        try
        {
            string runtimes = Path.Combine(temp, "runtimes") + Path.DirectorySeparatorChar;
            WriteRuntime(Path.Combine(runtimes, "linux-x64"));
            await RunDotnet(FindRepoRoot(), "pack", Path.Combine("src", "Fuju.WebView.WPE", "Fuju.WebView.WPE.csproj"),
                $"-p:_FujuWpeOut={runtimes}", $"-p:ArtifactsPath={Path.Combine(temp, "artifacts")}",
                $"-p:PackageOutputPath={temp}");
            string package = Path.Combine(temp, "package");
            ZipFile.ExtractToDirectory(Directory.GetFiles(temp, "*.nupkg").Single(), package);

            await PublishAndCheckAsync(temp, WriteConsumer(temp,
                Path.Combine(package, "buildTransitive", "Fuju.WebView.WPE.targets")));
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }

    [TestMethod]
    public async Task OnlyTheMatchingRuntimeIsCopiedToBuildAndPublishOutputs()
    {
        string targets = Path.Combine(FindRepoRoot(), "src", "Fuju.WebView.WPE", "build", "Fuju.WebView.WPE.targets");
        string temp = Directory.CreateTempSubdirectory("fuju-wpe-").FullName;
        try
        {
            string runtimes = Path.Combine(temp, "runtimes") + Path.DirectorySeparatorChar;
            WriteRuntime(Path.Combine(runtimes, "linux-x64"));

            // An incomplete runtime must not contribute even the files that exist.
            string partial = Directory.CreateDirectory(Path.Combine(runtimes, "linux-arm64")).FullName;
            File.WriteAllText(Path.Combine(partial, "incomplete"), "");

            string consumer = WriteConsumer(temp, targets, $"<FujuWpeRuntimes>{runtimes}</FujuWpeRuntimes>");
            await PublishAndCheckAsync(temp, consumer);

            // Neither hook may try to chmod a missing helper. Run them without compiling the consumer again.
            await Task.WhenAll(CheckAbsentAsync("win-x64"), CheckAbsentAsync("linux-arm64"));

            async Task CheckAbsentAsync(string rid)
            {
                using var items = JsonDocument.Parse(await RunDotnet(consumer, "msbuild",
                    $"-p:RuntimeIdentifier={rid}", "-target:_FujuWpeMarkOutputExecutable,_FujuWpeMarkPublishExecutable",
                    "-getItem:None"));
                Assert.AreEqual(0, items.RootElement.GetProperty("Items").GetProperty("None").GetArrayLength(), rid);
            }
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }
}
