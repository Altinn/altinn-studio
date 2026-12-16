using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Parses the components of a <see cref="FormsLayoutDocument"/> as the app frontend of a v8 app reads them. A
/// component either parses into a valid <see cref="V8LayoutComponent"/> or gives an <see cref="AppFileProblem"/>, and
/// one that does not parse does not keep the others from being parsed.
/// </summary>
/// <remarks>
/// Every component has an id and a type. What else it has depends on its type, so a component of a type that is known
/// here parses into the record of that type, such as <see cref="V8Header"/>.
/// </remarks>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class V8LayoutParser
{
    internal const string IdName = "id";
    internal const string TypeName = "type";
    internal const string SizeName = "size";
    internal const string TimeStampName = "timeStamp";
    internal const string FormatName = "format";
    internal const string GridName = "grid";
    internal const string XlName = "xl";
    internal const string ShowBackButtonName = "showBackButton";
    internal const string SaveWhileTypingName = "saveWhileTyping";
    internal const string DataModelBindingsName = "dataModelBindings";
    internal const string TextResourceBindingsName = "textResourceBindings";
    internal const string ShowValidationsName = "showValidations";
    internal const string ValidateOnSaveRowName = "validateOnSaveRow";
    internal const string ValidateOnNextName = "validateOnNext";
    internal const string ValidateOnPreviousName = "validateOnPrevious";
    internal const string ValidateOnForwardName = "validateOnForward";
    internal const string ValidateOnBackwardName = "validateOnBackward";
    internal const string ValidationOnNavigationName = "validationOnNavigation";
    internal const string ActionsName = "actions";
    internal const string ValidationName = "validation";
    internal const string PageName = "page";
    internal const string ShowName = "show";
    internal const string SourceName = "source";
    internal const string OptionsIdName = "optionsId";
    internal const string OptionsName = "options";
    internal const string SecureName = "secure";
    internal const string AutocompleteName = "autocomplete";
    internal const string HiddenName = "hidden";
    internal const string HiddenRowName = "hiddenRow";
    internal const string RemoveWhenHiddenName = "removeWhenHidden";
    internal const string CheckedName = "checked";
    internal const string ChildrenName = "children";
    internal const string MaxCountName = "maxCount";
    internal const string OverridesName = "overrides";
    internal const string IsCompactName = "isCompact";
    internal const string ComponentTypeName = "componentType";
    internal const string LabelSettingsName = "labelSettings";
    internal const string OptionalIndicatorName = "optionalIndicator";
    internal const string RequiredName = "required";
    internal const string ReadOnlyName = "readOnly";
    internal const string MinNumberOfAttachmentsName = "minNumberOfAttachments";
    internal const string MinCountName = "minCount";
    internal const string ModeName = "mode";
    internal const string MappingName = "mapping";
    internal const string QueryParametersName = "queryParameters";
    internal const string LayoutSetName = "layoutSet";
    internal const string RefetchDependenciesName = "refetchDependencies";
    internal const string BindingToShowInSummaryName = "bindingToShowInSummary";
    internal const string SummaryBindingName = "summaryBinding";
    internal const string RenderAsSummaryName = "renderAsSummary";
    internal const string ForceShowInSummaryName = "forceShowInSummary";
    internal const string FieldName = "field";
    internal const string DataTypeName = "dataType";
    internal const string SimpleBindingName = "simpleBinding";
    internal const string ValueName = "value";
    internal const string TargetName = "target";
    internal const string TaskIdName = "taskId";
    internal const string ComponentRefName = "componentRef";
    internal const string ExcludedChildrenName = "excludedChildren";

    // Summary properties that Summary2 has no counterpart for.
    internal static readonly string[] SummaryOnlyPropertyNames = ["display", "largeGroup", "textResourceBindings"];

    // Expression functions that refer to a component or a page, with the position of the argument that names it.
    private static readonly Dictionary<string, int> _referencingFunctions = new(StringComparer.Ordinal)
    {
        ["component"] = 1,
        ["displayValue"] = 1,
        ["linkToComponent"] = 2,
        ["linkToPage"] = 2,
    };

    // The texts a summary of a component was titled with in v8.
    internal static readonly string[] SummaryTitleNames = ["summaryTitle", "summaryAccessibleTitle"];

    // The grids inside a grid, for the label, the input and the validation messages of a component. v8 does not read
    // the last, which a page written for a later app frontend can have.
    internal static readonly string[] InnerGridNames = ["labelGrid", "innerGrid", "validationGrid"];

    // The types of component with a label, which the app frontend reads labelSettings on. v8 knows two of them by an
    // older name.
    private static readonly HashSet<string> _labeledTypes = new(StringComparer.Ordinal)
    {
        "Address",
        "ButtonGroup",
        "Checkboxes",
        "Datepicker",
        "Dropdown",
        "FileUpload",
        "FileUploadWithTag",
        "Grid",
        "Input",
        "InstanceInformation",
        "Likert",
        "LikertItem",
        "List",
        "Map",
        "MultipleSelect",
        "OrganisationLookup",
        "OrganizationLookup",
        "PersonLookup",
        "RadioButtons",
        "RepeatingGroup",
        "SimpleTable",
        "TextArea",
    };

    // The types of component that v9 does not take required on: they have nothing a person fills in, or they say how
    // many items a person must add with a count of their own.
    private static readonly HashSet<string> _typesWithoutRequired = new(StringComparer.Ordinal)
    {
        "Accordion",
        "AccordionGroup",
        "ActionButton",
        "AddToList",
        "Alert",
        "AttachmentList",
        "Audio",
        "Button",
        "ButtonGroup",
        "Cards",
        "CustomButton",
        "Date",
        "Divider",
        "FileUpload",
        "FileUploadWithTag",
        "Grid",
        "Group",
        "Header",
        "Heading",
        "IFrame",
        "Image",
        "InstanceInformation",
        "InstantiationButton",
        "Link",
        "NavigationBar",
        "NavigationButtons",
        "Number",
        "Option",
        "Panel",
        "Paragraph",
        "Payment",
        "PaymentDetails",
        "PDFPreviewButton",
        "PrintButton",
        "RepeatingGroup",
        "SigneeList",
        "SimpleTable",
        "SigningActions",
        "SigningDocumentList",
        "Subform",
        "Summary",
        "Summary2",
        "Tabs",
        "Text",
        "Video",
    };

    // The types of component that v9 does not take readOnly on, since a person changes nothing in them in place.
    private static readonly HashSet<string> _typesWithoutReadOnly = new(StringComparer.Ordinal)
    {
        "AddToList",
        "List",
        "SimpleTable",
        "Subform",
    };

    // The types of component that fetch what they show with query parameters, which v8 maps from the data model with
    // mapping. A button that starts an instance is one in v8 too.
    private static readonly HashSet<string> _typesWithMapping = new(StringComparer.Ordinal)
    {
        "Button",
        "Checkboxes",
        "Dropdown",
        "FileUpload",
        "FileUploadWithTag",
        "InstantiationButton",
        "Likert",
        "LikertItem",
        "List",
        "MultipleSelect",
        "Option",
        "PaymentDetails",
        "RadioButtons",
    };

    // The types of component that v9 does not take renderAsSummary on.
    private static readonly HashSet<string> _typesWithoutRenderAsSummary = new(StringComparer.Ordinal)
    {
        "AddToList",
        "ButtonGroup",
        "Date",
        "Divider",
        "Header",
        "Heading",
        "ImageUpload",
        "Number",
        "Option",
        "OrganisationLookup",
        "OrganizationLookup",
        "Paragraph",
        "PersonLookup",
        "SimpleTable",
        "Text",
    };

    // The types of component that v9 does not take forceShowInSummary on.
    private static readonly HashSet<string> _typesWithoutForceShowInSummary = new(StringComparer.Ordinal)
    {
        "AddToList",
        "ButtonGroup",
        "Divider",
        "Header",
        "Heading",
        "Paragraph",
        "Payment",
    };

    // The types of component that v9 does not take the titles of a summary on. A divider takes no texts at all.
    private static readonly HashSet<string> _typesWithoutSummaryTitles = new(StringComparer.Ordinal)
    {
        "AddToList",
        "ButtonGroup",
        "Header",
        "Heading",
        "Paragraph",
    };

    private readonly FormsLayoutDocument _document;

    /// <summary>A parser of the components of a document.</summary>
    public V8LayoutParser(FormsLayoutDocument document)
    {
        SerializationCompat.ThrowIfNull(document, nameof(document));
        _document = document;
    }

    /// <summary>Parses one component, or says what is wrong with it and where.</summary>
    public bool TryParse(
        LayoutComponentEntry component,
        [NotNullWhen(true)] out V8LayoutComponent? value,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        SerializationCompat.ThrowIfNull(component, nameof(component));
        if (!ReferenceEquals(component.Document, _document))
        {
            throw new ArgumentException("The component is not from the document this parser reads.", nameof(component));
        }

        value = null;
        if (component.Node.Type != NanoJsonType.Object)
        {
            problem = new AppFileProblem(AppFileProblemKind.WrongType, component.Path, component.Range);
            return false;
        }

        if (
            !TryReadText(component, IdName, required: true, out string? id, out problem)
            || !TryReadText(component, TypeName, required: true, out string? type, out problem)
            || !TryReadGrid(component, out V8Grid? grid, out problem)
            || !TryReadShown(component.Node, ShowValidationsName, component.Path, out var showValidations, out problem)
            || !TryReadHidden(component, out FormsExpression? hidden, out problem)
            || !TryReadCanBeHidden(
                component.Node,
                component.Path,
                HiddenRowName,
                out bool canHideRows,
                out _,
                out problem
            )
            || !TryReadKeepsDataWhenHidden(component, out bool keepsDataWhenHidden, out problem)
            || !TryReadDataModelBindings(
                component,
                out V8SimpleBinding? simpleBinding,
                out bool bindsDataModel,
                out bool hasCheckedBinding,
                out problem
            )
            || !TryReadChildren(component, type ?? string.Empty, out ValueList<string> children, out problem)
            || !TryReadOptionalIndicator(component, type ?? string.Empty, out bool? optionalIndicator, out problem)
            || !TryReadFormProperties(component, type ?? string.Empty, out var formProperties, out problem)
            || !TryReadRemovedInV9(component, type ?? string.Empty, out var removedInV9, out problem)
        )
        {
            return false;
        }

        // Required, so neither is null here.
        var common = new V8LayoutComponent(
            id ?? string.Empty,
            type ?? string.Empty,
            grid,
            showValidations,
            hidden,
            canHideRows,
            keepsDataWhenHidden,
            simpleBinding,
            bindsDataModel,
            hasCheckedBinding,
            children,
            optionalIndicator,
            formProperties,
            removedInV9
        );
        switch (common.Type)
        {
            case V8Header.OldType or V8Header.NewType:
                if (!TryReadText(component, SizeName, required: false, out string? size, out problem))
                {
                    return false;
                }

                value = new V8Header(common, size);
                break;
            case V8Datepicker.ComponentType:
                if (
                    !TryReadBool(component, TimeStampName, out bool? timeStamp, out problem)
                    || !TryReadText(component, FormatName, required: false, out string? format, out problem)
                )
                {
                    return false;
                }

                value = new V8Datepicker(common, timeStamp, format);
                break;
            case V8NavigationButtons.ComponentType:
                if (
                    !TryReadBool(component, ShowBackButtonName, out bool? showBackButton, out problem)
                    || !TryReadPageValidation(component, ValidateOnNextName, out var onNext, out problem)
                    || !TryReadPageValidation(component, ValidateOnPreviousName, out var onPrevious, out problem)
                )
                {
                    return false;
                }

                value = new V8NavigationButtons(common, showBackButton, onNext, onPrevious);
                break;
            case V8NavigationBar.ComponentType:
                if (
                    !TryReadPageValidation(component, ValidateOnForwardName, out var onForward, out problem)
                    || !TryReadPageValidation(component, ValidateOnBackwardName, out var onBackward, out problem)
                )
                {
                    return false;
                }

                value = new V8NavigationBar(common, onForward, onBackward);
                break;
            case V8Group.ComponentType:
                if (
                    !TryReadMember(
                        component.Node,
                        MaxCountName,
                        component.Path + "/" + MaxCountName,
                        null,
                        out NanoJsonValue maxCount,
                        out problem
                    )
                    || !TryReadNames(component, TextResourceBindingsName, out ValueList<string> groupTexts, out problem)
                    || !TryReadMember(
                        component.Node,
                        DataModelBindingsName,
                        component.Path + "/" + DataModelBindingsName,
                        null,
                        out NanoJsonValue groupBindings,
                        out problem
                    )
                )
                {
                    return false;
                }

                // As the app library reads it: a number other than 1 makes the group repeat.
                value = new V8Group(
                    common,
                    maxCount.Type == NanoJsonType.Number && !(maxCount.TryGetInt32(out int count) && count == 1),
                    groupTexts,
                    groupBindings.Type != NanoJsonType.Undefined
                );
                break;
            case V8Summary2.ComponentType:
                if (
                    !TryReadSummary2Overrides(
                        component,
                        out bool compact,
                        out ValueList<string> overrideComponentTypes,
                        out problem
                    )
                )
                {
                    return false;
                }

                value = new V8Summary2(common, compact, overrideComponentTypes);
                break;
            case V8CustomButton.ComponentType:
                if (!TryReadCustomButtonActions(component, out var buttonActions, out problem))
                {
                    return false;
                }

                value = new V8CustomButton(common, buttonActions);
                break;
            case "Input" or "TextArea" or "Address":
                if (!TryReadSaveWhileTyping(component, out bool? saveWhileTyping, out problem))
                {
                    return false;
                }

                value = new V8TypingComponent(common, saveWhileTyping);
                break;
            case V8OrganisationLookup.OldType or V8OrganisationLookup.NewType:
                if (
                    !TryReadNames(
                        component,
                        DataModelBindingsName,
                        out ValueList<string> organizationBindings,
                        out problem
                    )
                )
                {
                    return false;
                }

                value = new V8OrganisationLookup(common, organizationBindings);
                break;
            case V8Subform.ComponentType:
                if (!TryReadText(component, LayoutSetName, required: false, out string? layoutSet, out problem))
                {
                    return false;
                }

                value = new V8Subform(common, layoutSet);
                break;
            case V8PersonLookup.ComponentType:
                if (!TryReadNames(component, DataModelBindingsName, out ValueList<string> personBindings, out problem))
                {
                    return false;
                }

                value = new V8PersonLookup(common, personBindings);
                break;
            case V8RepeatingGroup.ComponentType:
                if (
                    !TryReadNames(component, TextResourceBindingsName, out ValueList<string> texts, out problem)
                    || !TryReadShown(component.Node, ValidateOnSaveRowName, component.Path, out var onSave, out problem)
                )
                {
                    return false;
                }

                value = new V8RepeatingGroup(common, texts, onSave);
                break;
            case "Checkboxes"
            or "RadioButtons"
            or "Dropdown"
            or "MultipleSelect"
            or "Likert"
            or "LikertItem"
            or "Option"
            or "FileUploadWithTag"
            or "FileUpload":
                if (!TryReadOptions(component, common, out V8OptionsComponent? options, out problem))
                {
                    return false;
                }

                value = options;
                break;
            default:
                value = common;
                break;
        }

        problem = null;
        return true;
    }

    /// <summary>
    /// Reads a component's <c>id</c> and <c>type</c> without validating its other properties. Returns <c>false</c>
    /// when the entry in <c>data.layout</c> is not a JSON object.
    /// </summary>
    public bool TryReadComponentIdentity(LayoutComponentEntry component, out string? id, out string? type)
    {
        SerializationCompat.ThrowIfNull(component, nameof(component));
        if (!ReferenceEquals(component.Document, _document))
        {
            throw new ArgumentException("The component is not from the document this parser reads.", nameof(component));
        }

        id = null;
        type = null;
        if (component.Node.Type != NanoJsonType.Object)
        {
            return false;
        }

        if (
            AppFileJson.Find(component.Node, IdName, out NanoJsonProperty idProp, exactCase: true) > 0
            && idProp.Value.TryGetString(out string readId)
        )
        {
            id = readId;
        }

        if (
            AppFileJson.Find(component.Node, TypeName, out NanoJsonProperty typeProp, exactCase: true) > 0
            && typeProp.Value.TryGetString(out string readType)
        )
        {
            type = readType;
        }

        return true;
    }

    /// <summary>
    /// Every expression reference to a component or a page inside page-level <c>data</c> properties other than
    /// <c>layout</c>.
    /// </summary>
    public ValueList<V8PageReference> ReadPageReferences()
    {
        if (_document.Data.Type != NanoJsonType.Object)
        {
            return [];
        }

        var references = new List<V8PageReference>();
        foreach (NanoJsonProperty property in _document.Data.EnumerateObject())
        {
            if (property.IsPropertyName(FormsLayoutDocument.LayoutName.AsSpan()))
            {
                continue;
            }

            var found = new List<V8LayoutReference>();
            CollectReferences(property.Value, found);
            foreach (V8LayoutReference reference in found)
            {
                references.Add(new V8PageReference(property.Name, reference));
            }
        }

        return [.. references];
    }

    /// <summary>Every expression reference to a component or a page anywhere inside a component.</summary>
    public ValueList<V8LayoutReference> ReadComponentReferences(LayoutComponentEntry component)
    {
        SerializationCompat.ThrowIfNull(component, nameof(component));
        if (!ReferenceEquals(component.Document, _document))
        {
            throw new ArgumentException("The component is not from the document this parser reads.", nameof(component));
        }

        var found = new List<V8LayoutReference>();
        CollectReferences(component.Node, found);
        return [.. found];
    }

    /// <summary>
    /// Reads the <c>target</c> of a <c>Summary2</c> component. Returns <c>false</c> when <c>target</c> is present and
    /// not a JSON object. Gives <c>null</c> when <c>target</c> is absent or <c>null</c>.
    /// </summary>
    public bool TryReadSummary2Target(LayoutComponentEntry component, out V8Summary2Target? target)
    {
        SerializationCompat.ThrowIfNull(component, nameof(component));
        if (!ReferenceEquals(component.Document, _document))
        {
            throw new ArgumentException("The component is not from the document this parser reads.", nameof(component));
        }

        target = null;
        if (AppFileJson.Find(component.Node, TargetName, out NanoJsonProperty property, exactCase: true) == 0)
        {
            return true;
        }

        if (property.Value.Type == NanoJsonType.Null)
        {
            return true;
        }

        if (property.Value.Type != NanoJsonType.Object)
        {
            return false;
        }

        string? targetType =
            AppFileJson.Find(property.Value, TypeName, out NanoJsonProperty tProp, exactCase: true) > 0
            && tProp.Value.TryGetString(out string readType)
                ? readType
                : null;
        string? targetId =
            AppFileJson.Find(property.Value, IdName, out NanoJsonProperty idProp, exactCase: true) > 0
            && idProp.Value.TryGetString(out string readId)
                ? readId
                : null;
        bool hasTaskId = AppFileJson.Find(property.Value, TaskIdName, out _, exactCase: true) > 0;
        target = new V8Summary2Target(targetType, targetId, hasTaskId);
        return true;
    }

    /// <summary>
    /// Reads a legacy <c>Summary</c> component for conversion to <c>Summary2</c>. Returns <c>false</c> when
    /// <c>componentRef</c> is not a string or <c>excludedChildren</c> is present and not a list of strings.
    /// </summary>
    public bool TryReadLegacySummary(LayoutComponentEntry component, [NotNullWhen(true)] out V8LegacySummary? summary)
    {
        SerializationCompat.ThrowIfNull(component, nameof(component));
        if (!ReferenceEquals(component.Document, _document))
        {
            throw new ArgumentException("The component is not from the document this parser reads.", nameof(component));
        }

        summary = null;
        if (
            AppFileJson.Find(component.Node, ComponentRefName, out NanoJsonProperty refProp, exactCase: true) == 0
            || !refProp.Value.TryGetString(out string componentRef)
        )
        {
            return false;
        }

        ValueList<string>? excluded = null;
        bool hasExcluded =
            AppFileJson.Find(component.Node, ExcludedChildrenName, out NanoJsonProperty exclProp, exactCase: true) > 0;
        if (hasExcluded)
        {
            if (exclProp.Value.Type != NanoJsonType.Array)
            {
                return false;
            }

            var childIds = new string[exclProp.Value.Count];
            int index = 0;
            foreach (NanoJsonValue item in exclProp.Value.EnumerateArray())
            {
                if (!item.TryGetString(out string childId))
                {
                    return false;
                }

                childIds[index++] = childId;
            }

            excluded = new ValueList<string>(childIds);
        }

        var dropped = new List<string>();
        foreach (string name in SummaryOnlyPropertyNames)
        {
            if (AppFileJson.Find(component.Node, name, out _, exactCase: true) > 0)
            {
                dropped.Add(name);
            }
        }

        summary = new V8LegacySummary(componentRef, excluded, hasExcluded, [.. dropped]);
        return true;
    }

    private static void CollectReferences(NanoJsonValue node, List<V8LayoutReference> found)
    {
        if (node.Type == NanoJsonType.Array)
        {
            int index = 0;
            string? function = null;
            int targetPosition = -1;
            foreach (NanoJsonValue item in node.EnumerateArray())
            {
                if (index == 0)
                {
                    if (
                        item.TryGetString(out string name)
                        && _referencingFunctions.TryGetValue(name, out int pos)
                        && pos < node.Count
                    )
                    {
                        function = name;
                        targetPosition = pos;
                    }
                }
                else if (function is not null && index == targetPosition)
                {
                    found.Add(new V8LayoutReference(function, item.TryGetString(out string target) ? target : null));
                }

                CollectReferences(item, found);
                index++;
            }
        }
        else if (node.Type == NanoJsonType.Object)
        {
            foreach (NanoJsonProperty property in node.EnumerateObject())
            {
                CollectReferences(property.Value, found);
            }
        }
    }

    // Where a component that a person chooses among options takes them from.
    private bool TryReadOptions(
        LayoutComponentEntry component,
        V8LayoutComponent common,
        [NotNullWhen(true)] out V8OptionsComponent? options,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        options = null;
        string path = component.Path + "/";
        if (
            !TryReadMember(
                component.Node,
                SourceName,
                path + SourceName,
                NanoJsonType.Object,
                out var source,
                out problem
            )
            || !TryReadText(component, OptionsIdName, required: false, out string? optionsId, out problem)
            || !TryReadOptionList(component, out ValueList<V8Option>? list, out problem)
            || !TryReadQueryParameters(component, out ValueList<string>? queryParameters, out problem)
            || !TryReadBool(component, SecureName, out bool? secure, out problem)
            || !TryReadMember(
                component.Node,
                AutocompleteName,
                path + AutocompleteName,
                null,
                out var autocomplete,
                out problem
            )
        )
        {
            return false;
        }

        options = new V8OptionsComponent(
            common,
            source.Type != NanoJsonType.Undefined,
            optionsId,
            list,
            queryParameters,
            secure,
            autocomplete.Type != NanoJsonType.Undefined
        );
        return true;
    }

    // The names of the query parameters a component fetches its options with. Null when none is written, empty when
    // written as an empty object.
    private bool TryReadQueryParameters(
        LayoutComponentEntry component,
        out ValueList<string>? parameters,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        parameters = null;
        string path = component.Path + "/" + QueryParametersName;
        if (
            !TryReadMember(
                component.Node,
                QueryParametersName,
                path,
                NanoJsonType.Object,
                out NanoJsonValue written,
                out problem
            )
        )
        {
            return false;
        }

        if (written.Type == NanoJsonType.Undefined)
        {
            return true;
        }

        if (!TryReadNames(component, QueryParametersName, out ValueList<string> names, out problem))
        {
            return false;
        }

        parameters = names;
        return true;
    }

    // The options listed on a component, each an object with the value a person chooses. Null when no list is written.
    private bool TryReadOptionList(
        LayoutComponentEntry component,
        out ValueList<V8Option>? options,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        options = null;
        string path = component.Path + "/" + OptionsName;
        if (!TryReadMember(component.Node, OptionsName, path, NanoJsonType.Array, out var list, out problem))
        {
            return false;
        }

        if (list.Type == NanoJsonType.Undefined)
        {
            return true;
        }

        var read = new V8Option[list.Count];
        int index = 0;
        foreach (NanoJsonValue item in list.EnumerateArray())
        {
            string at = path + "/" + index;
            if (item.Type != NanoJsonType.Object)
            {
                problem = new AppFileProblem(AppFileProblemKind.WrongType, at, _document.Range(item));
                return false;
            }

            int count = AppFileJson.Find(item, ValueName, out NanoJsonProperty value, exactCase: true);
            read[index++] = new V8Option(count == 1 && value.Value.TryGetString(out string text) ? text : null);
        }

        options = new ValueList<V8Option>(read);
        return true;
    }

    // When a component is hidden: true or false, or an expression. Null when that is not written.
    private bool TryReadHidden(
        LayoutComponentEntry component,
        out FormsExpression? hidden,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        hidden = null;
        string path = component.Path + "/" + HiddenName;
        if (!TryReadMember(component.Node, HiddenName, path, null, out NanoJsonValue written, out problem))
        {
            return false;
        }

        if (written.Type == NanoJsonType.Undefined)
        {
            return true;
        }

        hidden = FormsExpression.Read(written);
        if (hidden is FormsExpression.Bool or FormsExpression.FunctionCall)
        {
            return true;
        }

        hidden = null;
        problem = new AppFileProblem(AppFileProblemKind.WrongType, path, _document.Range(written));
        return false;
    }

    // Whether a component keeps its data when hidden (removeWhenHidden: false).
    private bool TryReadKeepsDataWhenHidden(
        LayoutComponentEntry component,
        out bool keepsData,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        bool read = TryReadMember(
            component.Node,
            RemoveWhenHiddenName,
            component.Path + "/" + RemoveWhenHiddenName,
            null,
            out NanoJsonValue written,
            out problem
        );
        keepsData = written.Type == NanoJsonType.Boolean && !written.GetBool();
        return read;
    }

    // The data model bindings of a component, including its simpleBinding, whether it binds any field, and whether it
    // has a checked binding (which v9 treats as hidden rows when unchecked).
    private bool TryReadDataModelBindings(
        LayoutComponentEntry component,
        out V8SimpleBinding? binding,
        out bool hasBindings,
        out bool hasChecked,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        binding = null;
        hasBindings = false;
        hasChecked = false;
        string path = component.Path + "/" + DataModelBindingsName;
        if (
            !TryReadMember(
                component.Node,
                DataModelBindingsName,
                path,
                NanoJsonType.Object,
                out NanoJsonValue bindings,
                out problem
            )
        )
        {
            return false;
        }

        if (bindings.Type == NanoJsonType.Object)
        {
            hasBindings = bindings.Count > 0;
            hasChecked = AppFileJson.Find(bindings, CheckedName, out _, exactCase: true) > 0;
        }

        path += "/" + SimpleBindingName;
        if (!TryReadMember(bindings, SimpleBindingName, path, null, out NanoJsonValue written, out problem))
        {
            return false;
        }

        if (written.TryGetString(out string field))
        {
            binding = new V8SimpleBinding(field, null);
            return true;
        }

        if (written.Type == NanoJsonType.Undefined)
        {
            return true;
        }

        if (written.Type != NanoJsonType.Object)
        {
            problem = new AppFileProblem(AppFileProblemKind.WrongType, path, _document.Range(written));
            return false;
        }

        if (
            !TryReadBindingText(written, FieldName, path, out string? named, out problem)
            || !TryReadBindingText(written, DataTypeName, path, out string? dataType, out problem)
        )
        {
            return false;
        }

        if (named is null)
        {
            problem = new AppFileProblem(AppFileProblemKind.Missing, path + "/" + FieldName, _document.Range(written));
            return false;
        }

        binding = new V8SimpleBinding(named, dataType);
        return true;
    }

    private bool TryReadBindingText(
        NanoJsonValue binding,
        string name,
        string path,
        out string? text,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        problem = null;
        if (
            AppFileJson.TryReadString(
                binding,
                name,
                out text,
                out AppFileProblemKind wrong,
                out NanoJsonValue at,
                exactCase: true
            )
        )
        {
            return true;
        }

        problem = new AppFileProblem(wrong, path + "/" + name, _document.Range(at));
        return false;
    }

    // What a component says of whether a person must fill it in or may change it, on a type that v9 does not take it on,
    // and the least number of items it says a person must add.
    private bool TryReadFormProperties(
        LayoutComponentEntry component,
        string type,
        out V8FormProperties? properties,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        properties = null;
        problem = null;
        bool required = _typesWithoutRequired.Contains(type);
        bool readOnly = _typesWithoutReadOnly.Contains(type);
        if (!required && !readOnly)
        {
            return true;
        }

        string path = component.Path + "/";
        string? minimumName = type switch
        {
            "FileUpload" or "FileUploadWithTag" => MinNumberOfAttachmentsName,
            V8RepeatingGroup.ComponentType => MinCountName,
            _ => null,
        };
        NanoJsonValue writtenRequired = default;
        NanoJsonValue minimum = default;
        if (
            required
                && !TryReadMember(
                    component.Node,
                    RequiredName,
                    path + RequiredName,
                    null,
                    out writtenRequired,
                    out problem
                )
            || readOnly && !TryReadMember(component.Node, ReadOnlyName, path + ReadOnlyName, null, out _, out problem)
            || minimumName is not null
                && !TryReadMember(component.Node, minimumName, path + minimumName, null, out minimum, out problem)
        )
        {
            return false;
        }

        // Written as null, it is still written, and v9 does not take it.
        V8Required? read = writtenRequired.Type switch
        {
            NanoJsonType.Undefined when !required || !IsWritten(component, RequiredName) => null,
            NanoJsonType.Boolean => writtenRequired.GetBool() ? V8Required.True : V8Required.False,
            NanoJsonType.Array => V8Required.Expression,
            _ => V8Required.Other,
        };
        V8MinimumCount? count = minimumName is null
            ? null
            : new V8MinimumCount(
                minimumName,
                minimum.Type == NanoJsonType.Undefined ? 0
                    : minimum.Type == NanoJsonType.Number && minimum.TryGetInt32(out int number) ? number
                    : null
            );
        properties = new V8FormProperties(read, readOnly && IsWritten(component, ReadOnlyName), count);
        return true;
    }

    // What a component has that v9 removed, for the types it has a meaning on in v8 or that v9 does not take it on.
    private bool TryReadRemovedInV9(
        LayoutComponentEntry component,
        string type,
        out V8RemovedProperties? removed,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        removed = null;
        problem = null;
        string? mode = null;
        V8Mapping? mapping = null;
        V8SummaryField? summaryField = null;
        var names = new List<string>();
        var texts = new List<string>();
        if (
            type == "Button" && !TryReadText(component, ModeName, required: false, out mode, out problem)
            || _typesWithMapping.Contains(type) && !TryReadMapping(component, type, out mapping, out problem)
            || type == "List" && !TryReadSummaryField(component, out summaryField, out problem)
            || !TryReadWritten(
                component,
                RenderAsSummaryName,
                _typesWithoutRenderAsSummary.Contains(type),
                names,
                out problem
            )
            || !TryReadWritten(
                component,
                ForceShowInSummaryName,
                _typesWithoutForceShowInSummary.Contains(type),
                names,
                out problem
            )
            || !TryReadRemovedTexts(component, type, texts, out problem)
        )
        {
            return false;
        }

        if (mode is not null || mapping is not null || summaryField is not null || names.Count > 0 || texts.Count > 0)
        {
            removed = new V8RemovedProperties(
                mode,
                mapping,
                summaryField,
                names.Contains(RenderAsSummaryName),
                names.Contains(ForceShowInSummaryName),
                [.. texts]
            );
        }

        return true;
    }

    // Adds a name to the names a component has written, when the type is one it is read on.
    private bool TryReadWritten(
        LayoutComponentEntry component,
        string name,
        bool read,
        List<string> names,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        problem = null;
        if (!read)
        {
            return true;
        }

        if (!TryReadMember(component.Node, name, component.Path + "/" + name, null, out _, out problem))
        {
            return false;
        }

        if (IsWritten(component, name))
        {
            names.Add(name);
        }

        return true;
    }

    // The texts of a component that v9 does not take on its type: all of a divider's, and the titles of a summary on
    // the others that have none.
    private bool TryReadRemovedTexts(
        LayoutComponentEntry component,
        string type,
        List<string> texts,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        problem = null;
        bool divider = type == "Divider";
        if (!divider && !_typesWithoutSummaryTitles.Contains(type))
        {
            return true;
        }

        if (!TryReadNames(component, TextResourceBindingsName, out ValueList<string> names, out problem))
        {
            return false;
        }

        texts.AddRange(names.Where(name => divider || SummaryTitleNames.Contains(name)));
        return true;
    }

    // What data a component maps to query parameters, and the query parameters it has besides.
    private bool TryReadMapping(
        LayoutComponentEntry component,
        string type,
        out V8Mapping? mapping,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        mapping = null;
        string path = component.Path + "/" + MappingName;
        string target = type == "PaymentDetails" ? RefetchDependenciesName : QueryParametersName;
        if (
            !TryReadMember(component.Node, MappingName, path, NanoJsonType.Object, out var written, out problem)
            || !TryReadNames(component, target, out ValueList<string> existing, out problem)
            || !TryReadNames(component, MappingName, out _, out problem)
        )
        {
            return false;
        }

        if (written.Type == NanoJsonType.Undefined)
        {
            return true;
        }

        var fields = new List<V8MappedField>();
        foreach (NanoJsonProperty each in written.EnumerateObject())
        {
            fields.Add(new V8MappedField(each.Name, each.Value.TryGetString(out string parameter) ? parameter : null));
        }

        mapping = new V8Mapping(target, [.. fields], existing);
        return true;
    }

    // The field a list shows in its summary, and the data model binding that binds it.
    private bool TryReadSummaryField(
        LayoutComponentEntry component,
        out V8SummaryField? summary,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        summary = null;
        string path = component.Path + "/";
        if (
            !TryReadText(component, BindingToShowInSummaryName, required: false, out string? shown, out problem)
            || !TryReadMember(
                component.Node,
                SummaryBindingName,
                path + SummaryBindingName,
                null,
                out var summaryBinding,
                out problem
            )
            || !TryReadMember(
                component.Node,
                DataModelBindingsName,
                path + DataModelBindingsName,
                null,
                out var bindings,
                out problem
            )
        )
        {
            return false;
        }

        if (shown is null)
        {
            return true;
        }

        // A binding is the field, or an object that names the field and its data type.
        string? name = null;
        if (bindings.Type == NanoJsonType.Object)
        {
            foreach (NanoJsonProperty binding in bindings.EnumerateObject())
            {
                NanoJsonValue bound = binding.Value;
                if (bound.Type == NanoJsonType.Object)
                {
                    bound =
                        AppFileJson.Find(binding.Value, FieldName, out NanoJsonProperty field, exactCase: true) == 1
                            ? field.Value
                            : default;
                }

                if (bound.TryGetString(out string boundField) && boundField == shown)
                {
                    name = binding.Name;
                    break;
                }
            }
        }

        summary = new V8SummaryField(shown, name, summaryBinding.Type != NanoJsonType.Undefined);
        return true;
    }

    private static bool IsWritten(LayoutComponentEntry component, string name) =>
        AppFileJson.Find(component.Node, name, out _, exactCase: true) > 0;

    // Whether a component with a label says to show that a field is optional, which it says in its label settings.
    private bool TryReadOptionalIndicator(
        LayoutComponentEntry component,
        string type,
        out bool? optionalIndicator,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        optionalIndicator = null;
        problem = null;
        if (!_labeledTypes.Contains(type))
        {
            return true;
        }

        string path = component.Path + "/" + LabelSettingsName;
        if (
            !TryReadMember(component.Node, LabelSettingsName, path, NanoJsonType.Object, out var settings, out problem)
            || !TryReadMember(
                settings,
                OptionalIndicatorName,
                path + "/" + OptionalIndicatorName,
                NanoJsonType.Boolean,
                out var written,
                out problem
            )
        )
        {
            return false;
        }

        optionalIndicator = written.Type == NanoJsonType.Boolean ? written.GetBool() : null;
        return true;
    }

    // Whether a component or a page says when it or its rows are hidden. Anything but false says it can be, an
    // expression most often.
    private bool TryReadCanBeHidden(
        NanoJsonValue container,
        string path,
        string name,
        out bool canBeHidden,
        out bool isHidden,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        bool read = TryReadMember(container, name, path + "/" + name, null, out var hidden, out problem);
        isHidden = hidden.Type == NanoJsonType.Boolean && hidden.GetBool();
        canBeHidden = hidden.Type is not (NanoJsonType.Undefined or NanoJsonType.Boolean) || isHidden;
        return read;
    }

    // The ids of the components a component holds, where the app frontend and the app library find them for its type.
    private bool TryReadChildren(
        LayoutComponentEntry component,
        string type,
        out ValueList<string> children,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        children = [];
        var read = new List<string>();
        string path = component.Path + "/";
        bool ok = type switch
        {
            "Group" or "RepeatingGroup" or "Accordion" or "AccordionGroup" or "ButtonGroup" => TryReadChildIds(
                component.Node,
                path + ChildrenName,
                read,
                out problem
            ),
            "Tabs" => TryReadEach(component.Node, "tabs", path + "tabs", read, out problem),
            "Cards" => TryReadEach(component.Node, "cards", path + "cards", read, out problem),
            "Grid" => TryReadGridCells(component.Node, path + "rows", read, out problem),
            _ => Done(out problem),
        };
        children = [.. read];
        return ok;

        static bool Done(out AppFileProblem? none)
        {
            none = null;
            return true;
        }
    }

    // The children of each item of a list, such as the tabs of a component with tabs.
    private bool TryReadEach(
        NanoJsonValue container,
        string name,
        string path,
        List<string> children,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        if (!TryReadMember(container, name, path, NanoJsonType.Array, out var items, out problem))
        {
            return false;
        }

        int index = 0;
        foreach (NanoJsonValue item in items.EnumerateArray())
        {
            string at = path + "/" + index++;
            if (item.Type != NanoJsonType.Object)
            {
                problem = new AppFileProblem(AppFileProblemKind.WrongType, at, _document.Range(item));
                return false;
            }

            if (!TryReadChildIds(item, at + "/" + ChildrenName, children, out problem))
            {
                return false;
            }
        }

        return true;
    }

    // The components the cells of a grid hold. A cell can be empty, or hold a text in place of a component.
    private bool TryReadGridCells(
        NanoJsonValue container,
        string path,
        List<string> children,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        if (!TryReadMember(container, "rows", path, NanoJsonType.Array, out var rows, out problem))
        {
            return false;
        }

        int row = 0;
        foreach (NanoJsonValue each in rows.EnumerateArray())
        {
            string at = path + "/" + row++;
            if (each.Type != NanoJsonType.Object)
            {
                problem = new AppFileProblem(AppFileProblemKind.WrongType, at, _document.Range(each));
                return false;
            }

            if (!TryReadMember(each, "cells", at + "/cells", NanoJsonType.Array, out var cells, out problem))
            {
                return false;
            }

            int cell = 0;
            foreach (NanoJsonValue item in cells.EnumerateArray())
            {
                string cellPath = at + "/cells/" + cell++;
                if (item.Type == NanoJsonType.Null)
                {
                    continue;
                }

                if (item.Type != NanoJsonType.Object)
                {
                    problem = new AppFileProblem(AppFileProblemKind.WrongType, cellPath, _document.Range(item));
                    return false;
                }

                if (
                    !AppFileJson.TryReadString(
                        item,
                        "component",
                        out string? child,
                        out AppFileProblemKind wrong,
                        out NanoJsonValue wrongAt,
                        exactCase: true
                    )
                )
                {
                    problem = new AppFileProblem(wrong, cellPath + "/component", _document.Range(wrongAt));
                    return false;
                }

                if (child is not null)
                {
                    children.Add(child);
                }
            }
        }

        return true;
    }

    // The ids in a list of children. A group over several pages writes a child as the number of its page, a colon
    // and its id.
    private bool TryReadChildIds(
        NanoJsonValue container,
        string path,
        List<string> children,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        if (!TryReadMember(container, ChildrenName, path, NanoJsonType.Array, out var list, out problem))
        {
            return false;
        }

        int index = 0;
        foreach (NanoJsonValue item in list.EnumerateArray())
        {
            if (!item.TryGetString(out string child))
            {
                problem = new AppFileProblem(AppFileProblemKind.WrongType, path + "/" + index, _document.Range(item));
                return false;
            }

            index++;
            int digits = 0;
            while (digits < child.Length && child[digits] is >= '0' and <= '9')
            {
                digits++;
            }

            children.Add(digits < child.Length && child[digits] == ':' ? child.Substring(digits + 1) : child);
        }

        return true;
    }

    // Whether an override of what a summary shows says whether it is compact (read only on the summary), and which
    // component types its overrides name.
    private bool TryReadSummary2Overrides(
        LayoutComponentEntry component,
        out bool compact,
        out ValueList<string> componentTypes,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        compact = false;
        componentTypes = [];
        string path = component.Path + "/" + OverridesName;
        if (!TryReadMember(component.Node, OverridesName, path, NanoJsonType.Array, out var overrides, out problem))
        {
            return false;
        }

        List<string>? types = null;
        int index = 0;
        foreach (NanoJsonValue item in overrides.EnumerateArray())
        {
            string at = path + "/" + index++;
            if (item.Type != NanoJsonType.Object)
            {
                problem = new AppFileProblem(AppFileProblemKind.WrongType, at, _document.Range(item));
                return false;
            }

            if (!TryReadMember(item, IsCompactName, at + "/" + IsCompactName, null, out var each, out problem))
            {
                return false;
            }

            compact |= each.Type != NanoJsonType.Undefined;

            if (
                !AppFileJson.TryReadString(
                    item,
                    ComponentTypeName,
                    out string? componentType,
                    out AppFileProblemKind wrong,
                    out NanoJsonValue atNode,
                    exactCase: true
                )
            )
            {
                problem = new AppFileProblem(wrong, at + "/" + ComponentTypeName, _document.Range(atNode));
                return false;
            }

            if (componentType is not null)
            {
                types ??= new List<string>();
                types.Add(componentType);
            }
        }

        if (types is not null)
        {
            componentTypes = new ValueList<string>(types.ToArray());
        }

        return true;
    }

    /// <summary>
    /// Parses what the page says beside its components, or says what is wrong with it and where. A page whose
    /// components cannot be found has nothing more to read, which <see cref="FormsLayoutDocument.Problems"/> says.
    /// </summary>
    public bool TryParsePage(
        [NotNullWhen(true)] out V8LayoutPage? page,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        page = null;
        if (
            !TryReadPageValidation(
                _document.Data,
                ValidationOnNavigationName,
                "/" + FormsLayoutDocument.DataName,
                out var onNavigation,
                out problem
            )
        )
        {
            return false;
        }

        if (
            !TryReadCanBeHidden(
                _document.Data,
                "/" + FormsLayoutDocument.DataName,
                HiddenName,
                out bool canBeHidden,
                out bool isHidden,
                out problem
            )
        )
        {
            return false;
        }

        page = new V8LayoutPage(onNavigation, canBeHidden, isHidden);
        return true;
    }

    // The validations shown when a person leaves the page in a way a component names.
    private bool TryReadPageValidation(
        LayoutComponentEntry component,
        string name,
        out V8ShownValidations? shown,
        [NotNullWhen(false)] out AppFileProblem? problem
    ) => TryReadPageValidation(component.Node, name, component.Path, out shown, out problem);

    // The validations a page validation shows, which it has as a list under show. Null when the container has no
    // page validation under the name, or one without that list.
    private bool TryReadPageValidation(
        NanoJsonValue container,
        string name,
        string path,
        out V8ShownValidations? shown,
        [NotNullWhen(false)] out AppFileProblem? problem
    ) =>
        V8ShownValidations.TryReadPageValidation(
            _document,
            _document.Range,
            container,
            name,
            path,
            out shown,
            out problem
        );

    // The actions of a custom button, with their id, type, and any validations they show before running.
    private bool TryReadCustomButtonActions(
        LayoutComponentEntry component,
        out ValueList<V8CustomButtonAction> readActions,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        readActions = [];
        string path = component.Path + "/" + ActionsName;
        if (
            !TryReadMember(
                component.Node,
                ActionsName,
                path,
                NanoJsonType.Array,
                out NanoJsonValue actions,
                out problem
            )
        )
        {
            return false;
        }

        var read = new List<V8CustomButtonAction>();
        int index = 0;
        foreach (NanoJsonValue action in actions.EnumerateArray())
        {
            int current = index;
            string at = path + "/" + index++;
            if (action.Type != NanoJsonType.Object)
            {
                problem = new AppFileProblem(AppFileProblemKind.WrongType, at, _document.Range(action));
                return false;
            }

            if (!TryReadPageValidation(action, ValidationName, at, out V8ShownValidations? each, out problem))
            {
                return false;
            }

            string? actionId =
                AppFileJson.Find(action, IdName, out NanoJsonProperty idProp, exactCase: true) == 1
                && idProp.Value.TryGetString(out string idText)
                    ? idText
                    : null;
            string? actionType =
                AppFileJson.Find(action, TypeName, out NanoJsonProperty typeProp, exactCase: true) == 1
                && typeProp.Value.TryGetString(out string typeText)
                    ? typeText
                    : null;
            read.Add(new V8CustomButtonAction(current, actionId, actionType, each));
        }

        readActions = [.. read];
        return true;
    }

    // The validations a list under a name says to show, each by the name of its type. Null when there is none.
    private bool TryReadShown(
        NanoJsonValue container,
        string name,
        string path,
        out V8ShownValidations? shown,
        [NotNullWhen(false)] out AppFileProblem? problem,
        string? page = null
    ) =>
        V8ShownValidations.TryReadShown(
            _document,
            _document.Range,
            container,
            name,
            path,
            out shown,
            out problem,
            page
        );

    // The grid of a component, and whether it or a grid inside it has a width for the widest screens.
    private bool TryReadGrid(
        LayoutComponentEntry component,
        out V8Grid? grid,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        grid = null;
        string path = component.Path + "/" + GridName;
        if (!TryReadMember(component.Node, GridName, path, NanoJsonType.Object, out NanoJsonValue outer, out problem))
        {
            return false;
        }

        if (outer.Type == NanoJsonType.Undefined)
        {
            return true;
        }

        if (!TryReadMember(outer, XlName, path + "/" + XlName, null, out NanoJsonValue xl, out problem))
        {
            return false;
        }

        bool hasXl = xl.Type != NanoJsonType.Undefined;
        foreach (string name in InnerGridNames)
        {
            if (
                !TryReadMember(
                    outer,
                    name,
                    path + "/" + name,
                    NanoJsonType.Object,
                    out NanoJsonValue inner,
                    out problem
                )
            )
            {
                return false;
            }

            if (
                !TryReadMember(
                    inner,
                    XlName,
                    path + "/" + name + "/" + XlName,
                    null,
                    out NanoJsonValue innerXl,
                    out problem
                )
            )
            {
                return false;
            }

            hasXl |= innerXl.Type != NanoJsonType.Undefined;
        }

        grid = new V8Grid(hasXl);
        return true;
    }

    // What a container has under a name, of a type or of any type when none is given. Undefined when it is not
    // written, or written as null.
    private bool TryReadMember(
        NanoJsonValue container,
        string name,
        string path,
        NanoJsonType? type,
        out NanoJsonValue value,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        value = default;
        problem = null;
        int count = AppFileJson.Find(container, name, out NanoJsonProperty written, exactCase: true);
        if (count > 1)
        {
            problem = new AppFileProblem(AppFileProblemKind.Repeated, path, _document.Range(written.Value));
            return false;
        }

        if (count == 0 || written.Value.Type == NanoJsonType.Null)
        {
            return true;
        }

        if (type is not null && written.Value.Type != type)
        {
            problem = new AppFileProblem(AppFileProblemKind.WrongType, path, _document.Range(written.Value));
            return false;
        }

        value = written.Value;
        return true;
    }

    // Whether what is typed is saved while it is typed, when that is written as true or false. A number is how long to
    // wait, which v9 reads as it is.
    private bool TryReadSaveWhileTyping(
        LayoutComponentEntry component,
        out bool? saveWhileTyping,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        saveWhileTyping = null;
        string path = component.Path + "/" + SaveWhileTypingName;
        if (!TryReadMember(component.Node, SaveWhileTypingName, path, null, out NanoJsonValue written, out problem))
        {
            return false;
        }

        switch (written.Type)
        {
            case NanoJsonType.Boolean:
                saveWhileTyping = written.GetBool();
                return true;
            case NanoJsonType.Undefined or NanoJsonType.Number:
                return true;
            default:
                problem = new AppFileProblem(AppFileProblemKind.WrongType, path, _document.Range(written));
                return false;
        }
    }

    // The names of what an object under a name has, in the order they are written. Empty when it is not written.
    private bool TryReadNames(
        LayoutComponentEntry component,
        string name,
        out ValueList<string> names,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        names = [];
        string path = component.Path + "/" + name;
        if (!TryReadMember(component.Node, name, path, NanoJsonType.Object, out NanoJsonValue written, out problem))
        {
            return false;
        }

        if (written.Type == NanoJsonType.Undefined)
        {
            return true;
        }

        var read = new List<string>();
        foreach (NanoJsonProperty property in written.EnumerateObject())
        {
            string each = property.Name;
            if (read.Contains(each))
            {
                problem = new AppFileProblem(
                    AppFileProblemKind.Repeated,
                    path + "/" + each,
                    _document.Range(property.Value)
                );
                return false;
            }

            read.Add(each);
        }

        names = [.. read];
        return true;
    }

    // The true or false a component has under a name. Null when it has none there.
    private bool TryReadBool(
        LayoutComponentEntry component,
        string name,
        out bool? flag,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        bool read = TryReadMember(
            component.Node,
            name,
            component.Path + "/" + name,
            NanoJsonType.Boolean,
            out NanoJsonValue written,
            out problem
        );
        flag = written.Type == NanoJsonType.Boolean ? written.GetBool() : null;
        return read;
    }

    // The text a component has under a name. Null when it has none there and may be without it.
    private bool TryReadText(
        LayoutComponentEntry component,
        string name,
        bool required,
        out string? text,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        string path = component.Path + "/" + name;
        if (
            !AppFileJson.TryReadString(
                component.Node,
                name,
                out text,
                out AppFileProblemKind wrong,
                out NanoJsonValue at,
                exactCase: true
            )
        )
        {
            problem = new AppFileProblem(wrong, path, _document.Range(at));
            return false;
        }

        if (required && (text is null || text.Length == 0))
        {
            problem = new AppFileProblem(AppFileProblemKind.Missing, path, component.Range);
            return false;
        }

        problem = null;
        return true;
    }
}

