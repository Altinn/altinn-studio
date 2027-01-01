using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Texts;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Expressions;
using Altinn.App.Core.Models.Layout;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Internal.Pdf.Content;

/// <summary>
/// Reads what components hold. It reads no titles, since a title can ask for the answer in the component that it belongs to.
/// </summary>
internal sealed class AnswerReader(PrintSources sources)
{
    private static readonly StringComparer _fileNameOrder = StringComparer.Create(
        CultureInfo.InvariantCulture,
        CompareOptions.NumericOrdering
    );

    /// <summary>What a component of a type that has answers holds.</summary>
    public async Task<AnswerData> Read(PlacedComponent component) =>
        component.Type.Name switch
        {
            "Address" => await ReadAddress(component),
            "BrokerFileTransfer" => new TransferAnswer(
                await component.GetBound("fileTransferId"),
                await component.GetBound("fileName"),
                await component.GetBound("fileTransferStatus")
            ),
            "Checkboxes" or "MultipleSelect" => await ReadChoices(component),
            "Custom" => new WrittenAnswer(await JoinBound(component, ", ")),
            "Date" or "Datepicker" => ReadDate(component, await ReadValue(component)),
            "Dropdown" or "LikertItem" or "Option" or "RadioButtons" => await ReadChoice(
                component,
                await ReadValue(component)
            ),
            "FileUpload" or "ImageUpload" => new FilesAnswer(await ReadFiles(component)),
            "Input" or "Number" => await ReadNumberOrText(component, await ReadValue(component)),
            "List" => await ReadList(component, component.GetSettings<ListSettings>()),
            "Map" => await ReadPlace(component),
            "OrganizationLookup" => await ReadOrganization(component),
            "PersonLookup" => await ReadPerson(component),
            "Subform" => new EntriesAnswer(await ReadEntries(component)),
            "Text" or "TextArea" or "TimePicker" => new WrittenAnswer(await ReadValue(component)),
            _ => throw new UnreachableException($"Nothing reads the answers in {component.Type.Name}."),
        };

    /// <summary>The option that a stored value is the choice of.</summary>
    public async Task<ChosenAnswer> ReadChoice(PlacedComponent component, string? value) =>
        new(value is null ? [] : [await FindOption(component, value)], IsSingle: true);

    /// <summary>The value that the layout gives, or else the one in the form data.</summary>
    private async Task<string?> ReadValue(PlacedComponent component)
    {
        if (component.Type.Kind is not ComponentKind.Given)
        {
            return await component.GetBound();
        }

        return component.GetSettings<ValueSettings>().Value is { } value
            ? await sources.Expressions.GetText(value, component.Context)
            : null;
    }

    private WrittenAnswer ReadDate(PlacedComponent component, string? value)
    {
        string? format = component.GetSettings<DateSettings>().Format;
        string language = sources.Texts.Language;
        return value is null
            ? new WrittenAnswer(null)
            : new WrittenAnswer(
                DisplayFormats.Date(value, format, language),
                DisplayFormats.DateInForm(value, format, language)
            );
    }

    private async Task<WrittenAnswer> ReadNumberOrText(PlacedComponent component, string? value)
    {
        if (value is null)
        {
            return new WrittenAnswer(null);
        }

        NumberFormatting? formatting = component.GetSettings<NumberSettings>().Formatting;
        if (formatting is not null)
        {
            value = (
                await NumberFormat.Create(formatting, sources.Texts.Language, sources.Expressions, component.Context)
            ).Format(value);
        }

        bool hasUnit =
            formatting
            is { Currency: not null }
                or { Unit: not null }
                or { Number: { Prefix: not null } or { Suffix: not null } };
        // Conditions compare the number alone
        return new WrittenAnswer(hasUnit ? value : await AddUnit(component.Context, value), value);
    }

    /// <summary>The value with the texts that the form has in boxes before and after the field, such as "kr".</summary>
    private async Task<string> AddUnit(ComponentContext context, string value)
    {
        const char space = '\u00a0';
        string before = (await sources.Texts.GetBinding(context, "prefix"))?.Trim() ?? "";
        string after = (await sources.Texts.GetBinding(context, "suffix"))?.Trim() ?? "";
        // The + of a country code belongs to the number
        before += before.Length > 0 && char.IsLetterOrDigit(before[^1]) ? space : "";
        return before + value + (after.Length > 0 ? space + after : "");
    }

    private async Task<ChosenAnswer> ReadChoices(PlacedComponent component)
    {
        List<ChosenOption> chosen = [];
        foreach (string value in (await ReadChosenValues(component)).Distinct())
        {
            ChosenOption option = await FindOption(component, value);
            if (!option.IsFilteredOut)
            {
                chosen.Add(option);
            }
        }

        return new ChosenAnswer(chosen, IsSingle: false);
    }

