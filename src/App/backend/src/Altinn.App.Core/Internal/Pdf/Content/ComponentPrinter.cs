using Altinn.App.Core.Internal.Texts;
using Altinn.App.Core.Models.Expressions;
using Altinn.App.Core.Models.Layout.Components;
using Altinn.App.Core.Models.Layout.Components.Base;

namespace Altinn.App.Core.Internal.Pdf.Content;

/// <summary>
/// Turns components into the blocks that show them. The automatic PDF, a PDF layout and the summaries in it all print
/// components the same way, apart from their <see cref="SummaryOptions"/>.
/// </summary>
internal sealed partial class ComponentPrinter(PrintScopes scopes, PrintSources sources, AnswerReader answers)
{
    private readonly HashSet<string> _customComponents = [];

    /// <summary>The Custom components, which only the app's own frontend code can show.</summary>
    public IReadOnlyCollection<string> CustomComponents => _customComponents;

    public async Task<List<Printed>> Print(
        IEnumerable<ComponentContext> components,
        PrintScope scope,
        SummaryOptions options
    )
    {
        List<Printed> printed = [];
        foreach (ComponentContext component in components)
        {
            printed.Add(await Print(new PrintRequest(component, scope, options)));
        }

        return printed;
    }

    private async Task<Printed> Print(PrintRequest request)
    {
        try
        {
            if (!IsPrintable(request))
            {
                return Printed.Nothing;
            }

            if (await IsHidden(request))
            {
                return Printed.Hidden;
            }

            CommonSettings settings = request.GetSettings<CommonSettings>();
            if (settings.RenderAsSummary && !request.Options.IsSummary)
            {
                var summary = SummaryOptions.From(new LegacySummarySettings { ComponentRef = request.Component.Id });
                Printed inSummary = await Print(request with { Options = summary });
                return request.IsInCell ? inSummary : AsSummary(inSummary, summary);
            }

            Printed printed = await PrintVisible(request);
            if (printed.Block is not { } block || await IsHiddenBecauseEmpty(printed, request, settings))
            {
                return printed with { Block = null };
            }

            if (request.IsInCell)
            {
                return printed;
            }

            // The block of a summary comes from its target, whose width and page breaks still apply. The older Summary
            // does not have its fields beside each other.
            return printed with
            {
                Block = block with
                {
                    Width = request.Options.IsLegacy ? null : GetWidth(settings.Grid) ?? block.Width,
                    BreakBefore = block.BreakBefore || await IsAlways(settings.PageBreak?.BreakBefore, request.Context),
                    BreakAfter = block.BreakAfter || await IsAlways(settings.PageBreak?.BreakAfter, request.Context),
                },
            };
        }
        catch (Exception exception) when (!ServiceFailures.StopsPdf(exception))
        {
            // The message goes to the workflow engine, and the one from .NET can have a part of an answer in it
            throw new PdfGenerationException(
                $"Component '{request.Component.Id}' of type {request.Component.Type} could not be printed.",
                exception
            );
        }
    }

    /// <summary>Whether the component has something to print, where it is.</summary>
    private static bool IsPrintable(PrintRequest request) =>
        request.Type.Kind switch
        {
            ComponentKind.Control => false,
            ComponentKind.Asked => true,
            // A box in the older Summary has only what the user has answered
            _ when request.Options is { IsLegacy: true, IsCompact: true } => false,
            ComponentKind.LayoutOnly => !request.Options.IsSummary || IsOfAnotherTask(request),
            _ => true,
        };

    /// <summary>
    /// Whether the component is a summary of another task in the automatic PDF, which has those since the answers are not
    /// on this task's pages.
    /// </summary>
    private static bool IsOfAnotherTask(PrintRequest request) =>
        request.Options.IsAutomatic
        && request.Type.Name == "Summary2"
        && request.GetSettings<SummarySettings>().Target?.TaskId is { Length: > 0 } taskId
        && taskId != request.Scope.Folder;