/// <summary>
/// A component of a layout page as the app frontend of a v8 app reads it: valid, as <see cref="V8LayoutParser"/> gave
/// it. A component of a type with more to read is a record of that type.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
record V8LayoutComponent
{
    internal V8LayoutComponent(
        string id,
        string type,
        V8Grid? grid,
        V8ShownValidations? showValidations,
        FormsExpression? hidden,
        bool canHideRows,
        bool keepsDataWhenHidden,
        V8SimpleBinding? simpleBinding,
        bool bindsDataModel,
        bool hasCheckedBinding,
        ValueList<string> children,
        bool? optionalIndicator,
        V8FormProperties? formProperties,
        V8RemovedProperties? removedInV9
    )
    {
        RemovedInV9 = removedInV9;
        OptionalIndicator = optionalIndicator;
        FormProperties = formProperties;
        Id = id;
        Type = type;
        Grid = grid;
        ShowValidations = showValidations;
        Hidden = hidden;
        CanHideRows = canHideRows;
        KeepsDataWhenHidden = keepsDataWhenHidden;
        SimpleBinding = simpleBinding;
        BindsDataModel = bindsDataModel;
        HasCheckedBinding = hasCheckedBinding;
        Children = children;
    }

    /// <summary>
    /// Whether the component says when it is hidden. The components it holds are hidden with it.
    /// </summary>
    public bool CanBeHidden => Hidden is not (null or FormsExpression.Bool { Value: false });