    private async Task<IReadOnlyList<string>> ReadChosenValues(PlacedComponent component)
    {
        if (component.Component.DataModelBindings.ContainsKey("group"))
        {
            List<string> values = [];
            foreach (ComponentContext row in component.Context.ChildContexts)
            {
                // A table can show the component although it is hidden, but a row that is not checked is no choice
                if (!await sources.Expressions.IsHiddenItself(row) && await ComponentValues.GetBound(row) is { } value)
                {
                    values.Add(value);
                }
            }

            return values;
        }

        if (await component.GetBound() is not { } all)
        {
            return [];
        }

        // The app's code can set a boolean to false, which is a box that is not ticked unless there is an option for it
        bool isNotTicked =
            await ComponentValues.IsFalse(component.Context) && (await FindOption(component, all)).IsUnknown;
        return isNotTicked ? [] : all.Split(',', StringSplitOptions.RemoveEmptyEntries);
    }

    private async Task<ChosenOption> FindOption(PlacedComponent component, string value) =>
        await sources.Options.Find(value, component.GetSettings<OptionsSettings>(), component.Context);

    private static async Task<AnswerInParts> ReadAddress(PlacedComponent component)
    {
        bool isSimplified = component.GetSettings<AddressSettings>().Simplified;
        List<AnswerPart> parts = [await ReadPart(component, "address", PdfTexts.Address)];
        if (!isSimplified)
        {
            parts.Add(await ReadPart(component, "careOf", PdfTexts.CareOf));
        }

        parts.Add(await ReadPart(component, "zipCode", PdfTexts.ZipCode));
        parts.Add(await ReadPart(component, "postPlace", PdfTexts.PostPlace));
        if (!isSimplified)
        {
            parts.Add(await ReadPart(component, "houseNumber", PdfTexts.HouseNumber));
        }

        return new AnswerInParts(parts, await JoinBound(component, " ") ?? "");
    }

    private static async Task<AnswerInParts> ReadOrganization(PlacedComponent component)
    {
        AnswerPart number = await ReadPart(component, "orgnr", PdfTexts.OrganizationNumber);
        AnswerPart name = await ReadPart(component, "name", PdfTexts.OrganizationName);
        return new AnswerInParts(
            name.Value is null ? [number] : [number, name],
            await JoinBound(component, ", ") ?? ""
        );
    }

    private static async Task<AnswerInParts> ReadPerson(PlacedComponent component)
    {
        string? number = await component.GetBound("ssn");
        string? hiddenNumber = number is { Length: > 5 } ? $"{number[..^5]} *****" : number;
        string? name =
            await component.GetBound("fullName")
            ?? await JoinBound(component, " ", "firstName", "middleName", "lastName");
        List<AnswerPart> parts = [new("ssn", PdfTexts.PersonNumber, hiddenNumber)];
        // An app that does not store the name has not asked for it either
        if (component.Component.DataModelBindings.Keys.Any(binding => binding != "ssn"))
        {
            parts.Add(new AnswerPart("fullName", PdfTexts.PersonName, name));
        }

        return new AnswerInParts(parts, Join(number, name)) { Shown = Join(hiddenNumber, name) };

        static string Join(params string?[] values) => string.Join(", ", values.OfType<string>());
    }

    private static async Task<AnswerPart> ReadPart(
        PlacedComponent component,
        string binding,
        BackendTextResource label
    ) => new(binding, label, await component.GetBound(binding));

    /// <summary>The values of the bindings, or of all that the component has, or null when they are all empty.</summary>
    private static async Task<string?> JoinBound(PlacedComponent component, string separator, params string[] bindings)
    {
        List<string> values = [];
        foreach (string binding in bindings.Length > 0 ? bindings : component.Component.DataModelBindings.Keys)
        {
            if (await component.GetBound(binding) is { } value)
            {
                values.Add(value);
            }
        }

        return values.Count > 0 ? string.Join(separator, values) : null;
    }

    private async Task<List<DataElement>> ReadFiles(PlacedComponent component)
    {
        IReadOnlyList<DataElement> elements = await sources.Rights.GetReadableElements();
        List<string>? ids = await ReadFileIds(component);
        return SortByName(
            elements.Where(element =>
                element.DataType == component.Component.Id && ids?.Contains(element.Id) is not false
            )
        );
    }

    /// <summary>In the order the app shows files, where "file 2" comes before "file 10".</summary>
    public static List<DataElement> SortByName(IEnumerable<DataElement> files) =>
        [.. files.OrderBy(file => file.Filename, _fileNameOrder)];

