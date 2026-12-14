using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.PdfServiceTaskMigration;

/// <summary>
/// v8 generated one PDF at task end when an instance contained any of the task's PDF-enabled models.
/// Attachments and models without a task never generated PDFs. A missing flag also used to default
/// to true, but upgrading it would enable PDFs on a second run after removing an explicit false.
/// Only an explicit true requests a PDF here (see #19667).
/// </summary>
internal sealed record PdfMetadataPlan(
    string Updated,
    IReadOnlyList<TaskRequiringPdf> Tasks,
    IReadOnlyList<string?> UnboundModels
)
{
    // Decide on the process and metadata together. Never add a service task or retire any flag
    // before all affected bindings are understood and the revised metadata has been verified.
    internal static PdfMetadataPlan? Create(FormsApplicationMetadata metadata)
    {
        var updated = metadata.RemovePdfCreation();
        if (updated is null)
            return null;
        if (updated == metadata.Source)
            return new(updated, [], []);

        var unbound = new List<string?>();
        var assignments = new HashSet<(string Task, string Model)>();
        var models = new List<(string Task, string? Model)>();
        for (var i = 0; i < metadata.DataTypes.Count; i++)
        {
            var binding = metadata.DataTypes[i];
            if (binding.PdfCreation is not { } flag)
                continue;

            // Retiring a flag while its task is unresolved would lose the link needed to move PDF generation.
            if (
                TaskBindingPolicy.TasksForPdf(binding) is not { } taskIds
                || binding.HasInvalidId
                || binding.HasDuplicateId
                || (binding.Id is { } id && string.IsNullOrWhiteSpace(id))
                || taskIds.Any(string.IsNullOrWhiteSpace)
            )
                return null;

            if (string.IsNullOrWhiteSpace(binding.AppLogic?.ClassRef))
                continue;
            if (flag.Enabled == true && taskIds.Count == 0)
                unbound.Add(binding.Id);
            foreach (var taskId in taskIds.Distinct(StringComparer.Ordinal))
            {
                // Task-specific decisions can coexist for a repeated model ID. Two declarations
                // for the same model on the same task cannot be distinguished by a PDF task.
                if (binding.Id is { } model && !assignments.Add((taskId, model)))
                    return null;
                if (flag.Enabled == true)
                    models.Add((taskId, binding.Id));
            }
        }

        // Another data type's shadow fields can create a model, even if that type has no PDF flag.
        if (
            metadata.DataTypes.Any(t => t.PdfCreation?.Enabled == true)
            && metadata.DataTypes.Any(t => t.AppLogic is { IsInvalid: true })
        )
            return null;

        if (!AcceptsRevision(metadata, FormsApplicationMetadata.Parse(updated)))
            return null;

        var tasks = models
            .GroupBy(m => m.Task, m => m.Model, StringComparer.Ordinal)
            .Select(group => new TaskRequiringPdf(group.Key, [.. group]));
        return new(updated, [.. tasks], unbound);
    }

    // A resumed upgrade can retire PDF flags without a preceding taskId edit. The PDF plan must
    // protect the assignments it used, even when no other migration registered a requirement.
    internal static bool AcceptsRevision(FormsApplicationMetadata source, FormsApplicationMetadata? candidate) =>
        candidate is { PdfCreation: null }
        && candidate.DataTypes.All(t => t.PdfCreation is null)
        && source.PreservesTaskBindings(candidate);
}

/// <summary>A task that made a PDF in v8 and its qualifying models, in declaration order.</summary>
internal sealed record TaskRequiringPdf(string TaskId, IReadOnlyList<string?> DataTypeIds);
