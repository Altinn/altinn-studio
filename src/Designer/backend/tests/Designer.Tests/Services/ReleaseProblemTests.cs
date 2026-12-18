using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.Common.Serialization;
using Altinn.Studio.Designer.Services.Models;
using Xunit;

namespace Designer.Tests.Services;

public class ReleaseProblemTests
{
    // The frontend words each kind of problem with api_errors.problems.{kind}, in Norwegian bokmål.
    [Fact]
    public void EveryKind_HasATextInTheFrontend()
    {
        IReadOnlyDictionary<string, string> texts = Texts("nb.json");
        string[] kinds =
        [
            .. typeof(AppSpecProblem).GetNestedTypes().Select(t => t.Name),
            .. ReleaseRefusalKinds().Select(t => t.Name),
            .. typeof(DockerfileRefusal).GetNestedTypes().Select(t => t.Name),
            nameof(ReleaseProblem.FileTooLarge),
            nameof(ReleaseProblem.NotAFile),
            nameof(ReleaseProblem.TooManyFiles),
            nameof(ReleaseProblem.TooManyFilesInRepository),
            nameof(ReleaseProblem.RepositoryTooLarge),
            nameof(ReleaseProblem.ExportAttribute),
            nameof(ReleaseProblem.LibrarySource),
        ];

        Assert.Equal(kinds.Length, kinds.Distinct(StringComparer.Ordinal).Count());
        Assert.All(kinds, kind => Assert.Contains($"api_errors.problems.{kind}", texts.Keys));
    }

    // The frontend fills a text from the problem's values, and shows a placeholder the values lack as it is.
    [Fact]
    public void EveryKind_GivesTheValuesItsTextNames()
    {
        IReadOnlyDictionary<string, string> texts = Texts("nb.json");

        Assert.All(
            Problems(),
            problem =>
            {
                string key = $"api_errors.problems.{problem.Kind}";
                foreach (
                    string text in texts
                        .Where(t => t.Key == key || t.Key.StartsWith($"{key}_", StringComparison.Ordinal))
                        .Select(t => t.Value)
                )
                {
                    Assert.Subset(problem.Values.Keys.ToHashSet(), Placeholders(text).ToHashSet());
                }
            }
        );
    }

    // A file that is not YAML has a text for each reason the parser can give. Without one, the frontend shows the
    // text of the kind, which says only that the file is not YAML.
    [Fact]
    public void EveryReasonAFileIsNotYaml_HasATextInTheFrontend()
    {
        IReadOnlyDictionary<string, string> texts = Texts("nb.json");
        // None is no reason, Syntax has the text of the kind, and the parser gives the last two as other problems.
        NanoReadErrorKind[] withoutText =
        [
            NanoReadErrorKind.None,
            NanoReadErrorKind.Syntax,
            NanoReadErrorKind.DepthExceeded,
            NanoReadErrorKind.DuplicateKey,
        ];

        Assert.All(
            Enum.GetValues<NanoReadErrorKind>().Except(withoutText),
            reason => Assert.Contains($"api_errors.problems.NotYaml_{reason}", texts.Keys)
        );
    }

    private static IEnumerable<ReleaseProblem> Problems()
    {
        ReleaseProblem[] own =
        [
            ReleaseProblem.FileTooLarge("deployment/app.yaml", 4),
            ReleaseProblem.NotAFile("deployment/app.yaml"),
            ReleaseProblem.TooManyFiles(200),
            ReleaseProblem.TooManyFilesInRepository(50_000),
            ReleaseProblem.RepositoryTooLarge(1024),
            ReleaseProblem.ExportAttribute(".gitattributes", "export-ignore"),
            ReleaseProblem.LibrarySource(["../Altinn.App.Api/Altinn.App.Api.csproj"]),
        ];

        // The domain model makes these problems itself, so the test makes one of each kind as the model would.
        IEnumerable<ReleaseProblem> spec = typeof(AppSpecProblem)
            .GetNestedTypes()
            .Select(type =>
            {
                // A record also has a constructor that copies one.
                ConstructorInfo constructor = type.GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance)
                    .Single(c => c.GetParameters() is not [{ } only] || only.ParameterType != type);
                object[] values = [.. constructor.GetParameters().Select(p => Value(p.ParameterType))];
                return ReleaseProblem.Of((AppSpecProblem)constructor.Invoke(values));
            });

