using Altinn.App.Core.Models.Expressions;

namespace Altinn.App.Core.Internal.Pdf.Content;

/// <summary>
/// Turns components into the blocks that show them. The automatic PDF and a PDF layout print components the same way,
/// apart from their <see cref="SummaryOptions"/>.
/// </summary>
internal sealed partial class ComponentPrinter(PrintSources sources, AnswerReader answers)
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
            Printed printed = await PrintVisible(request);
            if (printed.Block is not { } block)
            {
                return printed with { Block = null };
            }

            return printed with
            {
                Block = block with
                {
                    Width = GetWidth(settings.Grid) ?? block.Width,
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
            ComponentKind.LayoutOnly => !request.Options.IsSummary,
            _ => true,
        };

    /// <summary>Whether the user has not seen the component, or the PDF is not to have it.</summary>
    private async Task<bool> IsHidden(PrintRequest request)
    {
        return request.Scope.IsExcluded(request.Component) || await sources.Expressions.IsHidden(request.Context);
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
            "Audio" or "Video" => PrintText(await sources.Texts.GetBinding(request.Context, "altText")),
            "Divider" => Printed.Presentational(new Divider()),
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
            "Link" => Printed.Presentational(
                new Link(title ?? "", await sources.Texts.GetBinding(request.Context, "target") ?? "")
            ),
            // Apps use one without a text to move the components beside it to the right
            "Paragraph" => PrintText(title ?? (TakesRoomBesideOthers(request) ? "" : null)),
            _ => throw Refuse(request, "There is no such type."),
        };
    }

    private static Printed PrintText(string? text) =>
        text is null ? Printed.Nothing : Printed.Presentational(new Text(text));

    private static bool TakesRoomBesideOthers(PrintRequest request) =>
        GetWidth(request.GetSettings<CommonSettings>().Grid) is < GridWidth.Full;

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

        return await sources.Texts.GetBinding(request.Context, "summaryTitle", "title");
    }

    /// <summary>
    /// The help text of the component.
    /// </summary>
    private async Task<string?> GetDescription(PrintRequest request) =>
        await sources.Texts.GetBinding(request.Context, "description");

    private async Task<bool> IsAlways(Expression? pageBreak, ComponentContext context) =>
        pageBreak is { } expression && await sources.Expressions.GetText(expression, context) == "always";

    /// <summary>The width on paper, which is wide enough for the app's small screens but not for its medium ones.</summary>
    private static int? GetWidth(GridWidths? grid) => (grid?.Sm ?? grid?.Xs)?.Columns;
}