    /// <summary>Whether the user has not seen the component, or the PDF is not to have it.</summary>
    private async Task<bool> IsHidden(PrintRequest request)
    {
        ComponentContext? hideable = request.IsHiddenOnlyInRows ? request.Context.Parent : request.Context;
        return request.Overrides.Hidden is true
            || request.Scope.IsExcluded(request.Component)
            || (hideable is not null && await sources.Expressions.IsHidden(hideable));
    }

    private async Task<Printed> PrintVisible(PrintRequest request)
    {
        if (request.Type.HasAnswer)
        {
            return await PrintAnswer(request);
        }

        string? title = await GetTitle(request);
        string? description = await GetDescription(request);
        return request.Type.Name switch
        {
            "Accordion" => await PrintGroup(request, GroupKind.Accordion, level: 2),
            // The form shows only the accordions, also when the app has given the group a title
            "AccordionGroup" => Printed.Container(
                await Print(request.Context.ChildContexts, request.Scope, request.Options),
                blocks => new Group(blocks) { Kind = GroupKind.Accordions }
            ),
            "Alert" or "Panel" => await PrintNotice(request),
            "AttachmentList" => await PrintAttachmentList(request),
            "Audio" or "Video" => PrintText(await sources.Texts.GetBinding(request.Context, "altText")),
            "Cards" or "Tabs" => await PrintParts(request),
            "Divider" => Printed.Presentational(new Divider()),
            "Grid" => await PrintGrid(request),
            "Group" => await PrintGroup(request, GetGroupKind(request), GetGroupLevel(request)),
            // The app shows the title of a row as it shows the rest of the table, whichever component it is
            "Heading" when request.IsInCell => PrintText(title ?? ""),
            "Heading" => Printed.Presentational(
                new Heading(
                    request.GetSettings<HeadingSettings>().Size?.ToUpperInvariant() switch
                    {
                        "L" or "H2" => 2,
                        "M" or "H3" => 3,
                        _ => 4,
                    },
                    title ?? ""
                )
            ),
            "IFrame" => title is null ? Printed.Nothing : Printed.Presentational(new Html(title)),
            "Image" => await PrintImage(request),
            "InstanceInformation" => Printed.Presentational(
                new Group([
                    await sources.Instance.Print(
                        request.GetSettings<InstanceInformationSettings>().Elements,
                        request.Context
                    ),
                ])
                {
                    Kind = GroupKind.AboutTheInstance,
                    Title = title,
                    Description = description,
                }
            ),
            "Likert" => await PrintLikert(request),
            "Link" => Printed.Presentational(
                new Link(title ?? "", await sources.Texts.GetBinding(request.Context, "target") ?? "")
            ),
            // Apps use one without a text to move the components beside it to the right
            "Paragraph" => PrintText(title ?? (TakesRoomBesideOthers(request) ? "" : null)),
            "Payment" => PrintIfSetUp(
                request,
                await sources.Payments.PrintPayment(
                    request.Scope.Folder,
                    title,
                    description,
                    isReceipt: request.Options.IsSummary
                )
            ),
            "PaymentDetails" => PrintIfSetUp(request, await sources.Payments.PrintOrder(title, description)),
            "RepeatingGroup" => await PrintRepeatingGroup(request),
            "SigneeList" => request.Options.IsSummary
                ? await sources.Signing.PrintSignatures(request.Scope, title) ?? PrintIfSetUp(request, null)
                : PrintIfSetUp(request, await sources.Signing.PrintSignees(request.Scope, title, description)),
            "SigningDocumentList" => PrintIfSetUp(
                request,
                await sources.Signing.PrintDocuments(
                    request.Scope,
                    title ?? (request.Options.IsSummary ? await sources.Texts.Get(PdfTexts.SignedDocuments) : null),
                    description
                )
            ),
            "Summary" => await PrintLegacySummary(request),
            "Summary2" => await PrintSummary(request),
            _ => throw Refuse(request, "There is no such type."),
        };
    }

    private static Printed PrintText(string? text) =>
        text is null ? Printed.Nothing : Printed.Presentational(new Text(text));

    private static bool TakesRoomBesideOthers(PrintRequest request) =>
        !request.Options.IsLegacy && GetWidth(request.GetSettings<CommonSettings>().Grid) is < GridWidth.Full;

