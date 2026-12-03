#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using System.Xml;
using System.Xml.Schema;
using Altinn.Studio.DataModeling.Converter.Csharp;
using Altinn.Studio.DataModeling.Converter.Interfaces;
using Altinn.Studio.DataModeling.Converter.Json;
using Altinn.Studio.DataModeling.Converter.Json.Strategy;
using Altinn.Studio.DataModeling.Converter.Metadata;
using Altinn.Studio.DataModeling.Json;
using Altinn.Studio.DataModeling.Json.Keywords;
using Altinn.Studio.DataModeling.Metamodel;
using Json.Schema;

namespace Altinn.Studio.DataModeling.Generation;

/// <summary>
/// A data type as the application metadata of an app lists it.
/// </summary>
/// <param name="Id">The id of the data type.</param>
/// <param name="ClassRef">The class reference in its <c>appLogic</c>, or null if it has none.</param>
public sealed record AppDataType(string Id, string? ClassRef);

/// <summary>
/// What to generate the files of an app data model from.
/// </summary>
/// <param name="ModelName">The name of the data model, which is also the id of its data type.</param>
/// <param name="JsonSchema">The JSON schema of the data model.</param>
/// <param name="DataTypes">The data types of the app as they are before the data model is added.</param>
/// <param name="UseNullableReferenceTypes">The <c>useNullableReferenceTypes</c> setting of the app.</param>
public sealed record AppDataModelRequest(
    string ModelName,
    string JsonSchema,
    IReadOnlyCollection<AppDataType> DataTypes,
    bool UseNullableReferenceTypes
)
{
    /// <summary>
    /// Refuses a new data model whose name another data type has, or whose C# class another data type has. A data
    /// type with the model's name that has a class reference is the data model itself, which is not refused.
    /// </summary>
    public bool RefuseConflictsOfNewModel { get; init; }
}

/// <summary>
/// The files of an app data model and the class reference of its data type.
/// </summary>
/// <param name="JsonSchema">The text of <c>&lt;name&gt;.schema.json</c>.</param>
/// <param name="CsharpClasses">The text of <c>&lt;name&gt;.cs</c>.</param>
/// <param name="Xsd">The text of <c>&lt;name&gt;.xsd</c>.</param>
/// <param name="ClassRef">The class reference that the data type of the model gets in the application metadata.</param>
public sealed record AppDataModel(string JsonSchema, string CsharpClasses, string Xsd, string ClassRef);

/// <summary>
/// Generates the files of an app data model from its JSON schema. The same input gives the same text on every
/// operating system and under every culture.
/// </summary>
public sealed class AppDataModelGenerator
{
    private const string NewLine = "\n";

