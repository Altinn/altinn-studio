using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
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
            nameof(ReleaseProblem.FileTooLarge),
            nameof(ReleaseProblem.TooManyFiles),
            nameof(ReleaseProblem.TooManyFilesInRepository),
            nameof(ReleaseProblem.RepositoryTooLarge),
            nameof(ReleaseProblem.ExportAttribute),
        ];

        Assert.Equal(kinds.Length, kinds.Distinct(StringComparer.Ordinal).Count());
        Assert.All(kinds, kind => Assert.Contains($"api_errors.problems.{kind}", texts.Keys));
    }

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