    /// <summary>
    /// When the component is hidden: <c>true</c> or <c>false</c>, or an expression. <c>null</c> when that is not
    /// written.
    /// </summary>
    public FormsExpression? Hidden { get; }

    /// <summary>Whether a repeating group says when rows are hidden (<c>hiddenRow</c> is true or an expression).</summary>
    public bool CanHideRows { get; }

    /// <summary>Whether the component explicitly keeps its data when hidden (<c>removeWhenHidden: false</c>).</summary>
    public bool KeepsDataWhenHidden { get; }

    /// <summary>
    /// The field of the data model the component binds its value to, or <c>null</c> when it binds none that way.
    /// </summary>
    public V8SimpleBinding? SimpleBinding { get; }

    /// <summary>Whether the component binds at least one field under <c>dataModelBindings</c>.</summary>
    public bool BindsDataModel { get; }

    /// <summary>
    /// Whether the component binds a <c>checked</c> field (soft-deleted options whose unchecked rows v9 counts as
    /// hidden).
    /// </summary>
    public bool HasCheckedBinding { get; }

    /// <summary>
    /// The ids of the components it holds, for a component that holds others, such as a group, a component with tabs
    /// or a grid. Empty for any other.
    /// </summary>
    public ValueList<string> Children { get; }

    /// <summary>
    /// Whether a component with a label shows that a field is optional, or <c>null</c> when that is not written or the
    /// component has no label. v8 shows it only when told to. v9 shows it unless told not to, by the component or by
    /// <c>hideOptionalIndicator</c> in the settings of the task or the app.
    /// </summary>
    public bool? OptionalIndicator { get; }