    /// <summary>
    /// The files of an upload that is bound to the data model, as one in a repeating group is, since its rows share
    /// the data type. Null when it is not bound.
    /// </summary>
    private static async Task<List<string>?> ReadFileIds(PlacedComponent component)
    {
        ComponentContext context = component.Context;
        IReadOnlyDictionary<string, ModelBinding> bindings = component.Component.DataModelBindings;
        if (bindings.TryGetValue("list", out ModelBinding list))
        {
            object? ids = await context.State.GetModelData(
                list,
                context.DataElementIdentifier,
                context.State.GetRowIndicesAround(list, context, out _)
            );
            return [.. ids as IEnumerable<string> ?? []];
        }

        if (!bindings.ContainsKey("simpleBinding"))
        {
            return null;
        }

        return await component.GetBound() is { } id ? [id] : [];
    }

    private async Task<List<DataElementIdentifier>> ReadEntries(PlacedComponent component)
    {
        string? dataType = sources.GetDataType(component.GetSettings<SubformSettings>().LayoutSet);
        return
        [
            .. (await sources.Rights.GetReadableElements())
                .Where(element => element.DataType == dataType)
                .Select(element => new DataElementIdentifier(element)),
        ];
    }

    private async Task<AnswerData> ReadList(PlacedComponent component, ListSettings settings)
    {
        IReadOnlyDictionary<string, ModelBinding> bindings = component.Component.DataModelBindings;
        if (bindings.Count == 0)
        {
            return new ListAnswer(await ReadWholeList(settings, component.Context), IsWholeList: true);
        }

        if (!bindings.TryGetValue("group", out ModelBinding group))
        {
            return new WrittenAnswer(settings.SummaryBinding is { } column ? await component.GetBound(column) : null);
        }

        List<IReadOnlyDictionary<string, string?>> rows = [];
        foreach (ComponentContext row in await ComponentValues.GetRows(group, component.Context))
        {
            // A row that is no longer chosen can stay in the data, marked as not chosen
            if (bindings.ContainsKey("checked") && await ComponentValues.GetBound(row, "checked") != "true")
            {
                continue;
            }

            Dictionary<string, string?> values = [];
            foreach (string column in settings.TableHeaders.Keys)
            {
                values.Add(column, await ComponentValues.GetBound(row, column));
            }

            rows.Add(values);
        }

        return new ListAnswer(rows, IsWholeList: false);
    }

    private async Task<List<IReadOnlyDictionary<string, string?>>> ReadWholeList(
        ListSettings settings,
        ComponentContext context
    )
    {
        Dictionary<string, string> parameters = await sources.Options.GetParameters(settings.QueryParameters, context);
        if (settings.Pagination is { } pagination)
        {
            // The names the app's own list request uses
            parameters["size"] = JsonSerializer.Serialize(pagination.Default);
            parameters["page"] = "0";
        }

        string id =
            settings.DataListId ?? throw new ApplicationConfigException("A List without choices has no dataListId.");
        string language = sources.Texts.Language;
        DataList list = settings.Secure
            ? await sources.Lists.GetDataList(
                new InstanceIdentifier(context.DataAccessor.Instance),
                id,
                language,
                parameters
            )
            : await sources.Lists.GetDataList(id, language, parameters);
        // There are no items when the app does not have the list
        IEnumerable<object> items = list.ListItems ?? [];
        return
        [
            .. items
                .Select(item => JsonSerializer.SerializeToElement(item, JsonSerializerOptions.Web))
                .Select(item =>
                    settings.TableHeaders.Keys.ToDictionary(
                        column => column,
                        column => item.TryGetProperty(column, out JsonElement value) ? value.ToString() : null
                    )
                ),
        ];
    }

    private static async Task<PlaceAnswer> ReadPlace(PlacedComponent component)
    {
        string? stored = await component.GetBound();
        // A map that the user chooses a place on is not shown until they have
        bool isShown = stored is not null || !component.Component.DataModelBindings.ContainsKey("simpleBinding");
        return new PlaceAnswer(stored, isShown ? await ReadDrawings(component) : []);
    }

    private static async Task<List<MapDrawing>> ReadDrawings(PlacedComponent component)
    {
        IReadOnlyDictionary<string, ModelBinding> bindings = component.Component.DataModelBindings;
        if (!bindings.TryGetValue("geometries", out ModelBinding list))
        {
            return [];
        }

        bool isWkt = component.GetSettings<MapSettings>().GeometryType == "WKT";
        List<MapDrawing> drawings = [];
        foreach (ComponentContext row in await ComponentValues.GetRows(list, component.Context))
        {
            bool isHidden = await Get("geometryIsHidden", "isHidden", row) == "true";
            if (!isHidden && await Get("geometryData", "data", row) is { } data)
            {
                drawings.Add(new MapDrawing(MapGeometry.Parse(data, isWkt), await Get("geometryLabel", "label", row)));
            }
        }

        return drawings;

        // A binding of its own, or a property that each row usually has
        Task<string?> Get(string binding, string property, ComponentContext row) =>
            bindings.ContainsKey(binding)
                ? ComponentValues.GetBound(row, binding)
                : ComponentValues.Get(list with { Field = $"{list.Field}.{property}" }, row);
    }
}