    private async Task<Printed> PrintSummary(PrintRequest request)
    {
        SummarySettings settings = request.GetSettings<SummarySettings>();
        SummaryTarget? target = settings.Target;
        PrintScope scope = target?.TaskId is { Length: > 0 } taskId
            ? await scopes.Get(taskId) ?? request.Scope
            : request.Scope;
        var options = SummaryOptions.From(settings);
        bool isFramed = settings.ShowPageInAccordion;
        Printed summary = target switch
        {
            null or { Type: "layoutSet" } => await PrintPages(scope.PageOrder, scope, options, isFramed),
            { Type: "page" } => await PrintPages(
                scope.PageOrder.Where(page => page == target.Id),
                scope,
                options,
                isFramed
            ),
            _ => await PrintTarget(target.Id ?? "", request, scope, options),
        };
        return AsSummary(summary, options);
    }

    private async Task<Printed> PrintLegacySummary(PrintRequest request)
    {
        LegacySummarySettings settings = request.GetSettings<LegacySummarySettings>();
        var options = SummaryOptions.From(settings);
        return AsSummary(await PrintTarget(settings.ComponentRef, request, request.Scope, options), options);
    }

    /// <summary>The summary in a group that says which kind it is, with the width and page breaks of what is in it.</summary>
    private static Printed AsSummary(Printed summary, SummaryOptions options) =>
        summary.Block is { } block && options.Kind is not GroupKind.Plain
            ? summary with
            {
                Block = new Group([block with { Width = null, BreakBefore = false, BreakAfter = false }])
                {
                    Kind = options.Kind,
                    Width = block.Width,
                    BreakBefore = block.BreakBefore,
                    BreakAfter = block.BreakAfter,
                },
            }
            : summary;

    /// <summary>Prints the component that a summary is of.</summary>
    private async Task<Printed> PrintTarget(string id, PrintRequest summary, PrintScope scope, SummaryOptions options)
    {
        if (scope.FindComponent(id, summary.Context) is not { } target)
        {
            // Nothing in a task without form data is found
            return scope.HasComponent(id)
                ? Printed.Nothing
                : throw Refuse(summary, $"There is no component '{id}' to summarize.");
        }

        return await IsHiddenAround(target, scope)
            ? Printed.Hidden
            : await Print(new PrintRequest(target, scope, options));
    }

    /// <summary>
    /// Whether something that the component is in is left out of PDFs, or hides it in its open rows. A component that is
    /// seen from outside the rows is also hidden with them, since it has no row to be hidden in.
    /// </summary>
    private async Task<bool> IsHiddenAround(ComponentContext target, PrintScope scope)
    {
        for (ComponentContext child = target; child.Parent is { } parent; child = parent)
        {
            BaseComponent component = new PlacedComponent(child, scope).Component;
            bool hasRow = parent.Component is RepeatingGroupRowComponent;
            if (
                scope.IsExcluded(component)
                || (hasRow ? parent.Parent : parent) is { Component: RepeatingGroupComponent group } around
                    && group.RepeatingChildReferences.Contains(component.Id)
                    && (
                        scope.GetSettings<RepeatingGroupSettings>(group).HidesInRows(component.Id)
                        || (!hasRow && await sources.Expressions.IsTrue(group.HiddenRow, around))
                    )
            )
            {
                return true;
            }
        }

        return false;
    }

    private async Task<Printed> PrintPages(
        IEnumerable<string> pageIds,
        PrintScope scope,
        SummaryOptions options,
        bool isFramed
    )
    {
        List<Printed> pages = [];
        foreach (string pageId in pageIds)
        {
            if (
                scope.FindPage(pageId) is not { } page
                || options.HidesPage(pageId)
                || await sources.Expressions.IsHidden(page)
            )
            {
                continue;
            }

            string? title = isFramed ? await sources.Texts.Translate(pageId, page) : null;
            Printed printed = Printed.Container(
                await Print(page.ChildContexts, scope, options),
                blocks => new Group(blocks) { Title = title, Kind = isFramed ? GroupKind.Page : GroupKind.OpenPage }
            );
            bool isHidden = options.HidesEmptyFields && printed.Content is PrintedContent.Empty;
            pages.Add(isHidden ? printed with { Block = null } : printed);
        }

        return Printed.Container(pages, blocks => new Group(blocks));
    }