    /// <summary>
    /// What the component says of whether a person must fill it in or may change it, on a type of component that v9
    /// does not take that on, or <c>null</c> for a type that takes both.
    /// </summary>
    public V8FormProperties? FormProperties { get; }

    /// <summary>What the component has that v9 removed, or <c>null</c> when it has nothing of that.</summary>
    public V8RemovedProperties? RemovedInV9 { get; }

    /// <summary>The id of the component, which other components and expressions refer to it by.</summary>
    public string Id { get; }

    /// <summary>The type of the component, which says what the app frontend shows it as.</summary>
    public string Type { get; }

    /// <summary>How wide the component is on screens of each size, or <c>null</c> when that is not written.</summary>
    public V8Grid? Grid { get; }

    /// <summary>
    /// The validations shown on the component, or <c>null</c> when that is not written, and all but those of
    /// required fields are.
    /// </summary>
    public V8ShownValidations? ShowValidations { get; }
}

/// <summary>What a layout page says beside its components, as the app frontend of a v8 app reads it.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8LayoutPage
{
    internal V8LayoutPage(V8ShownValidations? validationOnNavigation, bool canBeHidden, bool isHidden)
    {
        ValidationOnNavigation = validationOnNavigation;
        CanBeHidden = canBeHidden;
        IsHidden = isHidden;
    }

    /// <summary>Whether the page says when it is hidden.</summary>
    public bool CanBeHidden { get; }

    /// <summary>Whether the page is unconditionally hidden (<c>hidden: true</c>).</summary>
    public bool IsHidden { get; }

    /// <summary>
    /// The validations shown when a person leaves the page, or <c>null</c> when the page does not say, and the
    /// settings of the layout set do.
    /// </summary>
    public V8ShownValidations? ValidationOnNavigation { get; }
}

