using System.Diagnostics.CodeAnalysis;
using Immutable = Altinn.App.Core.Models.Immutable;

namespace Altinn.App.Core.Features.Signing.Extensions;

/// <summary>
/// Extension methods for <see cref="IInstanceDataAccessor"/> used in signing.
/// </summary>
internal static class SigningInstanceDataAccessorExtensions
{
    /// <summary>
    /// Overrides the authentication method for all restricted data types in the provided list of data type IDs.
    /// </summary>
    public static void OverrideAuthenticationMethodForRestrictedDataTypes(
        this IInstanceDataAccessor accessor,
        Immutable.ApplicationMetadata appMetadata,
        string?[] dataTypeIds,
        StorageAuthenticationMethod authenticationMethod
    )
    {
        IEnumerable<Immutable.DataType> restrictedDataTypes = GetDataTypes(appMetadata, dataTypeIds)
            .Where(IsRestrictedDataType);

        foreach (Immutable.DataType signatureDataType in restrictedDataTypes)
        {
            // IInstanceDataAccessor is public and takes the Storage type
            accessor.OverrideAuthenticationMethod(signatureDataType.ToLegacy(), authenticationMethod);
        }
    }

    private static IEnumerable<Immutable.DataType> GetDataTypes(
        Immutable.ApplicationMetadata appMetadata,
        IEnumerable<string?> dataTypeIds
    ) => dataTypeIds.Select(dataTypeId => GetDataType(appMetadata, dataTypeId)).OfType<Immutable.DataType>();

    private static Immutable.DataType? GetDataType(Immutable.ApplicationMetadata appMetadata, string? dataTypeId) =>
        dataTypeId is null
            ? null
            : appMetadata.DataTypes.Values.FirstOrDefault(x =>
                string.Equals(x.Id, dataTypeId, StringComparison.OrdinalIgnoreCase)
            );

    private static bool IsRestrictedDataType([NotNullWhen(true)] Immutable.DataType? dataType) =>
        !string.IsNullOrWhiteSpace(dataType?.ActionRequiredToRead)
        || !string.IsNullOrWhiteSpace(dataType?.ActionRequiredToWrite);
}
