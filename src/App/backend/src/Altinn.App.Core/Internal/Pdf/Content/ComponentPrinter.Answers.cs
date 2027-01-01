namespace Altinn.App.Core.Internal.Pdf.Content;

// How answers are shown
internal sealed partial class ComponentPrinter
{
    private async Task<Printed> PrintAnswer(PrintRequest request)
    {
        if (request.Type.Name == "Custom")
        {
            _customComponents.Add(request.Component.Id);
            return Printed.Nothing;
        }

        AnswerData data = await answers.Read(request);
        Block? block = data switch
        {
            // The older Summary has an address in one text
            AnswerInParts parts when request is not { Options.IsLegacy: true, Type.Name: "Address" } => await ShowParts(
                request,
                parts
            ),
            _ => await ShowField(request, ShowAnswer(data)),
        };
        return new Printed(block, await GetContent(request, data.IsEmpty));
    }

    /// <summary>The answer with the component's label.</summary>
    private async Task<Field> ShowField(PrintRequest request, Answer? answer) =>
        await ShowField(request, await GetTitle(request), await GetDescription(request), answer);

    /// <summary>The answer with a label, or a text that says there is none.</summary>
    private async Task<Field> ShowField(PrintRequest request, string? label, string? description, Answer? answer)
    {
        bool isGiven = request.Type.Kind is ComponentKind.Given;
        return new Field(label, description, answer ?? await ShowNoAnswer(request))
        {
            Kind = isGiven && !request.Options.IsSummary ? FieldKind.Given : FieldKind.Asked,
            LabelPlacement = isGiven ? GetLabelPlacement(request) : null,
        };
    }

    /// <summary>
    /// In the form, a value that the layout gives is beside its label. In a summary, it is only on the same line when the
    /// layout says so for the component, and nothing about the summary.
    /// </summary>
    private static LabelPlacement? GetLabelPlacement(PrintRequest request)
    {
        string? direction = request.GetSettings<ValueSettings>().Direction;
        if (!request.Options.IsSummary)
        {
            return direction is null or "horizontal" ? LabelPlacement.Beside : null;
        }

        return direction == "horizontal" && request.Options.IsCompact is null ? LabelPlacement.SameLine : null;
    }

    private async Task<Answer> ShowNoAnswer(PrintRequest request)
    {
        // The user has not been asked for a value that the layout gives, so nothing says that it is missing
        if (request.Type.Kind is ComponentKind.Given && !request.Options.IsSummary)
        {
            return new Value("");
        }

        return new NoAnswer(
            await sources.Texts.Translate(request.Overrides.EmptyFieldText, request.Context)
                ?? await sources.Texts.Get(PdfTexts.NoAnswer)
        );
    }

    /// <summary>The answer without its label, or null when there is none.</summary>
    private static Answer? ShowAnswer(AnswerData data) =>
        data switch
        {
            WrittenAnswer { Shown: { } text } => new Value(text),
            AnswerInParts { IsEmpty: false } parts => new Value(parts.Shown),
            _ => null,
        };

    /// <summary>A field for each part, below the component's title. An address has it as the label of its first part.</summary>
    private async Task<Group> ShowParts(PrintRequest request, AnswerInParts answer)
    {
        List<Block> fields = [];
        foreach (AnswerPart part in answer.Parts)
        {
            string label =
                await sources.Texts.GetBinding(request.Context, part.Binding + "Title")
                ?? await sources.Texts.Get(part.Label);
            Answer? value = part.Value is { } text ? new Value(text) : null;
            Field field = await ShowField(request, label, description: null, value);
            fields.Add(
                field with
                {
                    Width = part.Binding switch
                    {
                        // The text that says there is no answer takes more room than a postcode
                        "zipCode" => value is null ? 5 : 2,
                        "postPlace" or "houseNumber" => 5,
                        _ => null,
                    },
                }
            );
        }

        string? title = await GetTitle(request);
        string? description = await GetDescription(request);
        if (request.Type.Name == "Address" && fields[0] is Field first)
        {
            fields[0] = first with { Label = title ?? first.Label, Description = description };
            return new Group(fields);
        }

        return new Group(fields)
        {
            Title = title,
            TitleLevel = 2,
            Description = description,
        };
    }

    private async Task<PrintedContent> GetContent(PlacedComponent component, bool isEmpty)
    {
        if (!isEmpty)
        {
            return PrintedContent.Answered;
        }

        return await sources.Expressions.IsRequired(component.Context) ? PrintedContent.Answered : PrintedContent.Empty;
    }
}
