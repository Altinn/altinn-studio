using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Altinn.App.Core.Internal.Texts;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Expressions;
using Altinn.App.Core.Models.Layout;
using Altinn.Platform.Storage.Interface.Models;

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
            FilesAnswer { IsEmpty: false } files
                when request is { IsInCell: false, Options.IsLegacy: false, Type.Name: "FileUpload" } =>
                await ShowFileTable(request, files),
            ListAnswer { IsEmpty: false } list => await ShowList(request, list),
            EntriesAnswer { IsEmpty: false } entries => await ShowEntries(request, entries),
            _ when request.IsInCell => await ShowAnswer(request, data) is { } answer
                ? new Field(Label: null, Description: null, answer)
                : null,
            _ => await ShowField(request, await ShowAnswer(request, data)),
        };
        return data is ListAnswer { IsWholeList: true }
            ? new Printed(block, PrintedContent.Presentational)
            : new Printed(block, await GetContent(request, data.IsEmpty));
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
            Kind =
                isGiven && !request.Options.IsSummary ? FieldKind.Given
                : request.Type.Name == "FileUpload" && answer is null ? FieldKind.Upload
                : FieldKind.Asked,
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

        BackendTextResource standard = request.Type.Name == "ImageUpload" ? PdfTexts.NoImage : PdfTexts.NoAnswer;
        return new NoAnswer(
            await sources.Texts.Translate(request.Overrides.EmptyFieldText, request.Context)
                ?? await sources.Texts.Get(standard)
        );
    }

    /// <summary>The answer without its label, or null when there is none.</summary>
    private async Task<Answer?> ShowAnswer(PrintRequest request, AnswerData data) =>
        data switch
        {
            WrittenAnswer { Shown: { } text } => new Value(text),
            ChosenAnswer chosen => await ShowChoices(request, chosen),
            AnswerInParts { IsEmpty: false } parts => new Value(parts.Shown),
            FilesAnswer { IsEmpty: false } files => await ShowFiles(request, files),
            PlaceAnswer place => await ShowPlace(request, place),
            TransferAnswer { Id: { } id } transfer => await ShowTransfer(transfer, id),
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

    private static async Task<Answer> ShowFiles(PrintRequest request, FilesAnswer answer)
    {
        bool isOnOneLine = request.IsInCell || request.Options is { IsLegacy: true, IsCompact: true };
        if (request.Type.Name == "ImageUpload" && !isOnOneLine)
        {
            DataElement file = answer.Files[0];
            ReadOnlyMemory<byte> data = await request.Context.DataAccessor.GetBinaryData(file);
            return new Picture(data.ToArray(), DisplayFormats.FileName(file.Filename));
        }

        return new Value(string.Join(isOnOneLine ? ", " : "\n", answer.Names));
    }

    private async Task<FileTransfer> ShowTransfer(TransferAnswer transfer, string id)
    {
        (BackendTextResource status, BackendTextResource unnamed, string severity) = transfer.Status switch
        {
            _ when transfer.IsSent => (PdfTexts.FileTransferSent, PdfTexts.SentFile, "success"),
            "UploadProcessing" => (PdfTexts.FileTransferChecking, PdfTexts.SentFile, "info"),
            "Failed" => (PdfTexts.FileTransferRejected, PdfTexts.UnsentFile, "danger"),
            _ => (PdfTexts.FileTransferNotFullySent, PdfTexts.UnsentFile, "warning"),
        };
        return new FileTransfer(
            DisplayFormats.FileName(transfer.Name) ?? await sources.Texts.Get(unnamed),
            await sources.Texts.Get(PdfTexts.FileTransferId, id),
            await sources.Texts.Get(status),
            severity
        );
    }

    private async Task<Answer?> ShowPlace(PrintRequest request, PlaceAnswer place)
    {
        MapLocation? marker = place.Location;
        if (request.IsInCell || (marker is null && request.Component.DataModelBindings.ContainsKey("simpleBinding")))
        {
            return place.Stored is null ? null : new Value(request.IsInCell ? place.Text : place.Stored);
        }

        MapSettings settings = request.GetSettings<MapSettings>();
        Map map = await sources.Maps.Print(
            marker,
            place.Drawings,
            await GetStart(settings, request.Context),
            settings.Layers,
            sources.App.Id
        );
        return marker is not { } chosen
            ? map
            : map with
            {
                Location = await sources.Texts.Get(
                    PdfTexts.SelectedLocation,
                    chosen.Latitude.ToString(CultureInfo.InvariantCulture),
                    chosen.Longitude.ToString(CultureInfo.InvariantCulture)
                ),
            };
    }

    private async Task<MapStart> GetStart(MapSettings settings, ComponentContext context)
    {
        MapStart standard = MapPrinter.Norway;
        MapLocation? center =
            await GetNumber(settings.CenterLocation?.Latitude) is { } latitude
            && await GetNumber(settings.CenterLocation?.Longitude) is { } longitude
                ? new MapLocation(latitude, longitude)
                : null;
        return new MapStart(center ?? standard.Center, settings.Zoom ?? standard.Zoom);

        async Task<double?> GetNumber(Expression? setting) =>
            setting is { } expression
            && await sources.Expressions.Evaluate(expression, context)
                is { ValueKind: JsonValueKind.Number, Number: { } number }
                ? number
                : null;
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

    private async Task<Table> ShowFileTable(PrintRequest request, FilesAnswer answer)
    {
        // An upload with options has the user choose what each file is
        bool hasTags = request.GetSettings<OptionsSettings>() is not { OptionsId: null, Options: null, Source: null };
        List<string?> headers =
        [
            await sources.Texts.Get(PdfTexts.FileName),
            await sources.Texts.Get(PdfTexts.FileSize),
        ];
        if (hasTags)
        {
            headers.Add(await sources.Texts.GetBinding(request.Context, "tagTitle"));
        }

        List<TableRow> rows = [Cells.Header(headers)];
        foreach (DataElement file in answer.Files)
        {
            List<TableCell> cells =
            [
                new([new Attachment(DisplayFormats.FileName(file.Filename) ?? "") { IsLink = true }]),
                Cells.Value(DisplayFormats.FileSize(file.Size, decimals: 2, sources.Texts.Language)),
            ];
            if (hasTags)
            {
                ChosenAnswer tag = await answers.ReadChoice(request, file.Tags?.FirstOrDefault());
                bool isShown = tag.Options is [{ IsFilteredOut: false }];
                cells.Add(Cells.Text(isShown ? GetLabel(request, tag.Options[0]) : null));
            }

            rows.Add(new TableRow(cells));
        }

        return await ShowTable(request, TableKind.Files, rows);
    }

    private async Task<Printed> PrintAttachmentList(PrintRequest request)
    {
        AttachmentListSettings settings = request.GetSettings<AttachmentListSettings>();
        Dictionary<string, DataType> types = sources.App.DataTypes.ToDictionary(type => type.Id);
        string? taskId = request.Context.DataAccessor.Instance.Process?.CurrentTask?.ElementId;
        List<(DataElement File, string? Group)> files = [];
        foreach (DataElement file in await sources.Rights.GetReadableElements())
        {
            DataType? type = types.GetValueOrDefault(file.DataType);
            if (IsListed(file, type, settings.DataTypeIds ?? [], taskId))
            {
                string? group = settings.GroupByDataTypeGrouping ? type?.Grouping : null;
                files.Add((file, await sources.Texts.Translate(group, request.Context)));
            }
        }

        // Files without a group are below the title of the list, before the groups
        List<Block> blocks = [];
        foreach (IGrouping<string?, DataElement> group in files.GroupBy(file => file.Group, file => file.File))
        {
            List<Block> attachments = [];
            foreach (DataElement file in AnswerReader.SortByName(group))
            {
                string name = DisplayFormats.FileName(file.Filename) ?? "";
                string? description = settings.ShowDataTypeDescriptions
                    ? types.GetValueOrDefault(file.DataType)?.Description?.GetValueOrDefault(sources.Texts.Language)
                    : null;
                description = await sources.Texts.Translate(description, request.Context);
                attachments.Add(
                    new Attachment(description is null ? name : $"{description} – {name}") { IsLink = settings.Links }
                );
            }

            if (group.Key is null)
            {
                blocks.InsertRange(0, attachments);
            }
            else
            {
                blocks.Add(new Group(attachments) { Title = group.Key, TitleLevel = 3 });
            }
        }

        return Printed.Presentational(new Group(blocks) { Title = await GetTitle(request), TitleLevel = 2 });
    }

    private static bool IsListed(DataElement file, DataType? type, IReadOnlyList<string> chosen, string? taskId)
    {
        const string all = "include-all";
        const string fromTask = "from-task";
        if (string.IsNullOrEmpty(file.Filename))
        {
            return false;
        }

        if (file.DataType == PdfService.PdfElementType)
        {
            return chosen.Contains(file.DataType) || chosen.Contains(all);
        }

        return type is not null
            && !IsForTheAppOnly(type)
            && (
                chosen.Count == 0
                || chosen.Contains(all)
                || chosen.Contains(type.Id)
                || (chosen.Contains(fromTask) && taskId is not null && type.TaskIds?.Contains(taskId) is true)
            );
    }

    /// <summary>Whether the app keeps what it has of the type to itself: form data, and files that only it can write.</summary>
    private static bool IsForTheAppOnly(DataType type) =>
        type.AppLogic is not null
        || type.AllowedContributors?.Contains("app:owned") is true
#pragma warning disable CS0618 // Storage still accepts the old spelling
        || type.AllowedContributers?.Contains("app:owned") is true;
#pragma warning restore CS0618

    private async Task<Table> ShowList(PrintRequest request, ListAnswer list)
    {
        ListSettings settings = request.GetSettings<ListSettings>();
        IEnumerable<TableRow> rows = list.Rows.Select(row => new TableRow([
            .. settings.TableHeaders.Keys.Select(column => Cells.Value(row[column])),
        ]));
        return await ShowTable(
            request,
            TableKind.Standard,
            [await ShowHeader(request, settings.TableHeaders.Values), .. rows],
            [
                .. settings.TableHeaders.Keys.Select(column =>
                    Widths.GetShare(settings.TableColumns?.GetValueOrDefault(column)?.Width)
                ),
            ]
        );
    }

    /// <summary>The entries of a subform: a table of them, or everything in each of them on a page of its own.</summary>
    private async Task<Block> ShowEntries(PrintRequest request, EntriesAnswer answer)
    {
        SubformSettings settings = request.GetSettings<SubformSettings>();
        return request.Options.IsSummary && request.Overrides.Display != "table"
            ? await ShowEachEntry(request, settings, answer)
            : await ShowEntryTable(request, settings, answer);
    }

    private async Task<Group> ShowEachEntry(PrintRequest request, SubformSettings settings, EntriesAnswer answer)
    {
        string? title = await GetTitle(request);
        List<Block> blocks = [];
        foreach (DataElementIdentifier id in answer.Entries)
        {
            PrintScope entry = await OpenEntry(id, settings, request.Scope);
            string? name = settings.EntryDisplayName is { } expression
                ? await sources.Expressions.GetText(expression, InEntry(entry, request.Context))
                : null;
            Printed pages = await PrintPages(entry.PageOrder, entry, request.Options, isFramed: false);
            var content = new Group(Printed.Blocks([pages]))
            {
                Title = name is null ? null : PrintTexts.Escape(name),
                TitleLevel = 2,
            };
            blocks.Add(new Group(title is null ? [content] : [new Text(title), content]) { BreakBefore = true });
        }

        return new Group(blocks);
    }

    private async Task<Table> ShowEntryTable(PrintRequest request, SubformSettings settings, EntriesAnswer answer)
    {
        List<TableRow> rows = [await ShowHeader(request, settings.TableColumns.Select(column => column.HeaderContent))];
        foreach (DataElementIdentifier id in answer.Entries)
        {
            ComponentContext entry = InEntry(await OpenEntry(id, settings, request.Scope), request.Context);
            List<TableCell> cells = [];
            foreach (SubformCellSettings cell in settings.TableColumns.Select(column => column.CellContent))
            {
                string? value = cell switch
                {
                    { Query: { } path } => await ComponentValues.Get(new ModelBinding { Field = path }, entry),
                    { Value: { } expression } => await sources.Expressions.GetText(expression, entry),
                    _ => null,
                };
                cells.Add(
                    value is null
                        ? Cells.Text(await sources.Texts.Translate(cell.Default, request.Context))
                        : Cells.Value(value)
                );
            }

            rows.Add(new TableRow(cells));
        }

        return await ShowTable(request, TableKind.Subform, rows);
    }

    private async Task<PrintScope> OpenEntry(DataElementIdentifier entry, SubformSettings settings, PrintScope task) =>
        await scopes.GetEntry(settings.LayoutSet, entry, task)
        ?? throw new UnreachableException("The entries are found from the settings in the same folder.");

    /// <summary>The Subform component, seen from the data of one of its entries.</summary>
    private static ComponentContext InEntry(PrintScope entry, ComponentContext subform) =>
        new(entry.Data, subform.Component, rowIndices: null, entry.Entry);

    /// <param name="request">The component that has the table.</param>
    /// <param name="keys">The texts of the columns, or their keys.</param>
    private async Task<TableRow> ShowHeader(PrintRequest request, IEnumerable<string> keys)
    {
        List<string?> texts = [];
        foreach (string key in keys)
        {
            texts.Add(await sources.Texts.Translate(key, request.Context));
        }

        return Cells.Header(texts);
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
        bool isRequired =
            settings.MinCount > 0
            || (
                settings.MinNumberOfAttachments is { } files
                && await sources.Expressions.Evaluate(files, component.Context)
                    is { ValueKind: JsonValueKind.Number, Number: > 0 }
            )
            || await sources.Expressions.IsRequired(component.Context);
        return isRequired ? PrintedContent.Answered : PrintedContent.Empty;
    }
}
