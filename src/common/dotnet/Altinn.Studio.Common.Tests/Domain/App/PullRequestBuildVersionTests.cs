using System;
using System.Diagnostics;
using System.IO;
using Altinn.Studio.Common.Domain.App;
using NuGet.Versioning;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

// Altinn.Studio.Common has an Assert of its own, which the enclosing namespace would find first.
using Assert = Xunit.Assert;

// The version of the experimental packages built from a pull request, which an app references to try the pull request
// in a real environment. The script that names it is the one the workflows run.
public sealed class PullRequestBuildVersionTests
{
    private static readonly string _script = Path.Combine(
        AppContext.BaseDirectory,
        "Scripts",
        "app-pull-request-version.mjs"
    );

    [Theory]
    [InlineData("9.0.0-preview.17", "9.0.1")]
    [InlineData("9.0.0-rc.1", "9.0.1")]
    [InlineData("9.0.0", "9.0.1")]
    [InlineData("9.4.2", "9.4.3")]
    public void PullRequestBuild_GetsTheRuntimeVersionOfItsLibraries(string lastRelease, string core)
    {
        string repository = Directory.CreateTempSubdirectory("pull-request-version-").FullName;
        try
        {
            Run(repository, "git", "init", "--quiet");
            Commit(repository);
            Run(repository, "git", "tag", "app/v" + lastRelease);
            Commit(repository);
            string commit = Run(repository, "git", "rev-parse", "HEAD");

            string version = Run(repository, "node", _script, "--pull-request", "22471", "--commit", commit);

            var release = Assert.IsType<AcceptedRelease.OnRuntimeVersion>(
                Assert.IsType<ReleaseDecision.Accepted>(AcceptAppReferencing(version)).Release
            );
            Assert.Equal(9, release.RuntimeVersion.Number);
            Assert.True(NuGetVersion.TryParseStrict(version, out _), $"NuGet does not read {version}.");
            Assert.Equal($"{core}-pr.22471.g{commit[..8]}", version);
        }
        finally
        {
            Directory.Delete(repository, recursive: true);
        }
    }

    // An app that swaps the libraries for the experimental packages of a pull request build.
    private static ReleaseDecision AcceptAppReferencing(string version) =>
        TestAppSource
            .Describe(
                (
                    "App/App.csproj",
                    $"""
                    <Project>
                      <ItemGroup>
                        <PackageReference Include="Altinn.App.Api.Experimental" Version="{version}" />
                        <PackageReference Include="Altinn.App.Core.Experimental" Version="{version}" />
                      </ItemGroup>
                    </Project>
                    """
                )
            )
            .AcceptRelease(TestContract.Value);

    private static void Commit(string repository) =>
        Run(
            repository,
            "git",
            "-c",
            "user.name=test",
            "-c",
            "user.email=test@example.com",
            "-c",
            "commit.gpgsign=false",
            "commit",
            "--quiet",
            "--allow-empty",
            "--message",
            "commit"
        );

    private static string Run(string directory, string command, params string[] arguments)
    {
        var start = new ProcessStartInfo(command)
        {
            WorkingDirectory = directory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using Process process =
            Process.Start(start) ?? throw new InvalidOperationException($"{command} did not start.");
        string output = process.StandardOutput.ReadToEnd();
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode == 0
            ? output.Trim()
            : throw new InvalidOperationException($"{command} exited with {process.ExitCode}: {error}");
    }
}
