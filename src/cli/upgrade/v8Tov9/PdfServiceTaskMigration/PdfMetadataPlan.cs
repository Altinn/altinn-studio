using Altinn.Studio.Common.AppEditing;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.AppUpgrade.v8Tov9.PdfServiceTaskMigration;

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
    internal static PdfMetadataPlan? Create(MetadataBindings metadata)
    {
        var updated = MetadataPdfCreation.Remove(metadata);
        if (updated is null)
            return null;
        if (updated == metadata.Source)
            return new(updated, [], []);

        if (
            metadata.DataTypes.Any(t => t.PdfCreation is not null && t.TaskId is not null)
            && DataTypeTaskIdsMigration
                .UnresolvedIndices(metadata)
                .Any(i => metadata.DataTypes[i].PdfCreation is not null)
        )
            return null;

        var declarations = new DataTypeDeclarations(metadata);
        var unbound = new List<string?>();
        var models = new List<(string Task, string? Model)>();
        foreach (var binding in metadata.DataTypes)
        {
            if (binding.PdfCreation is not { } flag)
                continue;

            if (
                binding.HasInvalidId
                || binding.HasDuplicateId
                || (binding.Id is { } id && (string.IsNullOrWhiteSpace(id) || declarations.IsDuplicate(id)))
                || binding.HasDuplicateTaskIds
                || binding.TaskIdsKind is not (TaskIdsKind.Missing or TaskIdsKind.Array)
                || binding.BoundTasks.Any(string.IsNullOrWhiteSpace)
            )
                return null;

            if (flag.Enabled != true || string.IsNullOrWhiteSpace(binding.AppLogic?.ClassRef))
                continue;
            if (binding.BoundTasks.Count == 0)
                unbound.Add(binding.Id);
            foreach (var taskId in binding.BoundTasks.Distinct(StringComparer.Ordinal))
                models.Add((taskId, binding.Id));
        }

        // Another data type's shadow fields can create a model, even if that type has no PDF flag.
        if (
            metadata.DataTypes.Any(t => t.PdfCreation?.Enabled == true)
            && metadata.DataTypes.Any(t => t.AppLogic is { IsInvalid: true })
        )
            return null;

        var candidate = MetadataBindings.Parse(updated);
        if (
            candidate is not { PdfCreation: null }
            || candidate.DataTypes.Any(t => t.PdfCreation is not null)
            || !DataTypeTaskIdsMigration.PreservesBindings(metadata, candidate)
        )
            return null;

        var tasks = models
            .GroupBy(m => m.Task, m => m.Model, StringComparer.Ordinal)
            .Select(group => new TaskRequiringPdf(group.Key, [.. group]));
        return new(updated, [.. tasks], unbound);
    }
}

/// <summary>A task that made a PDF in v8 and its qualifying models, in declaration order.</summary>
internal sealed record TaskRequiringPdf(string TaskId, IReadOnlyList<string?> DataTypeIds);
