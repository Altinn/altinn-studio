#nullable enable
using System.Collections.Generic;
using System.Linq;

namespace Altinn.Studio.DataModeling.Generation;

/// <summary>
/// The C# class of an app's data model, as the class reference of its data type in the application metadata
/// names it.
/// </summary>
public static class DataModelClassRef
{
    /// <summary>
    /// The namespace that generated data model classes are in.
    /// </summary>
    public const string ModelNamespace = "Altinn.App.Models";

    /// <summary>
    /// The class reference of a class directly in <see cref="ModelNamespace"/>, which data models of older apps have.
    /// </summary>
    public static string Flat(string typeName) => $"{ModelNamespace}.{typeName}";

    /// <summary>
    /// The class reference of a class in a namespace of its own, named after the class.
    /// </summary>
    public static string Separate(string typeName) => $"{ModelNamespace}.{typeName}.{typeName}";

    /// <summary>
    /// Whether the class gets a namespace of its own. It does unless a data type already has the class directly in
    /// <see cref="ModelNamespace"/>, so that an existing data model keeps its class reference.
    /// </summary>
    /// <param name="dataTypes">The data types of the app.</param>
    /// <param name="typeName">The data model's root type name, which is also its C# class name.</param>
    public static bool NeedsSeparateNamespace(IEnumerable<AppDataType> dataTypes, string typeName)
    {
        string flat = Flat(typeName);
        return dataTypes.All(dataType => dataType.ClassRef != flat);
    }

    /// <summary>
    /// The class reference that the data type of a data model with this class gets.
    /// </summary>
    /// <param name="dataTypes">The data types of the app.</param>
    /// <param name="typeName">The data model's root type name, which is also its C# class name.</param>
    public static string For(IEnumerable<AppDataType> dataTypes, string typeName)
    {
        return NeedsSeparateNamespace(dataTypes, typeName) ? Separate(typeName) : Flat(typeName);
    }

    /// <summary>
    /// Refuses a new data model whose C# class a data type in the app already has. Both models' C# files would declare
    /// the class, so the app would not build.
    /// </summary>
    /// <param name="dataTypes">The data types of the app.</param>
    /// <param name="typeName">The new data model's root type name, which is also its C# class name.</param>
    /// <exception cref="ModelWithTheSameBaseTypeAlreadyExists">A data type has the class.</exception>
    public static void ThrowIfAnotherDataTypeHasClass(IEnumerable<AppDataType> dataTypes, string typeName)
    {
        string flat = Flat(typeName);
        string separate = Separate(typeName);
        if (dataTypes.Any(dataType => dataType.ClassRef == flat || dataType.ClassRef == separate))
        {
            throw new ModelWithTheSameBaseTypeAlreadyExists();
        }
    }
}
