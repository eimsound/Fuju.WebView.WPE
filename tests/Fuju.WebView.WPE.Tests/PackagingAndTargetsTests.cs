using System.Diagnostics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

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

    private static (int ExitCode, string StdOut, string StdErr) RunDotnet(string workingDir, params string[] args)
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
        string stdout = process.StandardOutput.ReadToEnd();
        string stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, stdout, stderr);
    }

    [TestMethod]
    public void VersionsEnvMatchesThirdPartyNoticesAndMsBuildProperties()
    {
        string root = FindRepoRoot();
        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string line in File.ReadAllLines(Path.Combine(root, "wpe", "versions.env")))
        {
            string trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
                continue;
            int eq = trimmed.IndexOf('=');
            if (eq > 0)
                env[trimmed[..eq]] = trimmed[(eq + 1)..];
        }

        string version = env["WPE_VERSION"];
        string sha256 = env["WPE_SHA256"];
        string notices = File.ReadAllText(Path.Combine(root, "THIRD-PARTY-NOTICES"));
        Assert.Contains($"WPE WebKit {version}", notices);
        Assert.Contains($"Source: https://wpewebkit.org/releases/wpewebkit-{version}.tar.xz", notices);
        Assert.Contains($"SHA-256 {sha256}", notices);

        string csproj = Path.Combine("src", "Fuju.WebView.WPE", "Fuju.WebView.WPE.csproj");
        (int code, string out1, string err1) = RunDotnet(root, "msbuild", csproj,
            "-getProperty:FujuWpeVersion", "-getProperty:VersionPrefix", "-getProperty:VersionSuffix");
        Assert.AreEqual(0, code, err1);
        Assert.Contains($"\"FujuWpeVersion\": \"{version}\"", out1);
        Assert.Contains($"\"VersionPrefix\": \"{version}\"", out1);
        Assert.Contains("\"VersionSuffix\": \"dev\"", out1);

        (int code2, string out2, string err2) = RunDotnet(root, "msbuild", csproj,
            "-p:FujuRevision=2", "-p:FujuRelease=true",
            "-getProperty:VersionPrefix", "-getProperty:VersionSuffix");
        Assert.AreEqual(0, code2, err2);
        Assert.Contains($"\"VersionPrefix\": \"{version}.2\"", out2);
        Assert.Contains("\"VersionSuffix\": \"\"", out2);
    }

    [TestMethod]
    public void TargetsCopyMatchingRuntimeExcludeManifestAndSkipMissingOrUnmatchedRid()
    {
        string root = FindRepoRoot();
        string targetsPath = Path.Combine(root, "src", "Fuju.WebView.WPE", "build", "Fuju.WebView.WPE.targets");
        string temp = Path.Combine(Path.GetTempPath(), "fuju-wpe-targets-" + Guid.NewGuid().ToString("N"));
        try
        {
            string runtimesDir = Path.Combine(temp, "runtimes") + Path.DirectorySeparatorChar;
            string linuxX64 = Path.Combine(runtimesDir, "linux-x64");
            Directory.CreateDirectory(Path.Combine(linuxX64, "lib"));
            Directory.CreateDirectory(Path.Combine(linuxX64, "libexec", "wpe-webkit-2.0"));
            Directory.CreateDirectory(Path.Combine(linuxX64, "share", "wpe-webkit-2.0"));

            File.WriteAllText(Path.Combine(linuxX64, "lib", "libWPEWebKit-2.0.so.1"), "so");
            string helper = Path.Combine(linuxX64, "libexec", "wpe-webkit-2.0", "WPENetworkProcess");
            File.WriteAllText(helper, "#!/bin/sh\n");
            File.WriteAllText(Path.Combine(linuxX64, "share", "wpe-webkit-2.0", "inspector.gresource"), "res");
            File.WriteAllText(Path.Combine(linuxX64, "manifest.txt"), "manifest");

            string consumerDir = Path.Combine(temp, "consumer");
            Directory.CreateDirectory(consumerDir);
            File.WriteAllText(Path.Combine(consumerDir, "Class1.cs"), "public static class Class1 { }\n");
            string consumerProj = Path.Combine(consumerDir, "Consumer.csproj");
            File.WriteAllText(consumerProj,
                $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net11.0</TargetFramework>
                    <UseAppHost>false</UseAppHost>
                    <EnableDefaultItems>true</EnableDefaultItems>
                  </PropertyGroup>
                  <Import Project="{targetsPath}" />
                </Project>
                """);

            // 1. Matching RID copies wpe runtime files and skips manifest.txt.
            string outMatch = Path.Combine(temp, "out-match") + Path.DirectorySeparatorChar;
            (int c1, string s1, string e1) = RunDotnet(consumerDir, "build", consumerProj,
                "-p:RuntimeIdentifier=linux-x64",
                $"-p:FujuWpeRuntimes={runtimesDir}",
                $"-p:OutputPath={outMatch}");
            Assert.AreEqual(0, c1, s1 + "\n" + e1);
            Assert.IsTrue(File.Exists(Path.Combine(outMatch, "wpe", "lib", "libWPEWebKit-2.0.so.1")));
            string copiedHelper = Path.Combine(outMatch, "wpe", "libexec", "wpe-webkit-2.0", "WPENetworkProcess");
            Assert.IsTrue(File.Exists(copiedHelper));
            Assert.IsTrue(File.Exists(Path.Combine(outMatch, "wpe", "share", "wpe-webkit-2.0", "inspector.gresource")));
            Assert.IsFalse(File.Exists(Path.Combine(outMatch, "wpe", "manifest.txt")), "manifest.txt must be excluded");
            if (!OperatingSystem.IsWindows())
            {
                UnixFileMode mode = File.GetUnixFileMode(copiedHelper);
                Assert.AreNotEqual((UnixFileMode)0, mode & UnixFileMode.UserExecute, "helper process must have executable bit");
            }

            // 2. Unmatched RID (win-x64) copies nothing and succeeds cleanly.
            string outWin = Path.Combine(temp, "out-win") + Path.DirectorySeparatorChar;
            (int c2, string s2, string e2) = RunDotnet(consumerDir, "build", consumerProj,
                "-p:RuntimeIdentifier=win-x64",
                $"-p:FujuWpeRuntimes={runtimesDir}",
                $"-p:OutputPath={outWin}");
            Assert.AreEqual(0, c2, s2 + "\n" + e2);
            Assert.IsFalse(Directory.Exists(Path.Combine(outWin, "wpe")));

            // 3. Missing runtime directory for another Linux RID (linux-arm64) copies nothing and succeeds cleanly.
            string outMissing = Path.Combine(temp, "out-missing") + Path.DirectorySeparatorChar;
            (int c3, string s3, string e3) = RunDotnet(consumerDir, "build", consumerProj,
                "-p:RuntimeIdentifier=linux-arm64",
                $"-p:FujuWpeRuntimes={runtimesDir}",
                $"-p:OutputPath={outMissing}");
            Assert.AreEqual(0, c3, s3 + "\n" + e3);
            Assert.IsFalse(Directory.Exists(Path.Combine(outMissing, "wpe")));
        }
        finally
        {
            if (Directory.Exists(temp))
                Directory.Delete(temp, recursive: true);
        }
    }
}
