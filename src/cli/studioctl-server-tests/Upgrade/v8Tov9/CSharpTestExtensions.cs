using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;

namespace Studioctl.Tests.Upgrade.v8Tov9;

internal static class CSharpTestExtensions
{
    // Isolated syntax passes share a scanner. Install one final edit per file, as the rule does.
    public static MigrationResult RunAndApply(
        this CSharpSourceScanner scanner,
        Func<CSharpSourceScanner, MigrationResult> migrate
    )
    {
        var result = migrate(scanner);
        return TempAppFolder.Apply(scanner.Complete(result));
    }

    public static MigrationResult ApplyCorrespondence(this CSharpSourceScanner scanner) =>
        scanner.RunAndApply(source =>
            new CorrespondenceApiMigration(source).Migrate(TestContext.Current.CancellationToken)
        );
}