/// <summary>Where a component takes the options a person chooses among from.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
enum ComponentOptionSource
{
    /// <summary>The items of a repeating group in the data model (<c>source</c>).</summary>
    Source,

    /// <summary>A list of options the app gives by its id (<c>optionsId</c>).</summary>
    OptionsId,

    /// <summary>The options listed on the component (<c>options</c>).</summary>
    Options,
}

/// <summary>
/// A component a person chooses among options in, such as <c>Dropdown</c> and <c>Checkboxes</c>. The app frontend
/// takes the options from one source, the first of <c>source</c>, an <c>optionsId</c> that is not empty, and
/// <c>options</c>, and fetches them as the person's own (<c>secure</c>) only by their id. It has never read the
/// others. v9 reads the page in the app too, and does not open a form with a component that has more than one source,
/// or <c>secure</c> beside another source than an id.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8OptionsComponent : V8LayoutComponent
{
    internal V8OptionsComponent(
        V8LayoutComponent component,
        bool hasSource,
        string? optionsId,
        ValueList<V8Option>? options,
        ValueList<string>? queryParameters,
        bool? secure,
        bool hasAutocomplete
    )
        : base(component)
    {
        HasSource = hasSource;
        OptionsId = optionsId;
        Options = options;
        QueryParameters = queryParameters;
        Secure = secure;
        HasAutocomplete = hasAutocomplete;
    }

    /// <summary>
    /// Whether it has a hint to the browser of what to fill it in with (<c>autocomplete</c>), which only components
    /// a person types into read.
    /// </summary>
    public bool HasAutocomplete { get; }

    /// <summary>Whether it takes its options from a repeating group in the data model.</summary>
    public bool HasSource { get; }

    /// <summary>The id of the list of options the app gives, or <c>null</c> when that is not written.</summary>
    public string? OptionsId { get; }

    /// <summary>How many options are listed on it, or <c>null</c> when no list is written.</summary>
    public int? OptionCount => Options?.Count;

    /// <summary>The options listed on it, or <c>null</c> when no list is written.</summary>
    public ValueList<V8Option>? Options { get; }

    /// <summary>
    /// The names of the query parameters sent when fetching options, or <c>null</c> when <c>queryParameters</c> is not
    /// written. Empty when it is written as an empty object.
    /// </summary>
    public ValueList<string>? QueryParameters { get; }

    /// <summary>Whether the options are fetched as the person's own, or <c>null</c> when that is not written.</summary>
    public bool? Secure { get; }

    /// <summary>The sources that are written, in the order the app frontend chooses among them.</summary>
    public ValueList<ComponentOptionSource> Sources =>
        [
            .. new[]
            {
                (HasSource, ComponentOptionSource.Source),
                (OptionsId is not null, ComponentOptionSource.OptionsId),
                (OptionCount is not null, ComponentOptionSource.Options),
            }
                .Where(each => each.Item1)
                .Select(each => each.Item2),
        ];

    /// <summary>The source the app frontend takes the options from, or <c>null</c> when none is written.</summary>
    public ComponentOptionSource? UsedSource =>
        HasSource ? ComponentOptionSource.Source
        : OptionsId is { Length: > 0 } ? ComponentOptionSource.OptionsId
        : OptionCount is not null ? ComponentOptionSource.Options
        : OptionsId is not null ? ComponentOptionSource.OptionsId
        : null;
}