    private static readonly JsonSerializerOptions s_jsonSchemaSerializerOptions = new()
    {
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.BasicLatin, UnicodeRanges.Latin1Supplement),
        WriteIndented = true,
        NewLine = NewLine,
    };

    private readonly IJsonSchemaToXmlSchemaConverter _jsonSchemaToXmlSchemaConverter;
    private readonly IModelMetadataToCsharpConverter _modelMetadataToCsharpConverter;

    /// <summary>
    /// Creates a generator with the default converters.
    /// </summary>
    public AppDataModelGenerator()
        : this(
            new JsonSchemaToXmlSchemaConverter(new JsonSchemaNormalizer()),
            new JsonMetadataToCsharpConverter(new CSharpGenerationSettings())
        ) { }

    /// <summary>
    /// Creates a generator with the given converters.
    /// </summary>
    public AppDataModelGenerator(
        IJsonSchemaToXmlSchemaConverter jsonSchemaToXmlSchemaConverter,
        IModelMetadataToCsharpConverter modelMetadataToCsharpConverter
    )
    {
        _jsonSchemaToXmlSchemaConverter = jsonSchemaToXmlSchemaConverter;
        _modelMetadataToCsharpConverter = modelMetadataToCsharpConverter;
    }

    /// <summary>
    /// Generates the normalized JSON schema, the C# classes and the XSD of an app data model, and the class
    /// reference of its data type.
    /// </summary>
    /// <exception cref="DataTypeWithTheSameNameExists">
    /// <see cref="AppDataModelRequest.RefuseConflictsOfNewModel"/> is set and another data type has the name.
    /// </exception>
    /// <exception cref="ModelWithTheSameBaseTypeAlreadyExists">
    /// <see cref="AppDataModelRequest.RefuseConflictsOfNewModel"/> is set and another data type has the class.
    /// </exception>
    public AppDataModel Generate(AppDataModelRequest request)
    {
        return WithInvariantCulture(() =>
        {
            JsonSchema jsonSchema = Parse(request.JsonSchema);
            string jsonSchemaText = SerializeJsonSchemaCore(jsonSchema);
            ModelMetadata modelMetadata = CreateModelMetadataCore(jsonSchema, jsonSchemaText);
            string typeName = modelMetadata.GetRootElement().TypeName;
            if (request.RefuseConflictsOfNewModel)
            {
                ThrowIfNewModelConflicts(request.DataTypes, request.ModelName, typeName);
            }

            string csharpClasses = CreateCsharpClasses(
                modelMetadata,
                request.DataTypes,
                request.UseNullableReferenceTypes
            );
            XmlSchema xsd = _jsonSchemaToXmlSchemaConverter.Convert(jsonSchema);

            return new AppDataModel(
                jsonSchemaText,
                csharpClasses,
                SerializeXsdCore(xsd),
                DataModelClassRef.For(request.DataTypes, typeName)
            );
        });
    }

    /// <summary>
    /// Generates the C# classes of an app data model.
    /// </summary>
    /// <param name="jsonSchema">The JSON schema, which selects the conversion strategy.</param>
    /// <param name="jsonSchemaText">The text of the JSON schema, which the model metadata is read from.</param>
    /// <param name="dataTypes">The data types of the app.</param>
    /// <param name="useNullableReferenceTypes">The <c>useNullableReferenceTypes</c> setting of the app.</param>
    public string GenerateCsharpClasses(
        JsonSchema jsonSchema,
        string jsonSchemaText,
        IReadOnlyCollection<AppDataType> dataTypes,
        bool useNullableReferenceTypes
    )
    {
        return WithInvariantCulture(() =>
            CreateCsharpClasses(
                CreateModelMetadataCore(jsonSchema, jsonSchemaText),
                dataTypes,
                useNullableReferenceTypes
            )
        );
    }

    /// <summary>
    /// Reads the model metadata that the C# classes are generated from.
    /// </summary>
    /// <param name="jsonSchema">The JSON schema, which selects the conversion strategy.</param>
    /// <param name="jsonSchemaText">The text of the JSON schema, which the model metadata is read from.</param>
    public static ModelMetadata CreateModelMetadata(JsonSchema jsonSchema, string jsonSchemaText)
    {
        return WithInvariantCulture(() => CreateModelMetadataCore(jsonSchema, jsonSchemaText));
    }

    /// <summary>
    /// Serializes a JSON schema to the text of its <c>.schema.json</c> file.
    /// </summary>
    public static string SerializeJsonSchema(JsonSchema jsonSchema)
    {
        return WithInvariantCulture(() => SerializeJsonSchemaCore(jsonSchema));
    }

    /// <summary>
    /// Gives the text of the <c>.schema.json</c> file that Altinn Studio writes for a JSON schema.
    /// </summary>
    public static string NormalizeJsonSchema(string jsonSchema)
    {
        return WithInvariantCulture(() => SerializeJsonSchemaCore(Parse(jsonSchema)));
    }

    /// <summary>
    /// Serializes an XSD to the text of its file.
    /// </summary>
    public static string SerializeXsd(XmlSchema xmlSchema)
    {
        return WithInvariantCulture(() => SerializeXsdCore(xmlSchema));
    }

    private static JsonSchema Parse(string jsonSchema)
    {
        JsonSchemaKeywords.RegisterXsdKeywords();
        return JsonSchemaKeywords.FromText(jsonSchema);
    }

    private static string SerializeJsonSchemaCore(JsonSchema jsonSchema)
    {
        return JsonSerializer.Serialize(jsonSchema, s_jsonSchemaSerializerOptions);
    }

    private static ModelMetadata CreateModelMetadataCore(JsonSchema jsonSchema, string jsonSchemaText)
    {
        var strategy = JsonSchemaConverterStrategyFactory.SelectStrategy(jsonSchema);
        var metamodelConverter = new JsonSchemaToMetamodelConverter(strategy.GetAnalyzer());
        return metamodelConverter.Convert(jsonSchemaText);
    }

    private static string SerializeXsdCore(XmlSchema xmlSchema)
    {
        string xsd;
        using (var stringWriter = new Utf8StringWriter())
        using (
            var xmlWriter = XmlWriter.Create(
                stringWriter,
                new XmlWriterSettings { Indent = true, NewLineChars = NewLine }
            )
        )
        {
            xmlSchema.Write(xmlWriter);
            xsd = stringWriter.ToString();
        }

        return xsd;
    }

    private static void ThrowIfNewModelConflicts(
        IReadOnlyCollection<AppDataType> dataTypes,
        string modelName,
        string typeName
    )
    {
        bool isExistingModel = dataTypes.Any(dataType => dataType.Id == modelName && dataType.ClassRef is not null);
        if (isExistingModel)
        {
            return;
        }

        AppDataType? dataTypeWithTheName = dataTypes.FirstOrDefault(dataType =>
            string.Equals(dataType.Id, modelName, StringComparison.OrdinalIgnoreCase)
        );
        if (dataTypeWithTheName is not null)
        {
            throw new DataTypeWithTheSameNameExists(dataTypeWithTheName.Id);
        }

        DataModelClassRef.ThrowIfAnotherDataTypeHasClass(dataTypes, typeName);
    }

    private string CreateCsharpClasses(
        ModelMetadata modelMetadata,
        IReadOnlyCollection<AppDataType> dataTypes,
        bool useNullableReferenceTypes
    )
    {
        string typeName = modelMetadata.GetRootElement().TypeName;
        string csharpClasses = _modelMetadataToCsharpConverter.CreateModelFromMetadata(
            modelMetadata,
            DataModelClassRef.NeedsSeparateNamespace(dataTypes, typeName),
            useNullableReferenceTypes
        );

        // Only the platform's line break is replaced, so that line breaks in the schema's own text stay as they are.
        return Environment.NewLine == NewLine ? csharpClasses : csharpClasses.Replace(Environment.NewLine, NewLine);
    }

    private static T WithInvariantCulture<T>(Func<T> generate)
    {
        CultureInfo culture = CultureInfo.CurrentCulture;
        CultureInfo uiCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
            return generate();
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = uiCulture;
        }
    }

    private sealed class Utf8StringWriter : StringWriter
    {
        public override Encoding Encoding => Encoding.UTF8;
    }
}
