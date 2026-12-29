using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using StorageModels = Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Models.Immutable;

/// <summary>
/// An immutable copy of <see cref="StorageModels.EFormidlingContract"/>, part of <see cref="ApplicationMetadata"/>.
/// </summary>
internal sealed class EFormidlingContract
{
    private readonly bool _dataTypesMissing;

    private EFormidlingContract(StorageModels.EFormidlingContract legacy)
    {
        ServiceId = legacy.ServiceId;
        DPFShipmentType = legacy.DPFShipmentType;
        Receiver = legacy.Receiver;
        SendAfterTaskId = legacy.SendAfterTaskId;
        Process = legacy.Process;
        Standard = legacy.Standard;
        TypeVersion = legacy.TypeVersion;
        Type = legacy.Type;
        SecurityLevel = legacy.SecurityLevel;
        DataTypes = MetadataCopy.ToImmutable(legacy.DataTypes, out _dataTypesMissing);
    }

    /// <inheritdoc cref="StorageModels.EFormidlingContract.ServiceId"/>
    public string? ServiceId { get; }

    /// <inheritdoc cref="StorageModels.EFormidlingContract.DPFShipmentType"/>
    public string? DPFShipmentType { get; }

    /// <inheritdoc cref="StorageModels.EFormidlingContract.Receiver"/>
    public string? Receiver { get; }

    /// <inheritdoc cref="StorageModels.EFormidlingContract.SendAfterTaskId"/>
    public string? SendAfterTaskId { get; }

    /// <inheritdoc cref="StorageModels.EFormidlingContract.Process"/>
    public string? Process { get; }

    /// <inheritdoc cref="StorageModels.EFormidlingContract.Standard"/>
    public string? Standard { get; }

    /// <inheritdoc cref="StorageModels.EFormidlingContract.TypeVersion"/>
    public string? TypeVersion { get; }

    /// <inheritdoc cref="StorageModels.EFormidlingContract.Type"/>
    public string? Type { get; }

    /// <inheritdoc cref="StorageModels.EFormidlingContract.SecurityLevel"/>
    public int SecurityLevel { get; }

    /// <inheritdoc cref="StorageModels.EFormidlingContract.DataTypes"/>
    /// <remarks>Empty when the file has none.</remarks>
    public ImmutableArray<string> DataTypes { get; }

    /// <summary>
    /// Copies <paramref name="legacy"/>, which can be changed afterwards without changing the copy; null when it is null.
    /// </summary>
    [return: NotNullIfNotNull(nameof(legacy))]
    internal static EFormidlingContract? From(StorageModels.EFormidlingContract? legacy) =>
        legacy is null ? null : new(legacy);

    /// <summary>
    /// A new mutable copy, equal to the one this was copied from.
    /// </summary>
    internal StorageModels.EFormidlingContract ToLegacy() =>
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
            DataTypes = MetadataCopy.ToList(DataTypes, _dataTypesMissing),
        };
}