    private async Task<Printed> PrintNotice(PrintRequest request)
    {
        NoticeSettings settings = request.GetSettings<NoticeSettings>();
        string? title = await GetTitle(request);
        string? text = await sources.Texts.GetBinding(request.Context, "body");
        if (title is null && text is null)
        {
            return Printed.Nothing;
        }

        bool isAlert = request.Type.Name == "Alert";
        string severity = (isAlert ? settings.Severity : settings.Variant) ?? "info";
        BackendTextResource? iconAlt = severity switch
        {
            "warning" => PdfTexts.Warning,
            "error" or "danger" => PdfTexts.Error,
            "success" => PdfTexts.Success,
            _ => null,
        };
        var notice = new Notice(isAlert ? NoticeKind.Alert : NoticeKind.Panel, severity, title, text)
        {
            HasNoIcon = !settings.HasIcon,
            IconAlt = settings.HasIcon && iconAlt is not null ? await sources.Texts.Get(iconAlt) : null,
        };
        GridWidths? grid = request.IsInCell ? null : request.GetSettings<CommonSettings>().Grid;
        // In a group of its own when it does not fill its place, since nothing else is to be beside it
        return Printed.Presentational(
            GetWidth(grid?.InnerGrid) is { } width
                ? new Group([notice with { Width = width }])
                // What a grid leaves out is all of the width
                : notice with
                {
                    Width = grid is null ? null : GridWidth.Full,
                }
        );
    }

    private async Task<Printed> PrintImage(PrintRequest request)
    {
        ImageSource? image = request.GetSettings<ImageSettings>().Image;
        string? address = image?.Src?.GetValueOrDefault(sources.Texts.Language) ?? image?.Src?.GetValueOrDefault("nb");
        byte[]? data = string.IsNullOrEmpty(address) ? null : await sources.Images.Fetch(address, sources.App.Id);
        return Printed.Presentational(
            new Image(data, await sources.Texts.GetBinding(request.Context, "altTextImg"))
            {
                Scale = Widths.GetPercentage(image?.Width),
                MaxWidth = Widths.GetPixels(image?.Width),
                Align = Widths.GetAlignment(image?.Align),
            }
        );
    }

    private static Printed PrintIfSetUp(PrintRequest request, Block? block) =>
        block is null
            ? throw Refuse(request, "It belongs in a payment or signing task that the app has set up.")
            : Printed.Presentational(block);

    /// <param name="request">The component.</param>
    /// <param name="kind">What the group is.</param>
    /// <param name="level">The level of its title when the layout does not say.</param>
    private async Task<Printed> PrintGroup(PrintRequest request, GroupKind kind, int level)
    {
        bool isBox = kind is GroupKind.Box;
        var group = new Group([])
        {
            Kind = kind,
            Title = await GetTitle(request),
            TitleLevel = isBox ? null : request.GetSettings<GroupSettings>().HeadingLevel ?? level,
            Description = await GetDescription(request),
        };
        SummaryOptions options = isBox ? request.Options.InBox() : request.Options;
        return Printed.Container(
            await Print(request.Context.ChildContexts, request.Scope, options),
            blocks => group with { Blocks = blocks }
        );
    }

    /// <summary>A summary frames a group in another group, and the form frames the ones the app asks it to.</summary>
    private static GroupKind GetGroupKind(PrintRequest request) =>
        request.Options switch
        {
            { IsLegacy: true } => request.Options.IsLargeGroup ? GroupKind.Plain : GroupKind.Box,
            { IsSummary: true } => IsInGroup(request) ? GroupKind.Outlined : GroupKind.Plain,
            _ => request.GetSettings<GroupSettings>().GroupingIndicator switch
            {
                "panel" => GroupKind.Panel,
                "indented" when request.Context.Parent?.Component is PageComponent => GroupKind.Indented,
                _ => GroupKind.Plain,
            },
        };