/// <summary>
/// A list of the types of validation a place on a layout page or in UI settings shows, such as <c>Schema</c> and
/// <c>Required</c>. v8 shows input that cannot be saved, such as letters in a number field, as a validation of the
/// schema. v9 has a type of its own for it, <c>Invalid</c>, and shows it only where that is listed.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8ShownValidations
{
    /// <summary>The validations of the data model's schema.</summary>
    public const string Schema = "Schema";

    /// <summary>The type v9 shows input that cannot be saved as.</summary>
    public const string Invalid = "Invalid";

    internal V8ShownValidations(
        IAppDocument document,
        NanoJsonValue list,
        string path,
        TextRange range,
        ValueList<string> types,
        string? page = null
    )
    {
        Document = document;
        List = list;
        Path = path;
        Range = range;
        Types = types;
        Page = page;
    }

    /// <summary>Where the list is written, as a JSON pointer.</summary>
    public string Path { get; }

    /// <summary>Where the list is written in the text of the file.</summary>
    public TextRange Range { get; }

    /// <summary>The types of validation shown, in the order they are written.</summary>
    public ValueList<string> Types { get; }

    /// <summary>
    /// The <c>page</c> scope written on the enclosing navigation validation object, or <c>null</c> when omitted or
    /// when the list is written directly without a page scope.
    /// </summary>
    public string? Page { get; }

    internal IAppDocument Document { get; }

    internal NanoJsonValue List { get; }

    // The validations a page validation object shows under show. Null when the container has none under the name, or
    // one without that list.
    internal static bool TryReadPageValidation(
        IAppDocument document,
        Func<NanoJsonValue, TextRange> rangeOf,
        NanoJsonValue container,
        string name,
        string path,
        out V8ShownValidations? shown,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        shown = null;
        path += "/" + name;
        if (
            !TryReadMember(
                rangeOf,
                container,
                name,
                path,
                NanoJsonType.Object,
                out NanoJsonValue validation,
                out problem
            )
        )
        {
            return false;
        }

        string? page = null;
        if (validation.Type == NanoJsonType.Object)
        {
            if (
                !TryReadMember(
                    rangeOf,
                    validation,
                    V8LayoutParser.PageName,
                    path + "/" + V8LayoutParser.PageName,
                    NanoJsonType.String,
                    out NanoJsonValue pageValue,
                    out problem
                )
            )
            {
                return false;
            }

            page = pageValue.TryGetString(out string pageText) ? pageText : null;
        }

        return TryReadShown(document, rangeOf, validation, V8LayoutParser.ShowName, path, out shown, out problem, page);
    }

    // The validations a list under a name says to show, each by the name of its type. Null when there is none.
    internal static bool TryReadShown(
        IAppDocument document,
        Func<NanoJsonValue, TextRange> rangeOf,
        NanoJsonValue container,
        string name,
        string path,
        out V8ShownValidations? shown,
        [NotNullWhen(false)] out AppFileProblem? problem,
        string? page = null
    )
    {
        shown = null;
        path += "/" + name;
        if (!TryReadMember(rangeOf, container, name, path, NanoJsonType.Array, out NanoJsonValue list, out problem))
        {
            return false;
        }

        if (list.Type == NanoJsonType.Undefined)
        {
            return true;
        }

        var types = new string[list.Count];
        int index = 0;
        foreach (NanoJsonValue item in list.EnumerateArray())
        {
            if (!item.TryGetString(out string type))
            {
                problem = new AppFileProblem(AppFileProblemKind.WrongType, path + "/" + index, rangeOf(item));
                return false;
            }

            types[index++] = type;
        }

        shown = new V8ShownValidations(document, list, path, rangeOf(list), new ValueList<string>(types), page);
        return true;
    }

    private static bool TryReadMember(
        Func<NanoJsonValue, TextRange> rangeOf,
        NanoJsonValue container,
        string name,
        string path,
        NanoJsonType type,
        out NanoJsonValue value,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        value = default;
        problem = null;
        int count = AppFileJson.Find(container, name, out NanoJsonProperty written, exactCase: true);
        if (count > 1)
        {
            problem = new AppFileProblem(AppFileProblemKind.Repeated, path, rangeOf(written.Value));
            return false;
        }

        if (count == 0 || written.Value.Type == NanoJsonType.Null)
        {
            return true;
        }

        if (written.Value.Type != type)
        {
            problem = new AppFileProblem(AppFileProblemKind.WrongType, path, rangeOf(written.Value));
            return false;
        }

        value = written.Value;
        return true;
    }
}

