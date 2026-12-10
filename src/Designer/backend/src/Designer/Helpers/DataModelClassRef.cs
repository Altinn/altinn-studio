using System.Collections.Generic;
using System.Linq;
using Altinn.App.Core.Models;
using Altinn.Studio.DataModeling.Generation;
using GenerationClassRef = Altinn.Studio.DataModeling.Generation.DataModelClassRef;

namespace Altinn.Studio.Designer.Helpers;

/// <summary>
/// The C# class of an app's data model, as the class reference of its data type in the application metadata
/// names it. Reads the data types for <see cref="GenerationClassRef"/>.
/// </summary>
internal static class DataModelClassRef
{
    /// <summary>
    /// The data types of the app, as the data model generator reads them.
    /// </summary>
    public static IReadOnlyCollection<AppDataType> AppDataTypes(ApplicationMetadata applicationMetadata) =>
        (applicationMetadata.DataTypes ?? [])
            .Select(dataType => new AppDataType(dataType.Id, dataType.AppLogic?.ClassRef))
            .ToList();

    /// <summary>
    /// The class reference that the data type of a data model with this class gets.
    /// </summary>
    /// <param name="applicationMetadata">The app's application metadata.</param>
    /// <param name="typeName">The data model's root type name, which is also its C# class name.</param>
    public static string For(ApplicationMetadata applicationMetadata, string typeName) =>
        GenerationClassRef.For(AppDataTypes(applicationMetadata), typeName);

    /// <summary>
    /// Refuses a new data model whose C# class a data type in the app already has. Both models' C# files would declare
    /// the class, so the app would not build.
    /// </summary>
    /// <param name="applicationMetadata">The app's application metadata.</param>
    /// <param name="typeName">The new data model's root type name, which is also its C# class name.</param>
    /// <exception cref="ModelWithTheSameBaseTypeAlreadyExists">A data type has the class.</exception>
    public static void ThrowIfAnotherDataTypeHasClass(ApplicationMetadata applicationMetadata, string typeName) =>
        GenerationClassRef.ThrowIfAnotherDataTypeHasClass(AppDataTypes(applicationMetadata), typeName);
}