    private static int GetGroupLevel(PrintRequest request)
    {
        int outermost = request.Options is { IsLegacy: false, IsSummary: true } ? 3 : 2;
        return IsInGroup(request) ? outermost + 1 : outermost;
    }

    private static bool IsInGroup(PrintRequest request) =>
        request.Context.Parent?.Component is NonRepeatingGroupComponent parent
        // A summary starts with the component it is of, and only a Group makes the Groups in it smaller
        && (
            request.Options is not { IsLegacy: false, IsSummary: true }
            || (parent.Type == "Group" && request.Component.Id != request.Options.Target)
        );

    /// <summary>Cards and tabs, one part below the other. A summary shows the names of tabs only.</summary>
    private async Task<Printed> PrintParts(PrintRequest request)
    {
        PartsSettings settings = request.GetSettings<PartsSettings>();
        bool isSummary = request.Options.IsSummary;
        List<Printed> parts = [];
        foreach (PartSettings part in settings.Cards ?? settings.Tabs ?? [])
        {
            string? title = isSummary && settings.Tabs is null ? null : part.Title;
            string? description = isSummary ? null : part.Description;
            var group = new Group([])
            {
                Title = await sources.Texts.Translate(title, request.Context),
                Description = await sources.Texts.Translate(description, request.Context),
            };
            IEnumerable<ComponentContext> children = (part.Children ?? [])
                .Select(id => FindChild(request.Context, id))
                .OfType<ComponentContext>();
            parts.Add(
                Printed.Container(
                    await Print(children, request.Scope, request.Options.InPart()),
                    blocks => group with { Blocks = blocks }
                )
            );
        }

        string? ownTitle = isSummary ? null : await GetTitle(request);
        return Printed.Container(parts, blocks => new Group(blocks) { Title = ownTitle });
    }

    /// <summary>The failure of a component that no PDF can be made with until the app has corrected it.</summary>
    private static PdfGenerationException Refuse(PrintRequest request, string reason) =>
        new($"Component '{request.Component.Id}' of type {request.Component.Type} cannot be printed. {reason}")
        {
            IsPermanent = true,
        };

    private async Task<string?> GetTitle(PrintRequest request)
    {
        if (!request.Options.IsSummary)
        {
            return await sources.Texts.GetBinding(request.Context, "title");
        }

        // An empty summaryTitle leaves out the title here, and is no title of its own elsewhere
        bool canBeEmpty = request.Options.IsLegacy || request.Type.Name is "Group" or "Subform";
        return canBeEmpty && await sources.Texts.IsEmpty(request.Context, "summaryTitle")
            ? null
            : await sources.Texts.GetBinding(request.Context, "summaryTitle", "title");
    }

    /// <summary>
    /// The help text of the component. The older Summary does not show it, and an upload has it as a part of its title.
    /// </summary>
    private async Task<string?> GetDescription(PrintRequest request) =>
        request.Options.IsLegacy || (request.Type.Name == "FileUpload" && await GetTitle(request) is null)
            ? null
            : await sources.Texts.GetBinding(request.Context, "description");

    private async Task<bool> IsHiddenBecauseEmpty(Printed printed, PrintRequest request, CommonSettings settings) =>
        request.Options.HidesEmptyFields
        && printed.Content is PrintedContent.Empty
        && !await sources.Expressions.IsTrue(settings.ForceShowInSummary, request.Context);

    private async Task<bool> IsAlways(Expression? pageBreak, ComponentContext context) =>
        pageBreak is { } expression && await sources.Expressions.GetText(expression, context) == "always";

    /// <summary>The width on paper, which is wide enough for the app's small screens but not for its medium ones.</summary>
    private static int? GetWidth(GridWidths? grid) => (grid?.Sm ?? grid?.Xs)?.Columns;

    private static ComponentContext? FindChild(ComponentContext parent, string? id) =>
        parent.ChildContexts.Find(child => child.Component?.Id == id);
}