/// <summary>
/// How wide a component, its label and its input are on screens of each size, in twelfths of the width of the page.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8Grid
{
    internal V8Grid(bool hasXl)
    {
        HasXl = hasXl;
    }

    /// <summary>
    /// Whether the grid, or a grid inside it, gives a width for the widest screens (<c>xl</c>). v9 has no such size:
    /// its widest is that of large screens (<c>lg</c>), and it gives that width to the widest screens too.
    /// </summary>
    public bool HasXl { get; }
}

/// <summary>
/// A heading. It is written with the type <c>Header</c>, and in newer versions of the app frontend with
/// <c>Heading</c>, which is all that v9 knows.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8Header : V8LayoutComponent
{
    /// <summary>The type that v9 does not know.</summary>
    public const string OldType = "Header";

    /// <summary>The type that v9 knows.</summary>
    public const string NewType = "Heading";

    /// <summary>The size a heading without a size is shown at.</summary>
    public const string DefaultSize = "S";

    internal V8Header(V8LayoutComponent component, string? size)
        : base(component)
    {
        Size = size;
    }

    /// <summary>The size the heading is shown at, or <c>null</c> for <see cref="DefaultSize"/>.</summary>
    public string? Size { get; }
}

/// <summary>
/// A date picker. v8 stores the time with the date unless it is told not to, and reads a format written with the
/// tokens of Moment.js as well as with those of Unicode.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8Datepicker : V8LayoutComponent
{
    /// <summary>The type of a date picker.</summary>
    public const string ComponentType = "Datepicker";

    internal V8Datepicker(V8LayoutComponent component, bool? timeStamp, string? format)
        : base(component)
    {
        TimeStamp = timeStamp;
        Format = format;
    }

    /// <summary>
    /// Whether the time is stored with the date, or <c>null</c> when that is not written, and the time is stored.
    /// </summary>
    public bool? TimeStamp { get; }

    /// <summary>The format the date is shown and typed in, or <c>null</c> for that of the person's language.</summary>
    public string? Format { get; }
}

/// <summary>The buttons that go to the next page and the one before. v8 shows the back button only when told to.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8NavigationButtons : V8LayoutComponent
{
    /// <summary>The type of navigation buttons.</summary>
    public const string ComponentType = "NavigationButtons";

    internal V8NavigationButtons(
        V8LayoutComponent component,
        bool? showBackButton,
        V8ShownValidations? validateOnNext,
        V8ShownValidations? validateOnPrevious
    )
        : base(component)
    {
        ShowBackButton = showBackButton;
        ValidateOnNext = validateOnNext;
        ValidateOnPrevious = validateOnPrevious;
    }

    /// <summary>Whether the back button is shown, or <c>null</c> when that is not written, and it is not.</summary>
    public bool? ShowBackButton { get; }

    /// <summary>The validations shown when a person goes to the next page, or <c>null</c> when none are listed.</summary>
    public V8ShownValidations? ValidateOnNext { get; }

    /// <summary>
    /// The validations shown when a person goes to the page before, or <c>null</c> when none are listed.
    /// </summary>
    public V8ShownValidations? ValidateOnPrevious { get; }
}

/// <summary>The list of the pages of a form, which a person goes to another page with.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8NavigationBar : V8LayoutComponent
{
    /// <summary>The type of a navigation bar.</summary>
    public const string ComponentType = "NavigationBar";

    internal V8NavigationBar(
        V8LayoutComponent component,
        V8ShownValidations? validateOnForward,
        V8ShownValidations? validateOnBackward
    )
        : base(component)
    {
        ValidateOnForward = validateOnForward;
        ValidateOnBackward = validateOnBackward;
    }

    /// <summary>The validations shown when a person goes to a later page, or <c>null</c> when none are listed.</summary>
    public V8ShownValidations? ValidateOnForward { get; }

    /// <summary>
    /// The validations shown when a person goes to an earlier page, or <c>null</c> when none are listed.
    /// </summary>
    public V8ShownValidations? ValidateOnBackward { get; }
}

/// <summary>
/// A group of components that does not repeat, or one that the app library reads as repeating, written the way of
/// apps older than the type <c>RepeatingGroup</c>.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8Group : V8LayoutComponent
{
    /// <summary>The type of a group.</summary>
    public const string ComponentType = "Group";

    internal V8Group(
        V8LayoutComponent component,
        bool repeats,
        ValueList<string> textResourceBindingNames,
        bool hasDataModelBindings
    )
        : base(component)
    {
        Repeats = repeats;
        TextResourceBindingNames = textResourceBindingNames;
        HasDataModelBindings = hasDataModelBindings;
    }

    /// <summary>
    /// Whether the app library reads it as a repeating group: when it has a <c>maxCount</c> other than 1.
    /// </summary>
    public bool Repeats { get; }

    /// <summary>The names of its text resource bindings, in the order they are written.</summary>
    public ValueList<string> TextResourceBindingNames { get; }

    /// <summary>
    /// Whether it has data model bindings. The app frontend reads them only on a group that repeats. The app library
    /// removes the data they bind when the group is hidden.
    /// </summary>
    public bool HasDataModelBindings { get; }
}

/// <summary>A summary of a component, a page or a task, with overrides of how it shows each component.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8Summary2 : V8LayoutComponent
{
    /// <summary>The type of a summary.</summary>
    public const string ComponentType = "Summary2";

    internal V8Summary2(V8LayoutComponent component, bool overridesSayCompact, ValueList<string> overrideComponentTypes)
        : base(component)
    {
        OverridesSayCompact = overridesSayCompact;
        OverrideComponentTypes = overrideComponentTypes;
    }

    /// <summary>
    /// Whether an override says whether the summary is compact (<c>isCompact</c>), which the app frontend reads only
    /// on the summary itself.
    /// </summary>
    public bool OverridesSayCompact { get; }

    /// <summary>The component types named in the summary's overrides (<c>componentType</c>), in the order written.</summary>
    public ValueList<string> OverrideComponentTypes { get; }
}

/// <summary>One action of a <see cref="V8CustomButton"/>.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8CustomButtonAction
{
    internal V8CustomButtonAction(int index, string? id, string? type, V8ShownValidations? validation)
    {
        Index = index;
        Id = id;
        Type = type;
        Validation = validation;
    }

    /// <summary>The 0-based position in the button's <c>actions</c> list.</summary>
    public int Index { get; }

    /// <summary>The action's <c>id</c>, or <c>null</c> when not written as text.</summary>
    public string? Id { get; }

    /// <summary>The action's <c>type</c> (such as <c>ClientAction</c> or <c>ServerAction</c>), or <c>null</c>.</summary>
    public string? Type { get; }

    /// <summary>The validations shown before the action runs, or <c>null</c> when none are listed.</summary>
    public V8ShownValidations? Validation { get; }
}

/// <summary>A button that runs actions, some of which leave the page.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8CustomButton : V8LayoutComponent
{
    /// <summary>The type of a custom button.</summary>
    public const string ComponentType = "CustomButton";

    internal V8CustomButton(V8LayoutComponent component, ValueList<V8CustomButtonAction> actions)
        : base(component)
    {
        Actions = actions;
        ActionValidations = [.. actions.Select(action => action.Validation).OfType<V8ShownValidations>()];
    }

    /// <summary>The actions configured on the button, in the order they are written.</summary>
    public ValueList<V8CustomButtonAction> Actions { get; }

    /// <summary>
    /// The validations its actions show before they run, for each action that lists them, in the order the actions
    /// are written.
    /// </summary>
    public ValueList<V8ShownValidations> ActionValidations { get; }
}

/// <summary>
/// A component a person types into: <c>Input</c>, <c>TextArea</c> or <c>Address</c>. v8 can be told to save what is
/// typed while it is typed, or not to, and how long to wait before it does.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8TypingComponent : V8LayoutComponent
{
    internal V8TypingComponent(V8LayoutComponent component, bool? saveWhileTyping)
        : base(component)
    {
        SaveWhileTyping = saveWhileTyping;
    }

    /// <summary>
    /// Whether what is typed is saved while it is typed, when that is written as <c>true</c> or <c>false</c>. It is
    /// <c>null</c> when nothing is written, and when how long to wait is: then it is saved while it is typed.
    /// </summary>
    public bool? SaveWhileTyping { get; }
}

/// <summary>
/// A lookup of an organization by its number. v8 knows it by the type <c>OrganisationLookup</c> and its data model
/// bindings by names in snake case, and v9 knows it by <c>OrganizationLookup</c> and its bindings by names in camel
/// case. A page written for a test version of v9 spells the type and the bindings with a z, and the bindings in snake
/// case.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8OrganisationLookup : V8LayoutComponent
{
    /// <summary>The type that v9 does not know.</summary>
    public const string OldType = "OrganisationLookup";

    /// <summary>The type that v9 knows.</summary>
    public const string NewType = "OrganizationLookup";

    internal V8OrganisationLookup(V8LayoutComponent component, ValueList<string> dataModelBindingNames)
        : base(component)
    {
        DataModelBindingNames = dataModelBindingNames;
    }

    /// <summary>The names of its data model bindings, in the order they are written.</summary>
    public ValueList<string> DataModelBindingNames { get; }
}

/// <summary>
/// A list of the items of a subform. Each item is filled in with the pages of another layout set, which only that
/// list shows.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8Subform : V8LayoutComponent
{
    /// <summary>The type of a subform list.</summary>
    public const string ComponentType = "Subform";

    internal V8Subform(V8LayoutComponent component, string? layoutSet)
        : base(component)
    {
        LayoutSet = layoutSet;
    }

    /// <summary>The id of the layout set its items are filled in with, or <c>null</c> when it names none.</summary>
    public string? LayoutSet { get; }
}

/// <summary>
/// A lookup of a person by their national identity number. v8 knows its data model bindings by names in snake case,
/// and v9 by names in camel case.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8PersonLookup : V8LayoutComponent
{
    /// <summary>The type of a person lookup.</summary>
    public const string ComponentType = "PersonLookup";

    internal V8PersonLookup(V8LayoutComponent component, ValueList<string> dataModelBindingNames)
        : base(component)
    {
        DataModelBindingNames = dataModelBindingNames;
    }

    /// <summary>The names of its data model bindings, in the order they are written.</summary>
    public ValueList<string> DataModelBindingNames { get; }
}

