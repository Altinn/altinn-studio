using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.StudioctlServer.Studioctl;

internal static partial class UpgradePresentation
{
    private static string TextResourceText(UpgradeFinding finding, string? checkoutRoot)
    {
        var file = CheckoutFile(checkoutRoot, finding.Subject);
        return (finding.Code, finding.Detail) switch
        {
            ("texts.noDirectory", _) => "No texts directory found",
            ("texts.noOverrides", _) => "No overrides of the renamed text keys",
            ("texts.renamed", TextKeysRenamed _) => $"Renamed {finding.Evidence.Count} text key(s) in {file}",
            ("texts.conflict", TextKeyRename key) =>
                $"{file} has texts for both '{key.Old}' and '{key.New}'. Only '{key.New}' is used in v9; remove '{key.Old}' when you have checked its text",
            ("texts.incompleteCatalog", _) =>
                "Skipped validation text key lookups because some app texts could not be read.",
            ("texts.invalidEncoding", _) => $"Save {file} as UTF-8 and rerun the upgrade.",
            ("texts.unreadable", FileFailure failure) =>
                $"Could not read {file}. {FileError(failure)} Check the file and rerun the upgrade.",
            ("texts.invalidDocument", TextResourceProblem problem) =>
                $"Check {file}. {TextResourceProblemText(problem, finding.Evidence[0].Line)} Rerun the upgrade after correcting it.",
            ("texts.verificationFailed", _) => $"Could not verify the renamed text keys in {file}.",
            _ => throw new InvalidDataException($"Unknown text resource finding {finding.Code}."),
        };
    }

    private static string TextResourceProblemText(TextResourceProblem problem, int line) =>
        problem.Kind switch
        {
            NanoReadErrorKind.None => "Expected an object with a resources array.",
            NanoReadErrorKind.DuplicateKey => $"A JSON property is repeated at line {line}, column {problem.Column}.",
            NanoReadErrorKind.DepthExceeded =>
                $"The JSON nesting limit was exceeded at line {line}, column {problem.Column}.",
            _ => $"Invalid JSON at line {line}, column {problem.Column}.",
        };
}
