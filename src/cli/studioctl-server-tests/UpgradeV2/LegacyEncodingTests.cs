using System.Text;
using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

/// <summary>
/// The upgrade before UpgradeV2 skipped a C# file it could not decode and back, and made only edits of ASCII text in
/// a file that was not UTF-8, and told a person about both. A C# file now keeps its encoding, and one that is not UTF-8
/// is read as Latin-1, which has a character for every byte. So no file is skipped, and an edit that keeps or moves text
/// that is not ASCII writes its bytes back as they were.
/// </summary>
public sealed class LegacyEncodingTests
{
    // Windows-1252, as an editor on Windows saves a file: æ, ø, å and the euro sign, which Latin-1 has no character for.
    private static readonly Encoding _windows1252 = CodePagesEncoding();

    private const string Path = "App/logic/Validator.cs";

    [Fact]
    public async Task EditsThatKeepOrMoveTextThatIsNotAsciiKeepItsBytes()
    {
        const string code = """
            using System; // brukes av blåbær €
            using Altinn.App.Core.Models.Validation;

            public class Validator
            {
                public ValidationIssue Run() => new ValidationIssue { Description = "feil.på.skjema" };
            }

            """;
        var app = TestApp
            .Empty()
            .WithFile(
                AppPaths.Project,
                """<Project Sdk="Microsoft.NET.Sdk.Web"><PropertyGroup><ImplicitUsings>enable</ImplicitUsings></PropertyGroup></Project>"""
            )
            .WithFile(
                "App/config/texts/resource.nb.json",
                """{ "resources": [ { "id": "feil.på.skjema", "value": "Feil" } ] }"""
            )
            .WithFile(Path, _windows1252.GetBytes(code));

        var run = await UpgradeRun.Of(app, new RedundantUsings(), new ValidationTextKeys());

        Assert.Equal(StepStatus.Completed, run.Step("csharp.removeRedundantUsingDirectives").Status);
        Assert.Single(run.Step("app.validationDescriptionTextKeys").Findings);
        Assert.Equal(
            _windows1252.GetBytes(
                """
                // brukes av blåbær €
                using Altinn.App.Core.Models.Validation;

                public class Validator
                {
                    public ValidationIssue Run() => new ValidationIssue { CustomTextKey = "feil.på.skjema" };
                }

                """
            ),
            run.Result.Find(AppPath.Parse(Path))?.Content.Bytes.ToArray()
        );
    }

    private static Encoding CodePagesEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(1252);
    }
}
