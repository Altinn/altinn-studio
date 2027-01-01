using Altinn.App.Core.Internal.Texts;
using Altinn.App.Core.Models.Expressions;

namespace Altinn.App.Core.Internal.Pdf.Content;

// How answers are shown: in a field with a label, or alone in a table cell
internal sealed partial class ComponentPrinter
{
    /// <summary>The app's own summaries have a line for each choice from this length, unless the layout says.</summary>
    private const int LongestLineOfChoices = 75;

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
            AnswerInParts parts
                when !request.IsInCell && request is not { Options.IsLegacy: true, Type.Name: "Address" } =>
                await ShowParts(request, parts),
            _ when request.IsInCell => await ShowAnswer(request, data) is { } answer
                ? new Field(Label: null, Description: null, answer)
                : null,
            _ => await ShowField(request, await ShowAnswer(request, data)),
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
    private async Task<Answer?> ShowAnswer(PrintRequest request, AnswerData data) =>
        data switch
        {
            WrittenAnswer { Shown: { } text } => new Value(text),
            ChosenAnswer chosen => await ShowChoices(request, chosen),
            AnswerInParts { IsEmpty: false } parts => new Value(parts.Shown),
            _ => null,
        };

    private async Task<Answer?> ShowChoices(PrintRequest request, ChosenAnswer chosen)
    {
        SummaryOptions options = request.Options;
        bool isInForm = !options.IsSummary;
        bool isWithoutLabel = chosen.Options is [{ Label: null, IsUnknown: false }];
        // Only the form has every choice. Elsewhere, a checkbox that is alone is shown when it has no label, since its value,
        // such as "true", says less than the box does.
        bool hasBoxes = request.Type.Name is "Checkboxes" or "RadioButtons" && isInForm;
        if (
            (hasBoxes || (request.Type.Name is "Checkboxes" && isWithoutLabel))
            && await ShowEveryChoice(request, chosen) is { } every
            && (every.Items is [{ Content: "" }] || (isInForm && !request.IsInCell))
        )
        {
            return every;
        }

        if (chosen is { IsSingle: true, Options: [{ Label: null } only] })
        {
            LogIfUnknown(request, only);
            return new Value(only.Value);
        }

        List<string> labels = [.. chosen.Options.Select(option => GetLabel(request, option))];
        string all = string.Join(", ", labels);
        bool isList = options switch
        {
            _ when chosen.IsSingle || request.IsInCell || isInForm || options.IsCompact is true => false,
            { IsLegacy: true } => true,
            _ => request.Overrides.DisplayType is { } type ? type == "list" : all.Length >= LongestLineOfChoices,
        };
        return labels.Count == 0 ? null
            : isList ? new LabelList(labels)
            : new Label(all);
    }

    /// <summary>
    /// Every option, since what the user has not chosen can matter too, or null when it is not known what the options are.
    /// </summary>
    private async Task<Choices?> ShowEveryChoice(PrintRequest request, ChosenAnswer chosen)
    {
        const int mostInRow = 2;
        OptionsSettings settings = request.GetSettings<OptionsSettings>();
        List<(string Value, string Label)> options = await sources.Options.GetOffered(settings, request.Context);
        if (options.Count == 0)
        {
            return null;
        }

        List<ChosenOption> others = [.. chosen.Options.Where(option => option.IsUnknown)];
        // Only a box that is alone can do without a text, since the title then says what it is for
        bool isAlone = options.Count + others.Count == 1;
        List<Choice> choices = [];
        foreach ((string value, string label) in options)
        {
            bool isChosen = chosen.Options.Any(option => option.Value == value);
            bool needsText = isChosen && label.Length == 0 && !isAlone;
            choices.Add(new Choice(needsText ? PrintTexts.Escape(value) : label, isChosen));
        }

        choices.AddRange(others.Select(option => new Choice(GetLabel(request, option), IsChosen: true)));
        return new Choices(choices)
        {
            IsSingle = request.Type.Name == "RadioButtons",
            IsRow = settings.Layout is null ? choices.Count <= mostInRow : settings.Layout == "row",
            ChosenAlt = await sources.Texts.Get(BuiltInTextResources.PdfChosen),
            NotChosenAlt = await sources.Texts.Get(BuiltInTextResources.PdfNotChosen),
        };
    }

    /// <summary>The label of a choice, or its value when it has none.</summary>
    private string GetLabel(PlacedComponent component, ChosenOption option)
    {
        LogIfUnknown(component, option);
        return option.Label ?? PrintTexts.Escape(option.Value);
    }

    private void LogIfUnknown(PlacedComponent component, ChosenOption option)
    {
        if (option.IsUnknown)
        {
            sources.Options.LogUnknownChoice(component.Context);
        }
    }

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

    private async Task<Printed> PrintLikert(PrintRequest request)
    {
        List<Printed> questions = [];
        List<ComponentContext> rows = await ComponentValues.GetRows(
            request.Component.DataModelBindings["questions"],
            request.Context
        );
        foreach (ComponentContext context in rows.Take(request.GetSettings<LikertSettings>().GetRows()))
        {
            PrintRequest row = request with { Context = context };
            ChosenAnswer answer = await answers.ReadChoice(row, await row.GetBound("answer"));
            string? question = await sources.Texts.GetBinding(context, "questions");
            Field field = await ShowField(row, question, description: null, await ShowChoices(row, answer));
            questions.Add(new Printed(field, await GetContent(row, answer.IsEmpty)));
        }

        string? title = await GetTitle(request);
        string? description = await GetDescription(request);
        return Printed.Container(questions, blocks => new Group(blocks) { Title = title, Description = description });
    }

    /// <summary>A table with the component's title.</summary>
    private async Task<Table> ShowTable(
        PrintRequest request,
        TableKind kind,
        List<TableRow> rows,
        IReadOnlyList<double?>? widths = null
    ) =>
        new(kind, rows)
        {
            Title = await GetTitle(request),
            Description = await GetDescription(request),
            Widths = widths,
        };

    private async Task<PrintedContent> GetContent(PlacedComponent component, bool isEmpty)
    {
        if (!isEmpty)
        {
            return PrintedContent.Answered;
        }

        CommonSettings settings = component.GetSettings<CommonSettings>();
        bool isRequired = settings.MinCount > 0 || await sources.Expressions.IsRequired(component.Context);
        return isRequired ? PrintedContent.Answered : PrintedContent.Empty;
    }
}
