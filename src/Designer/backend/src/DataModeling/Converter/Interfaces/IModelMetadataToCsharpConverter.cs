using Altinn.Studio.DataModeling.Metamodel;

namespace Altinn.Studio.DataModeling.Converter.Interfaces;

public interface IModelMetadataToCsharpConverter
{
    /// <summary>
    /// Create Model from ServiceMetadata object
    /// </summary>
    /// <param name="serviceMetadata">ServiceMetadata object</param>
    /// <param name="separateNamespaces">Indicates if models should be stored in the separate namespace.</param>
    /// <param name="useNullableReferenceTypes">Whether to add nullable? to reference types</param>
    /// <param name="useRequiredForReferenceTypes">Whether to add [Required] to required reference types, such as strings. Value types always get it.</param>
    /// <returns>The model code in C#</returns>
    public string CreateModelFromMetadata(
        ModelMetadata serviceMetadata,
        bool separateNamespaces,
        bool useNullableReferenceTypes,
        bool useRequiredForReferenceTypes
    );
}
