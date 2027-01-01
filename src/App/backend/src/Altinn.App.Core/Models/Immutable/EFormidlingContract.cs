using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Altinn.App.Core.Models.Immutable.Utils;
using StorageModels = Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Models.Immutable;

/// <summary>
/// An immutable copy of <see cref="StorageModels.EFormidlingContract"/>, part of <see cref="ApplicationMetadata"/>.
/// </summary>
public sealed class EFormidlingContract
{
    /// <summary>
    /// Creates an empty copy, for an object initializer that sets every required property.
    /// </summary>
    public EFormidlingContract() { }

    /// <summary>
    /// Creates a copy of <paramref name="original"/> with all its values. An object initializer changes what it sets:
    /// <c>new EFormidlingContract(original) { ... }</c>.
    /// </summary>
    /// <param name="original">The copy to start from</param>
    [SetsRequiredMembers]
    public EFormidlingContract(EFormidlingContract original)
    {
        ArgumentNullException.ThrowIfNull(original);
        ServiceId = original.ServiceId;
        DPFShipmentType = original.DPFShipmentType;
        Receiver = original.Receiver;
        SendAfterTaskId = original.SendAfterTaskId;
        Process = original.Process;
        Standard = original.Standard;
        TypeVersion = original.TypeVersion;
        Type = original.Type;
        SecurityLevel = original.SecurityLevel;
        DataTypes = original.DataTypes;
    }

    /// <inheritdoc cref="StorageModels.EFormidlingContract.ServiceId"/>
    public required string? ServiceId { get; init; }

    /// <inheritdoc cref="StorageModels.EFormidlingContract.DPFShipmentType"/>
    public required string? DPFShipmentType { get; init; }

    /// <inheritdoc cref="StorageModels.EFormidlingContract.Receiver"/>
    public required string? Receiver { get; init; }

    /// <inheritdoc cref="StorageModels.EFormidlingContract.SendAfterTaskId"/>
    public required string? SendAfterTaskId { get; init; }

    /// <inheritdoc cref="StorageModels.EFormidlingContract.Process"/>
    public required string? Process { get; init; }

    /// <inheritdoc cref="StorageModels.EFormidlingContract.Standard"/>
    public required string? Standard { get; init; }

    /// <inheritdoc cref="StorageModels.EFormidlingContract.TypeVersion"/>
    public required string? TypeVersion { get; init; }

    /// <inheritdoc cref="StorageModels.EFormidlingContract.Type"/>
    public required string? Type { get; init; }

    /// <inheritdoc cref="StorageModels.EFormidlingContract.SecurityLevel"/>
    public required int SecurityLevel { get; init; }

    /// <inheritdoc cref="StorageModels.EFormidlingContract.DataTypes"/>
    /// <remarks>Empty when the file has none. Setting a default array throws.</remarks>
    public required ImmutableArray<string> DataTypes
    {
        get;
        init => field = ImmutableCollectionGuard.NotDefault(value);
    }

    /// <summary>
    /// Copies <paramref name="legacy"/>, which can change afterwards without changing the copy, or returns null.
    /// </summary>
    [return: NotNullIfNotNull(nameof(legacy))]
    public static EFormidlingContract? From(StorageModels.EFormidlingContract? legacy) =>
        legacy is null
            ? null
            : new EFormidlingContract
            {
                ServiceId = legacy.ServiceId,
                DPFShipmentType = legacy.DPFShipmentType,
                Receiver = legacy.Receiver,
                SendAfterTaskId = legacy.SendAfterTaskId,
                Process = legacy.Process,
                Standard = legacy.Standard,
                TypeVersion = legacy.TypeVersion,
                Type = legacy.Type,
                SecurityLevel = legacy.SecurityLevel,
                DataTypes = [.. legacy.DataTypes ?? []],
            };

    /// <summary>
    /// A new legacy object with the values of this copy, on every call, for code that still needs the legacy type.
    /// The caller may change it; that does not change this copy.
    /// </summary>
    public StorageModels.EFormidlingContract ToLegacy() =>
        new()
        {
            ServiceId = ServiceId,
            DPFShipmentType = DPFShipmentType,
            Receiver = Receiver,
            SendAfterTaskId = SendAfterTaskId,
            Process = Process,
            Standard = Standard,
            TypeVersion = TypeVersion,
            Type = Type,
            SecurityLevel = SecurityLevel,
            DataTypes = [.. DataTypes],
        };
}
