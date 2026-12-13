using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.StudioctlServer.Studioctl;

internal static partial class UpgradePresentation
{
    private static string TaskBindingText(UpgradeFinding finding, TaskBindingDecision action)
    {
        var file = AppPaths.ProjectRelative(AppPaths.Metadata);
        var bindings = finding.Evidence.Select(e => e.Binding).OfType<TaskBindingLocation>();
        var ids = string.Join(", ", bindings.Select(b => $"'{b.DataTypeId ?? "<unknown>"}'").Distinct());
        if (finding.Disposition == UpgradeDisposition.Blocked)
            return $"Skipped taskId migration for data type(s) {ids} in {file}. Resolve the prerequisite and rerun the upgrade.";

        return action switch
        {
            TaskBindingDecision.ConvertTaskId =>
                $"Replaced taskId with taskIds on data type(s) {ids} in {file}; v9 reads only taskIds.",
            TaskBindingDecision.RedundantTaskId =>
                $"Removed taskId from data type(s) {ids} in {file}: their taskIds lists the same task, and v9 reads only taskIds.",
            TaskBindingDecision.EmptyTaskId =>
                $"Removed the empty taskId from data type(s) {ids} in {file}: it bound them to no task.",
            TaskBindingDecision.InvalidTaskId =>
                $"Data type(s) {ids} in {file} have a taskId that is not a string, and v9 cannot read the file with it. Replace it with \"taskIds\": [\"<task id>\"], or remove it.",
            TaskBindingDecision.InvalidTaskIds =>
                $"Data type(s) {WithTasks(bindings)} in {file} have a taskIds that is not a list of task ids. Make taskIds the list of their tasks, and remove taskId.",
            TaskBindingDecision.ConflictingBinding =>
                $"Data type(s) {WithTasks(bindings)} in {file} have conflicting task bindings. Keep the intended tasks in taskIds and remove taskId.",
            TaskBindingDecision.DuplicateBinding =>
                $"Data type(s) {ids} in {file} have repeated task bindings. Keep one taskIds property per data type and remove the old taskId declarations.",
            TaskBindingDecision.AmbiguousDataType =>
                $"Give each data type in {file} one unique ID before migrating task bindings for {ids}.",
            _ => throw new ArgumentOutOfRangeException(nameof(action)),
        };
    }

    private static string MetadataText(UpgradeFinding finding)
    {
        if (finding.Detail is TaskBindingDecision decision)
            return TaskBindingText(finding, decision);

        var file = AppPaths.ProjectRelative(AppPaths.Metadata);
        return finding.Code switch
        {
            "metadata.repeatedId" =>
                $"More than one data type in {file} is named '{finding.Subject}'. Review the declarations and their references together.",
            "metadata.duplicateDataTypes" => $"Combine the declarations in {file} into one dataTypes array.",
            "metadata.unreadable" =>
                $"Could not read {file}. Check the UTF-8 encoding, JSON syntax and dataTypes array.",
            "metadata.verificationFailed" =>
                $"The proposed edit to {file} did not preserve the intended task bindings.",
            "metadata.duplicateEFormidling" => $"Keep one eFormidling configuration in {file} and rerun the upgrade.",
            "metadata.pdfBinding" =>
                $"Check enablePdfCreation, appLogic and the task declarations in {file}. The original PDF flags and process were kept.",
            _ => MetadataFileText(finding) ?? Fallback(finding),
        };
    }

    private static string WithTasks(IEnumerable<TaskBindingLocation> bindings) =>
        string.Join(", ", bindings.Select(b => $"'{b.DataTypeId ?? "<unknown>"}' (taskId '{b.TaskId}')"));

