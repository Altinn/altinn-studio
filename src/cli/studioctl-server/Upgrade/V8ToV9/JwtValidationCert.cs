using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// Removes <c>JWTValidationCert.cer</c> from the app, and the item that copies it to the app's output from the app's
/// project, as the v9 app template has neither. The app libraries validate tokens with the keys Altinn Authentication
/// publishes and do not read the file. When the app's own C# code names the file, both stay.
/// </summary>
internal sealed class JwtValidationCert : IMigration
{
    internal const string FileName = "JWTValidationCert.cer";
    private static readonly RawFiles _certificate = new(AppPaths.App + "/" + FileName);

    public string Id => "project.jwtValidationCert";
    public string Name => "JWT validation certificate";
    public string CleanMessage => $"No {FileName} in the app or its project";

    public void Define(MigrationBuilder migration)
    {
        var project = migration.Edits(FormsAppFiles.Project);
        var certificate = migration.Edits(_certificate);
        var code = migration.ReadsSource(FormsAppFiles.AllCode);
        migration.Runs(run =>
        {
            var naming = run.Read(code)
                .Where(file => Names(file.Root))
                .Select(file => file.Path.Value)
                .Order(StringComparer.Ordinal)
                .ToList();
            if (naming.Count > 0)
            {
                foreach (var file in run.Open(certificate))
                {
                    run.Report(
                        Finding.Info(
                            "project.jwtValidationCertKept",
                            $"Kept {file.Path}, and any item in {AppPaths.Project} that copies it, because "
                                + $"{string.Join(", ", naming)} names it. The app libraries do not read it.",
                            [new Evidence(file.Path)]
                        )
                    );
                }
                return;
            }

            if (
                run.Open(project) is { } projectFile
                && new ProjectFileWriter(projectFile.Edit).RemoveFileItems(FileName)
            )
            {
                run.Report(
                    Finding.Changed(
                        "project.jwtValidationCertItemRemoved",
                        $"Removed the {FileName} item from {projectFile.Path}. Nothing reads the file.",
                        [new Evidence(projectFile.Path, Symbol: FileName)]
                    )
                );
            }

            foreach (var file in run.Open(certificate))
            {
                run.Delete(file);
                run.Report(
                    Finding.Changed(
                        "project.jwtValidationCertDeleted",
                        $"Deleted {file.Path}. The app libraries validate tokens with the keys Altinn Authentication "
                            + "publishes and do not read it.",
                        [new Evidence(file.Path)]
                    )
                );
            }
        });
    }

    // Any token that holds the name, such as a string literal, names the file. Comments do not.
    private static bool Names(SyntaxNode root) =>
        root.DescendantTokens()
            .Any(token => token.Text.Contains("JWTValidationCert", StringComparison.OrdinalIgnoreCase));
}
