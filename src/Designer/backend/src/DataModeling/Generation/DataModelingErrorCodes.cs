#nullable enable
namespace Altinn.Studio.DataModeling.Generation;

/// <summary>
/// The error codes that data modeling errors are reported with.
/// </summary>
public static class DataModelingErrorCodes
{
    public const string CsharpGenerationError = "DM_01";
    public const string XmlSchemaConvertError = "DM_02";
    public const string JsonSchemaConvertError = "DM_03";
    public const string ModelMetadataConvertError = "DM_04";
    public const string InvalidXmlError = "DM_05";
    public const string InvalidJsonSchemaError = "DM_06";
    public const string ModelWithTheSameTypeNameExists = nameof(ModelWithTheSameTypeNameExists);
    public const string DataTypeWithTheSameNameExists = nameof(DataTypeWithTheSameNameExists);
}