        Assert.True(
            FormsAppLibrary.TryParse(new PackageReference("Altinn.App.Api", "8.0.0"), out FormsAppLibrary library)
        );
        Assert.True(RuntimeVersion.TryParse("9", out RuntimeVersion version));
        Assert.True(AppFrontendVersion.TryParse("4", out AppFrontendVersion frontend));
        RuntimeVersionRefusal[] refusals =
        [
            new RuntimeVersionRefusal.SetByFormsApp(library, version),
            new RuntimeVersionRefusal.SpecFileBeforeRuntimeVersions(library, SemanticVersion.Parse("9.0.0")),
            new RuntimeVersionRefusal.LibraryAndFrontendDisagree(library, frontend),
            new RuntimeVersionRefusal.LibraryVersionNotExact(library),
            new RuntimeVersionRefusal.LibraryVersionUnknown(new PackageReference("Altinn.App.Api", null)),
            new RuntimeVersionRefusal.LibraryVersionUnknown(null),
            new RuntimeVersionRefusal.UnknownForLibrary(library),
            new RuntimeVersionRefusal.UnknownInSpecFile(version),
            new RuntimeVersionRefusal.MissingInSpecFile(),
            new RuntimeVersionRefusal.SpecFileNotValid(),
        ];
        Assert.Equal(
            ReleaseRefusalKinds().Select(t => t.Name).Order(),
            refusals.Select(r => r.GetType().Name).Distinct().Order()
        );

        DockerfileRefusal[] packaging =
        [
            new DockerfileRefusal.NotOnRuntimeVersion(),
            new DockerfileRefusal.OtherKindOfApp(),
            new DockerfileRefusal.NoBaseImageLine(),
            new DockerfileRefusal.OtherAssemblyName("Altinn.App"),
        ];
        Assert.Equal(
            typeof(DockerfileRefusal).GetNestedTypes().Select(t => t.Name).Order(),
            packaging.Select(r => r.GetType().Name).Order()
        );

        return [.. own, .. spec, .. refusals.Select(ReleaseProblem.Of), .. packaging.Select(ReleaseProblem.Of)];
    }

    // The runtime version refusals a release can meet. Designer decides without a declared runtime version, which only a
    // local run has, and refuses an app on the libraries' source before its runtime version.
    private static IEnumerable<Type> ReleaseRefusalKinds() =>
        typeof(RuntimeVersionRefusal)
            .GetNestedTypes()
            .Where(t =>
                t != typeof(RuntimeVersionRefusal.OfDeclaredVersion)
                && t != typeof(RuntimeVersionRefusal.OfLibraryProject)
            );

    private static object Value(Type type) =>
        type == typeof(string) ? "value"
        : type == typeof(int) ? 1
        : type == typeof(ValueList<string>) ? (ValueList<string>)["value"]
        : type == typeof(TextRange?) ? new TextRange(new TextPosition(1, 1), new TextPosition(1, 2))
        : type == typeof(NanoReadErrorKind) ? NanoReadErrorKind.Syntax
        : throw new NotSupportedException($"The test makes no {type.Name} for a problem.");

    private static IEnumerable<string> Placeholders(string text) =>
        Regex.Matches(text, @"\{\{\s*(\w+)\s*\}\}").Select(m => m.Groups[1].Value);

    private static IReadOnlyDictionary<string, string> Texts(string language)
    {
        DirectoryInfo directory = new(AppContext.BaseDirectory);
        string[] languages = ["src", "Designer", "frontend", "language", "src"];
        while (directory is not null && !Directory.Exists(Path.Combine([directory.FullName, .. languages])))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        string path = Path.Combine([directory.FullName, .. languages, language]);
        return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path));
    }
}
