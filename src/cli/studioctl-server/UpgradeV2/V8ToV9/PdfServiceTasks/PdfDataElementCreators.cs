using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>Whether anything in the app creates elements of a data type.</summary>
internal enum DataElementCreation
{
    Created,

    /// <summary>The app's code creates elements of a data type it does not name with a constant.</summary>
    Unknown,

    None,
}

/// <summary>A call in the app's C# code that creates a data element whose data type is not a compile-time constant.</summary>
internal sealed record UnknownDataElementCreation(AppPath Path, int Line, string Method);

/// <summary>
/// What creates the elements of a data type in a v8 app, which v8 made a task's PDF only for when the instance had
/// one:
/// <list type="bullet">
/// <item>the backend, for a data type with <c>appLogic.autoCreate</c>, one another data type saves its shadow
/// fields to (<c>appLogic.shadowFields.saveToDataType</c>), and a payment task's <c>paymentDataType</c></item>
/// <item>a Subform component, which creates entries of the data type of the layout set it names</item>
/// <item>the app's C# code (calls to <c>IDataClient.InsertFormData</c>/<c>InsertBinaryData</c>,
/// <c>IInstanceDataMutator.AddFormDataElement</c>/<c>AddBinaryDataElement</c>, and
/// <c>IDataService.InsertJsonObject</c>)</item>
/// </list>
/// </summary>
internal sealed class PdfDataElementCreators
{
    private static readonly HashSet<string> _creatingMethods = new(StringComparer.Ordinal)
    {
        "InsertFormData",
        "InsertBinaryData",
        "AddFormDataElement",
        "AddBinaryDataElement",
        "InsertJsonObject",
    };

    // The names the creating methods' data type parameter has across their v8 overloads.
    private static readonly HashSet<string> _dataTypeParameters = new(StringComparer.Ordinal)
    {
        "dataType",
        "dataTypeString",
        "dataTypeId",
    };

    // The position of the data type in every overload of a creating method, where they agree.
    private static readonly Dictionary<string, int> _dataTypePositions = new(StringComparer.Ordinal)
    {
        ["AddFormDataElement"] = 0,
        ["AddBinaryDataElement"] = 0,
        ["InsertJsonObject"] = 1,
    };

    private readonly HashSet<string> _created;

    private PdfDataElementCreators(HashSet<string> created, ValueList<UnknownDataElementCreation> unknownCreations)
    {
        _created = created;
        UnknownCreations = unknownCreations;
    }

    public ValueList<UnknownDataElementCreation> UnknownCreations { get; }

    public DataElementCreation Of(string dataTypeId)
    {
        if (_created.Contains(dataTypeId))
            return DataElementCreation.Created;

        return UnknownCreations.Count > 0 ? DataElementCreation.Unknown : DataElementCreation.None;
    }

    public static PdfDataElementCreators Find(
        FormsApplicationMetadataDocument metadata,
        FormsProcessDocument process,
        ValueList<OpenFile<FormsLayoutDocument>> layouts,
        Func<string, string?> findDataTypeForLayoutSet,
        ValueList<CSharpSource> code
    )
    {
        var created = new HashSet<string>(StringComparer.Ordinal);
        CollectBackendCreated(metadata, created);
        CollectPaymentDataTypes(process, created);
        CollectSubformDataTypes(layouts, findDataTypeForLayoutSet, created);
        var unknown = CollectCodeCreated(code, created);
        return new PdfDataElementCreators(created, unknown);
    }

    private static void CollectBackendCreated(FormsApplicationMetadataDocument metadata, HashSet<string> created)
    {
        var parser = new V8ApplicationMetadataParser(metadata);
        foreach (var entry in metadata.DataTypes)
        {
            if (parser.TryParse(entry, out var dataType, out _))
            {
                if (dataType.AutoCreate)
                    created.Add(dataType.Id);
                if (dataType.SaveShadowFieldsTo is { Length: > 0 } target)
                    created.Add(target);
            }
            else if (
                parser.TryParseAppLogic(entry, out var logic, out _)
                && logic?.SaveShadowFieldsTo is { Length: > 0 } fallbackTarget
            )
            {
                created.Add(fallbackTarget);
            }
        }
    }

