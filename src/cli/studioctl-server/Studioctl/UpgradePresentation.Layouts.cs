using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.StudioctlServer.Studioctl;

internal static partial class UpgradePresentation
{
    private static IEnumerable<UpgradeMessage> LayoutMessages(UpgradeFinding finding, string? root)
    {
        if (finding is { Code: "layouts.requiredLabelsRemoved", Detail: RequiredLabelOverrides labels })
        {
            var file = Path.GetFileName(finding.Subject);
            foreach (var value in labels.Values)
                yield return new UpgradeMessage(
                    $"{file}: removed the override '{value}' of '{labels.Key}', so required fields show "
                        + "the default text in their tag.",
                    Status(finding)
                );
            yield break;
        }

        yield return new UpgradeMessage(LayoutDocumentText(finding, root), Status(finding));
    }

    private static string LayoutDocumentText(UpgradeFinding finding, string? root)
    {
        var path = finding.Subject;
        return (finding.Code, finding.Detail) switch
        {
            ("layouts.noRequiredLabels", _) => $"No overrides of {path} found",
            ("layouts.textInvalid", LayoutJsonFailure failure) =>
                $"{Path.GetFileName(CheckoutFile(root, path))}: left untouched because it is not valid JSON ({failure.Diagnostic}).",
            ("layouts.textComments", _) =>
                $"{Path.GetFileName(path)}: left untouched because it has comments, which a rewrite would delete. Remove the "
                    + $"'{finding.Evidence[0].Symbol}' override by hand.",
            ("layouts.calculationJson", LayoutJsonFailure failure) =>
                $"Fix {AppPaths.ProjectRelative(path)} by hand: it is not valid JSON. {failure.Diagnostic}",
            ("layouts.calculationListProblems", CalculationListProblems problems) =>
                $"Convert calculations in {AppPaths.ProjectRelative(path)} to a list of {{ \"field\", \"expression\" }} items: "
                    + string.Join("; ", problems.Items.Select(CalculationListProblemText))
                    + ". Fix this and run the upgrade again, or convert the file by hand. "
                    + "v9 reads calculations only as that list.",
            ("layouts.calculationList", _) =>
                $"Converted calculations in {AppPaths.ProjectRelative(path)} to a list of field and expression",
            _ when finding.Code.StartsWith("layouts.navigation", StringComparison.Ordinal) => NavigationText(finding),
            _ => throw new InvalidDataException($"Missing layout presentation for {finding.Code}."),
        };
    }

    private static string CalculationListProblemText(CalculationListProblem problem) =>
        problem.Issue switch
        {
            CalculationListIssue.NotObject => "the file is not a JSON object",
            CalculationListIssue.NullCalculations => "\"calculations\" is null, not an object keyed by field or a list",
            CalculationListIssue.InvalidType => "\"calculations\" is neither an object keyed by field nor a list",
            CalculationListIssue.DuplicateCalculations => "\"calculations\" appears more than once",
            CalculationListIssue.InvalidCalculation => $"the calculation for \"{problem.Field}\" is not an object",
            CalculationListIssue.EmptyFieldName => $"the calculation for \"{problem.Field}\" has an empty field name",
            CalculationListIssue.MissingExpression => $"the calculation for \"{problem.Field}\" has no \"expression\"",
            CalculationListIssue.ConflictingField =>
                $"the calculation for \"{problem.Field}\" has a \"field\" property, which v9 reads as its field",
            _ => throw new ArgumentOutOfRangeException(nameof(problem)),
        };
}