    private static string? MetadataFileText(UpgradeFinding finding)
    {
        const string legacy = ContributorDeclaration.LegacyName;
        const string current = ContributorDeclaration.Name;
        const string check =
            "make sure the allowedContentTypes of each data type the app stores a generated file in is empty or includes "
            + "the file's content type: application/pdf for a payment receipt, a signing PDF and ref-data-as-pdf, and "
            + "application/json for signee states.";
        var file = AppPaths.ProjectRelative(AppPaths.Metadata);
        return (finding.Code, finding.Detail) switch
        {
            ("metadata.renamedContributors", ContributorLists renamed) =>
                $"Renamed {legacy} to {current} on data type(s) {ContributorIds(renamed)} in {file}, the spelling the "
                    + "application metadata schema accepts.",
            ("metadata.conflictingContributors", ContributorLists conflicts) =>
                $"Left {file} unchanged: data type(s) {ContributorIds(conflicts)} "
                    + (
                        conflicts.Items.All(x => x.CurrentNames > 0)
                            ? $"have both {legacy} and {current}"
                            : "have repeated contributor lists"
                    )
                    + $", and the app uses {legacy} when it is not empty. Keep the list you want under {current}, remove "
                    + $"{legacy} and re-run the upgrade.",
            ("metadata.unreadableContributors", MetadataReadFailure problem) =>
                $"Could not read {file} ({MetadataReason(problem)}); rename any {legacy} property to {current} manually.",
            ("metadata.unreadableFileProducers", ProcessReadFailure problem) =>
                $"Could not read {AppPaths.ProjectRelative(AppPaths.Process)} ({ProcessDiagnostic(problem)}); {check}",
            ("metadata.unreadableContentTypes", MetadataReadFailure problem) =>
                $"Could not read {file} ({MetadataReason(problem)}); {check}",
            ("metadata.invalidContentTypes", _) =>
                $"Check allowedContentTypes on data type '{finding.Subject}' in {file}. Use a list of content types.",
            ("metadata.addedContentType", GeneratedFiles added) =>
                $"Added {added.ContentType} to allowedContentTypes on data type '{finding.Subject}' in {file}. v9 "
                    + $"stores {FileProducers(added)} there, and refuses a file whose content type the data type "
                    + "does not allow.",
            ("metadata.fileVerificationFailed", _) =>
                $"The proposed change to {file} did not preserve the expected data type declarations.",
            _ => null,
        };
    }

    private static string ContributorIds(ContributorLists lists) =>
        string.Join(", ", lists.Items.Select(item => $"'{item.DataTypeId ?? "<unknown>"}'"));

    private static string MetadataReason(MetadataReadFailure failure) =>
        failure.Problem switch
        {
            MetadataProblem.InvalidEncoding => "invalid UTF-8",
            MetadataProblem.InvalidDocument => "expected a JSON object",
            MetadataProblem.InvalidDataTypes => "expected a dataTypes array",
            MetadataProblem.RepeatedDataTypes => "repeated dataTypes properties",
            _ => throw new ArgumentOutOfRangeException(nameof(failure)),
        };

    private static string FileProducers(GeneratedFiles added)
    {
        static string Describe(V9GeneratedFile file)
        {
            var task = file.TaskId ?? "<unknown>";
            return file.Purpose switch
            {
                V9GeneratedFile.Kind.PaymentReceipt => $"the receipt of payment task '{task}'",
                V9GeneratedFile.Kind.SigningPdf => $"the PDF of signing task '{task}'",
                V9GeneratedFile.Kind.SigneeStates => $"the signee states of signing task '{task}'",
                V9GeneratedFile.Kind.Pdf => $"the PDF of PDF service task '{task}'",
                V9GeneratedFile.Kind.SubformPdf => $"the PDFs of subform PDF service task '{task}'",
                _ => throw new ArgumentOutOfRangeException(nameof(file)),
            };
        }

        var producers = added.Producers;
        return producers.Count == 1
            ? Describe(producers[0])
            : $"{string.Join(", ", producers.SkipLast(1).Select(Describe))} and {Describe(producers[^1])}";
    }
}
