using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;

namespace Altinn.Studio.Common.AppTesting;

/// <summary>
/// An immutable set of repository files. A test can feed the same bytes to a reader, a compiler or a temporary
/// checkout. Each consumer supplies its own adapter so a fixture needs no particular compiler or domain assembly.
/// </summary>
public sealed class TestApp
{
    /// <summary>The application metadata path relative to the repository root.</summary>
    public const string MetadataPath = "App/config/applicationmetadata.json";

    private static readonly UTF8Encoding _utf8 = new(false, true);
    private readonly ImmutableSortedDictionary<string, byte[]> _files;

    private TestApp(ImmutableSortedDictionary<string, byte[]> files) => _files = files;

    /// <summary>The case-sensitive paths in ordinal order, with forward slashes.</summary>
    public IEnumerable<string> Paths => _files.Keys;

    /// <summary>A starting point for tests that need only a few files or an incomplete app.</summary>
    public static TestApp Empty() => new(ImmutableSortedDictionary.Create<string, byte[]>(StringComparer.Ordinal));

    /// <summary>A v8 project with a minimal entry point and Dockerfile for tests of repository structure.</summary>
    public static TestApp MinimalV8() =>
        Empty()
            .WithFile(
                "App/App.csproj",
                """
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <ItemGroup><PackageReference Include="Altinn.App.Api" Version="8.8.0"/></ItemGroup>
                </Project>
                """
            )
            .WithFile("App/Program.cs", "internal static class Program { public static void Main() { } }")
            .WithFile("Dockerfile", "FROM mcr.microsoft.com/dotnet/sdk:10.0-alpine AS build\n");

    /// <summary>
    /// Instantiates the metadata and policy of the template files supplied by the test. All other files retain
    /// their exact bytes. The test chooses which revision of the template to supply.
    /// </summary>
    public static TestApp FromTemplate(IReadOnlyDictionary<string, byte[]> files, string organization, string appName)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentException.ThrowIfNullOrWhiteSpace(organization);
        ArgumentException.ThrowIfNullOrWhiteSpace(appName);
        var app = Empty();
        foreach (var (path, content) in files)
        {
            if (path is MetadataPath or "App/config/authorization/policy.xml")
            {
                var text = _utf8
                    .GetString(content)
                    .Replace("[ORG]", organization, StringComparison.Ordinal)
                    .Replace("[APP]", appName, StringComparison.Ordinal);
                app = app.WithFile(path, text);
            }
            else
            {
                app = app.WithFile(path, content);
            }
        }

        return app;
    }

    /// <summary>Returns an app with the given UTF-8 text at the repository path.</summary>
    public TestApp WithFile(string path, string text) => WithContent(path, _utf8.GetBytes(text));

    /// <summary>Returns an app with a copy of the given bytes, including malformed input.</summary>
    public TestApp WithFile(string path, ReadOnlySpan<byte> bytes) => WithContent(path, bytes.ToArray());

    /// <summary>Returns an app without the given file.</summary>
    public TestApp WithoutFile(string path) => new(_files.Remove(path));

    /// <summary>Reads the file as UTF-8, retaining any leading byte order mark.</summary>
    public string ReadText(string path) => _utf8.GetString(_files[path]);

    /// <summary>Returns a private copy so a consumer cannot change a shared fixture.</summary>
    public byte[] ReadBytes(string path) => (byte[])_files[path].Clone();

    private TestApp WithContent(string path, byte[] content)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (path.AsSpan().ContainsAny('\\', ':', '\0') || path.Split('/').Any(part => part is "" or "." or ".."))
            throw new ArgumentException("Expected a path relative to the repository root.", nameof(path));

        return new TestApp(_files.SetItem(path, content));
    }
}