    private static void CollectPaymentDataTypes(FormsProcessDocument process, HashSet<string> created)
    {
        var parser = new V9ProcessParser(process);
        foreach (var task in process.Tasks)
        {
            if (parser.TryParse(task, out var read, out _) && read.PaymentDataType is { Length: > 0 } paymentDataType)
                created.Add(paymentDataType);
        }
    }

    private static void CollectSubformDataTypes(
        ValueList<OpenFile<FormsLayoutDocument>> layouts,
        Func<string, string?> findDataTypeForLayoutSet,
        HashSet<string> created
    )
    {
        foreach (var page in layouts)
        {
            var parser = new V8LayoutParser(page.Document);
            foreach (var component in page.Document.Components)
            {
                if (
                    parser.TryParse(component, out var read, out _)
                    && read is V8Subform { LayoutSet: { Length: > 0 } layoutSet }
                    && findDataTypeForLayoutSet(layoutSet) is { Length: > 0 } dataType
                )
                {
                    created.Add(dataType);
                }
            }
        }
    }

    private static ValueList<UnknownDataElementCreation> CollectCodeCreated(
        ValueList<CSharpSource> code,
        HashSet<string> created
    )
    {
        var unknown = new List<UnknownDataElementCreation>();
        foreach (var file in code)
        {
            foreach (var invocation in file.Root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                var name = InvokedName(invocation);
                if (name is null || !_creatingMethods.Contains(name.Identifier.Text))
                    continue;

                var (creates, dataType) = file.Semantics is { } semantics
                    ? SemanticDataType(semantics, invocation, name.Identifier.Text)
                    : (true, SyntaxDataType(name.Identifier.Text, invocation.ArgumentList));
                if (!creates)
                    continue;

                if (dataType is not null)
                {
                    created.Add(dataType);
                }
                else
                {
                    var line = name.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                    unknown.Add(new UnknownDataElementCreation(file.Path, line, name.Identifier.Text));
                }
            }
        }

        return [.. unknown];
    }

    private static SimpleNameSyntax? InvokedName(InvocationExpressionSyntax invocation) =>
        invocation.Expression switch
        {
            MemberAccessExpressionSyntax access => access.Name,
            MemberBindingExpressionSyntax binding => binding.Name,
            SimpleNameSyntax simple => simple,
            _ => null,
        };

    private static (bool Creates, string? DataType) SemanticDataType(
        SemanticModel semantics,
        InvocationExpressionSyntax invocation,
        string methodName
    )
    {
        if (semantics.GetSymbolInfo(invocation).Symbol is not IMethodSymbol method)
            return (true, SyntaxDataType(methodName, invocation.ArgumentList));

        if (!AppLibrary.Declares(method.ReducedFrom ?? method))
            return (false, null);

        var argument = (semantics.GetOperation(invocation) as IInvocationOperation)?.Arguments.FirstOrDefault(
            argument => argument.Parameter is { } parameter && _dataTypeParameters.Contains(parameter.Name)
        );
        return
            argument is { Parameter.Type.SpecialType: SpecialType.System_String }
            && argument.Value.ConstantValue is { HasValue: true, Value: string dataType }
            ? (true, dataType)
            : (true, null);
    }

    private static string? SyntaxDataType(string method, ArgumentListSyntax arguments)
    {
        var list = arguments.Arguments;
        var expression =
            list.FirstOrDefault(a =>
                a.NameColon is { } nameColon && _dataTypeParameters.Contains(nameColon.Name.Identifier.Text)
            )?.Expression
            ?? (
                _dataTypePositions.TryGetValue(method, out var index)
                && index < list.Count
                && list[index].NameColon is null
                    ? list[index].Expression
                    : null
            );
        return expression is LiteralExpressionSyntax { Token.Value: string dataType } ? dataType : null;
    }
}