/// <summary>
/// A group of components that is repeated for each item of a list. v8 knows the texts of its buttons by names in
/// snake case, and v9 by names in camel case.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8RepeatingGroup : V8LayoutComponent
{
    /// <summary>The type of a repeating group.</summary>
    public const string ComponentType = "RepeatingGroup";

    internal V8RepeatingGroup(
        V8LayoutComponent component,
        ValueList<string> textResourceBindingNames,
        V8ShownValidations? validateOnSaveRow
    )
        : base(component)
    {
        TextResourceBindingNames = textResourceBindingNames;
        ValidateOnSaveRow = validateOnSaveRow;
    }

    /// <summary>The names of its text resource bindings, in the order they are written.</summary>
    public ValueList<string> TextResourceBindingNames { get; }

    /// <summary>
    /// The validations shown when a person saves and closes an item, or <c>null</c> when none are listed.
    /// </summary>
    public V8ShownValidations? ValidateOnSaveRow { get; }
}

/// <summary>
/// What a component says of whether a person must fill it in (<c>required</c>) or may change it (<c>readOnly</c>), on a
/// type of component that v9 does not take one of them on. A component that says how many items a person must add says
/// it with a count of its own in v9.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8FormProperties
{
    internal V8FormProperties(V8Required? required, bool hasReadOnly, V8MinimumCount? minimumCount)
    {
        Required = required;
        HasReadOnly = hasReadOnly;
        MinimumCount = minimumCount;
    }

    /// <summary>
    /// What it says under <c>required</c>, on a type that v9 does not take it on, or <c>null</c> when nothing is
    /// written there or the type takes it.
    /// </summary>
    public V8Required? Required { get; }

    /// <summary>Whether it says whether it can be changed, on a type that v9 does not take that on.</summary>
    public bool HasReadOnly { get; }

    /// <summary>
    /// The least number of items a person must add, for a file upload or a repeating group, or <c>null</c> for any
    /// other component.
    /// </summary>
    public V8MinimumCount? MinimumCount { get; }
}

/// <summary>What a component says under <c>required</c>.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
enum V8Required
{
    /// <summary><c>false</c>.</summary>
    False,

    /// <summary><c>true</c>.</summary>
    True,

    /// <summary>An expression, which says it while the form is filled in.</summary>
    Expression,

    /// <summary>Anything else, which the app frontend does not read.</summary>
    Other,
}

/// <summary>The least number of items a component says a person must add, and the name it says it under.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8MinimumCount
{
    internal V8MinimumCount(string name, int? value)
    {
        Name = name;
        Value = value;
    }

    /// <summary>The name of the count, such as <c>minNumberOfAttachments</c>.</summary>
    public string Name { get; }

    /// <summary>
    /// The count, 0 when it is not written, or <c>null</c> when it is not a whole number, such as an expression.
    /// </summary>
    public int? Value { get; }
}

/// <summary>
/// What a component of a v8 layout page has that v9 removed: properties it read in their place in v8, and properties
/// v9 does not take on the type of the component.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8RemovedProperties
{
    /// <summary>The mode that makes a button start an instance.</summary>
    public const string InstantiateMode = "instantiate";

    internal V8RemovedProperties(
        string? buttonMode,
        V8Mapping? mapping,
        V8SummaryField? bindingToShowInSummary,
        bool hasRenderAsSummary,
        bool hasForceShowInSummary,
        ValueList<string> texts
    )
    {
        ButtonMode = buttonMode;
        Mapping = mapping;
        BindingToShowInSummary = bindingToShowInSummary;
        HasRenderAsSummary = hasRenderAsSummary;
        HasForceShowInSummary = hasForceShowInSummary;
        Texts = texts;
    }

    /// <summary>
    /// What a button does (<c>mode</c>), or <c>null</c> when that is not written. A button that starts an instance is
    /// a component of its own type in v9, and the others take no mode.
    /// </summary>
    public string? ButtonMode { get; }

    /// <summary>The fields of the data model a component maps to query parameters, or <c>null</c> when it has none.</summary>
    public V8Mapping? Mapping { get; }

    /// <summary>The field a list shows in its summary, or <c>null</c> when that is not written.</summary>
    public V8SummaryField? BindingToShowInSummary { get; }

    /// <summary>
    /// Whether it says whether it is shown as its summary (<c>renderAsSummary</c>), on a type that v9 does not take
    /// that on.
    /// </summary>
    public bool HasRenderAsSummary { get; }

    /// <summary>
    /// Whether it says whether a summary shows it when it has nothing in it (<c>forceShowInSummary</c>), on a type
    /// that v9 does not take that on.
    /// </summary>
    public bool HasForceShowInSummary { get; }

    /// <summary>
    /// The names of its text resource bindings that v9 does not take on its type: every one on a divider, and the
    /// titles of a summary on a component that has none.
    /// </summary>
    public ValueList<string> Texts { get; }
}

/// <summary>
/// The fields of the data model a component maps to the query parameters it fetches with (<c>mapping</c>). v9 takes
/// each query parameter as an expression instead, and a payment's as what makes it fetch again.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8Mapping
{
    internal V8Mapping(string target, ValueList<V8MappedField> fields, ValueList<string> existing)
    {
        Target = target;
        Fields = fields;
        Existing = existing;
    }

    /// <summary>The name v9 takes the parameters under: <c>queryParameters</c>, or <c>refetchDependencies</c>.</summary>
    public string Target { get; }

    /// <summary>
    /// Whether the parameters are those of payment details, which v9 does not fetch with but fetches the order again
    /// when they change (<c>refetchDependencies</c>).
    /// </summary>
    public bool Refetches => Target == V8LayoutParser.RefetchDependenciesName;

    /// <summary>Each field and the parameter it is mapped to, in the order they are written.</summary>
    public ValueList<V8MappedField> Fields { get; }

    /// <summary>The names of the parameters the component has under <see cref="Target"/> already.</summary>
    public ValueList<string> Existing { get; }
}

/// <summary>A field of the data model, and the name of the query parameter it is mapped to.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8MappedField
{
    internal V8MappedField(string field, string? parameter)
    {
        Field = field;
        Parameter = parameter;
    }

    /// <summary>The path of the field in the data model, as v8 writes it.</summary>
    public string Field { get; }

    /// <summary>The name of the query parameter, or <c>null</c> when it is not written as a text.</summary>
    public string? Parameter { get; }
}

/// <summary>
/// The field of the data model a list shows in its summary, which v8 names by its path (<c>bindingToShowInSummary</c>)
/// and v9 by the name of the data model binding that binds it (<c>summaryBinding</c>).
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8SummaryField
{
    internal V8SummaryField(string field, string? bindingName, bool hasSummaryBinding)
    {
        Field = field;
        BindingName = bindingName;
        HasSummaryBinding = hasSummaryBinding;
    }

    /// <summary>The path of the field.</summary>
    public string Field { get; }

    /// <summary>The name of the first data model binding of the list that binds the field, or <c>null</c> when none does.</summary>
    public string? BindingName { get; }

    /// <summary>Whether the list says which binding to show in v9's way too.</summary>
    public bool HasSummaryBinding { get; }
}

/// <summary>An option listed on a component, which a person chooses by what it says.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8Option
{
    internal V8Option(string? value) => Value = value;

    /// <summary>
    /// The value a choice of the option writes into the data model, when it is written once as a text. <c>null</c>
    /// when it is written otherwise, such as a number, <c>true</c> or <c>false</c>, or not at all.
    /// </summary>
    public string? Value { get; }
}

/// <summary>The field of the data model a component binds its value to (<c>simpleBinding</c>).</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8SimpleBinding
{
    internal V8SimpleBinding(string field, string? dataType)
    {
        Field = field;
        DataType = dataType;
    }

    /// <summary>
    /// The path of the field. In a repeating group, the path is to the field of each row, without the row.
    /// </summary>
    public string Field { get; }

    /// <summary>
    /// The data type whose data model has the field, or <c>null</c> for the data type the layout set fills in.
    /// </summary>
    public string? DataType { get; }
}

/// <summary>A call of an expression function that names a component or page, and its string target when constant.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8LayoutReference
{
    internal V8LayoutReference(string function, string? target)
    {
        Function = function;
        Target = target;
    }

    /// <summary>The expression function name (<c>component</c>, <c>displayValue</c>, <c>linkToComponent</c>, or <c>linkToPage</c>).</summary>
    public string Function { get; }

    /// <summary>The constant component or page name, or <c>null</c> when the argument is an expression.</summary>
    public string? Target { get; }
}

/// <summary>A reference found inside a page-level property under <c>data</c> (other than <c>layout</c>).</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8PageReference
{
    internal V8PageReference(string propertyName, V8LayoutReference reference)
    {
        PropertyName = propertyName;
        Reference = reference;
    }

    /// <summary>The name of the property under <c>data</c>.</summary>
    public string PropertyName { get; }

    /// <summary>The reference found inside that property.</summary>
    public V8LayoutReference Reference { get; }
}

/// <summary>The <c>target</c> object of a <c>Summary2</c> component.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8Summary2Target
{
    internal V8Summary2Target(string? type, string? id, bool hasTaskId)
    {
        Type = type;
        Id = id;
        HasTaskId = hasTaskId;
    }

    /// <summary>The target <c>type</c>, or <c>null</c> when absent (defaults to <c>component</c>).</summary>
    public string? Type { get; }

    /// <summary>The target <c>id</c>, or <c>null</c> when absent.</summary>
    public string? Id { get; }

    /// <summary>Whether <c>target.taskId</c> is already written.</summary>
    public bool HasTaskId { get; }
}

/// <summary>A legacy <c>Summary</c> component parsed for conversion to <c>Summary2</c>.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8LegacySummary
{
    internal V8LegacySummary(
        string componentRef,
        ValueList<string>? excludedChildren,
        bool hasExcludedChildren,
        ValueList<string> droppedProperties
    )
    {
        ComponentRef = componentRef;
        ExcludedChildren = excludedChildren;
        HasExcludedChildren = hasExcludedChildren;
        DroppedProperties = droppedProperties;
    }

    /// <summary>The id of the component the summary displays.</summary>
    public string ComponentRef { get; }

    /// <summary>The ids of excluded children, or <c>null</c> when <c>excludedChildren</c> is absent.</summary>
    public ValueList<string>? ExcludedChildren { get; }

    /// <summary>Whether <c>excludedChildren</c> is written on the component.</summary>
    public bool HasExcludedChildren { get; }

    /// <summary>Summary-only properties present on the component that <c>Summary2</c> has no counterpart for.</summary>
    public ValueList<string> DroppedProperties { get; }
}
