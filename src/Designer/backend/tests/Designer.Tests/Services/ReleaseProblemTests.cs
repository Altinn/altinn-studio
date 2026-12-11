using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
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
            .. typeof(RuntimeVersionRefusal).GetNestedTypes().Select(t => t.Name),
            .. typeof(DefaultPackagingRefusal).GetNestedTypes().Select(t => t.Name),
            nameof(ReleaseProblem.FileTooLarge),
            nameof(ReleaseProblem.NotAFile),
            nameof(ReleaseProblem.TooManyFiles),
            nameof(ReleaseProblem.TooManyFilesInRepository),
            nameof(ReleaseProblem.RepositoryTooLarge),
            nameof(ReleaseProblem.ExportAttribute),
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
                foreach (string text in texts.Where(t => t.Key == key || t.Key == $"{key}_empty").Select(t => t.Value))
                {
                    Assert.Subset(problem.Values.Keys.ToHashSet(), Placeholders(text).ToHashSet());
                }
            }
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
        ];
        Assert.Equal(
            typeof(RuntimeVersionRefusal).GetNestedTypes().Select(t => t.Name).Order(),
            refusals.Select(r => r.GetType().Name).Distinct().Order()
        );

        DefaultPackagingRefusal[] packaging =
        [
            new DefaultPackagingRefusal.NotOnRuntimeVersion(),
            new DefaultPackagingRefusal.NotFormsApp(),
            new DefaultPackagingRefusal.NotAppProject(),
            new DefaultPackagingRefusal.NoDotnetVersion(),
        ];
        Assert.Equal(
            typeof(DefaultPackagingRefusal).GetNestedTypes().Select(t => t.Name).Order(),
            packaging.Select(r => r.GetType().Name).Order()
        );

        return [.. own, .. spec, .. refusals.Select(ReleaseProblem.Of), .. packaging.Select(ReleaseProblem.Of)];
    }

    private static object Value(Type type) =>
        type == typeof(string) ? "value"
        : type == typeof(int) ? 1
        : type == typeof(ValueList<string>) ? (ValueList<string>)["value"]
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
