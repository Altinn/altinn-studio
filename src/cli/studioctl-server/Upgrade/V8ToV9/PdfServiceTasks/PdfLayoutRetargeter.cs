using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>The outcome of retargeting a task's custom PDF layout to live in its PDF service task's own folder.</summary>
internal sealed record PdfLayoutRetargetingResult(
    ValueList<string> ConvertedSummaries,
    bool ConvertedExcludedChildren,
    ValueList<string> DroppedProperties,
    ValueList<string> Blockers,
    bool WouldChange
);

/// <summary>
/// Moves a task's custom PDF layout out of the task folder, into the layout set of a PDF service task. There the
/// layout's summaries must name the task, with <c>target.taskId</c>, to show its pages and components; everything else
/// in the layout must not depend on the folder it is in.
/// </summary>
internal static class PdfLayoutRetargeter
{
    private static readonly HashSet<string> _staticTypes = new(StringComparer.Ordinal)
    {
        "Alert",
        "Date",
        "Divider",
        "Group",
        "Header",
        "Heading",
        "Image",
        "InstanceInformation",
        "Number",
        "Panel",
        "Paragraph",
        "Text",
    };

    /// <summary>
    /// Inspects <paramref name="document"/> for retargeting to <paramref name="taskId"/>, and writes the retargeting
    /// edits into <paramref name="edit"/> when given.
    /// </summary>
    public static PdfLayoutRetargetingResult Retarget(
        FormsLayoutDocument document,
        AppFileEdit? edit,
        string pdfLayoutName,
        string taskId
    )
    {
        var convertedSummaries = new List<string>();
        var convertedExcludedChildren = false;
        var droppedProperties = new SortedSet<string>(StringComparer.Ordinal);
        var blockers = new List<string>();
        var wouldChange = false;

        var parser = new V8LayoutParser(document);
        var writer = edit is null ? null : new V9LayoutWriter(edit);
        var v8Writer = edit is null ? null : new V8LayoutWriter(edit);

        var pageComponentIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in document.Components)
        {
            if (parser.TryReadComponentIdentity(entry, out var id, out _) && id is not null)
                pageComponentIds.Add(id);
        }

        // Page-level settings, such as a hidden expression, can refer to components too.
        foreach (var pageRef in parser.ReadPageReferences())
            AddReferenceBlocker(
                pageRef.Reference,
                $"the page's {pageRef.PropertyName}",
                pageComponentIds,
                pdfLayoutName,
                blockers
            );

        for (var index = 0; index < document.Components.Count; index++)
        {
            var entry = document.Components[index];
            if (!parser.TryReadComponentIdentity(entry, out var id, out var type))
            {
                blockers.Add("an entry in data.layout is not a component");
                continue;
            }

            var label = id ?? $"#{index + 1}";
            var subject = $"component '{label}'";
            foreach (var reference in parser.ReadComponentReferences(entry))
                AddReferenceBlocker(reference, subject, pageComponentIds, pdfLayoutName, blockers);

            switch (type)
            {
                case "Summary2":
                    if (!parser.TryReadSummary2Target(entry, out var target))
                    {
                        blockers.Add($"{subject} has a target that is not an object");
                    }
                    else if (target is null)
                    {
                        wouldChange = true;
                        writer?.SetSummary2LayoutSetTarget(entry, taskId);
                    }
                    else
                    {
                        var targetType = target.Type ?? "component";
                        var isOnPdfLayout =
                            (targetType == "component" && target.Id is not null && pageComponentIds.Contains(target.Id))
                            || (targetType == "page" && target.Id == pdfLayoutName);
                        if (!target.HasTaskId && !isOnPdfLayout)
                        {
                            wouldChange = true;
                            writer?.SetSummary2TargetTaskId(entry, taskId);
                        }
                    }

                    break;
                case "Summary":
                    if (!parser.TryReadLegacySummary(entry, out var legacy))
                    {
                        blockers.Add(
                            $"{subject} is a Summary without a componentRef, or with excludedChildren that are not ids"
                        );
                        break;
                    }

                    foreach (var dropped in legacy.DroppedProperties)
                        droppedProperties.Add(dropped);
                    convertedExcludedChildren |= legacy.HasExcludedChildren;
                    wouldChange = true;
                    var summaryTaskId = pageComponentIds.Contains(legacy.ComponentRef) ? null : taskId;
                    v8Writer?.RemoveSummary(entry);
                    writer?.SetType(entry, V8Summary2.ComponentType);
                    writer?.SetSummary2ComponentTarget(entry, legacy.ComponentRef, summaryTaskId);
                    if (legacy.ExcludedChildren is { } excluded)
                        writer?.HideInSummary2(entry, excluded);
                    convertedSummaries.Add(label);
                    break;
                case { } staticType when _staticTypes.Contains(staticType):
                    break;
                case { } otherType:
                    blockers.Add($"{subject} is a {otherType}, which the upgrade does not move out of a task folder");
                    break;
                default:
                    blockers.Add($"{subject} has no type");
                    break;
            }
        }

        return new PdfLayoutRetargetingResult(
            [.. convertedSummaries],
            convertedExcludedChildren,
            [.. droppedProperties],
            [.. blockers.Distinct(StringComparer.Ordinal)],
            wouldChange
        );
    }

    private static void AddReferenceBlocker(
        V8LayoutReference reference,
        string subject,
        HashSet<string> pageComponentIds,
        string pdfLayoutName,
        List<string> blockers
    )
    {
        var isPageLink = reference.Function == "linkToPage";
        if (reference.Target is null)
        {
            var targetKind = isPageLink ? "page" : "component";
            blockers.Add($"{subject} refers to a {targetKind} through an expression the upgrade cannot resolve");
        }
        else if (isPageLink && reference.Target != pdfLayoutName)
        {
            blockers.Add($"{subject} links to page '{reference.Target}'");
        }
        else if (!isPageLink && !pageComponentIds.Contains(reference.Target))
        {
            blockers.Add($"{subject} refers to component '{reference.Target}'");
        }
    }
}
