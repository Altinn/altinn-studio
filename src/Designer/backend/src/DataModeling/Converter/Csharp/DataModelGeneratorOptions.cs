using System;

namespace Altinn.Studio.DataModeling.Converter.Csharp;

/// <summary>
/// What the C# model generated from an app's data model looks like. An app names a generator version in
/// <c>.altinnstudio/settings.json</c>, so that a later version can change the output for new apps without changing
/// it for the apps that already exist.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Version 0: the output from before generator versions existed, without nullable reference types.</item>
/// <item>Version 1: version 0 with nullable reference types.</item>
/// <item>Version 2: version 1 that also enforces the schema's required strings, objects and lists, generates
/// <c>xs:date</c> as <c>DateOnly</c>, and makes attributes of value types nullable.</item>
/// </list>
/// </remarks>
public sealed record DataModelGeneratorOptions
{
    /// <summary>
    /// The version that new apps get.
    /// </summary>
    public const int LatestVersion = 2;

    /// <summary>
    /// Add <c>?</c> to reference types and enable nullable reference types in the generated file. From version 1.
    /// </summary>
    public bool UseNullableReferenceTypes { get; init; }

    /// <summary>
    /// Enforce the schema's required strings, objects and lists: <c>[Required]</c> on strings, objects and text with a
    /// minLength, required objects created with their parent, <c>[MinLength]</c> for a list's minOccurs, and no
    /// required alternatives in a choice. Value types get <c>[Required]</c> in every version. From version 2.
    /// </summary>
    public bool EnforceRequiredReferenceTypes { get; init; }

    /// <summary>
    /// Generate <c>xs:date</c> as <c>DateOnly</c> instead of a string with a date pattern. A date attribute is a
    /// <c>DateOnly</c> only with <see cref="UseNullableValueTypeAttributes"/>, since it would be written as
    /// 0001-01-01 when it is missing. From version 2.
    /// </summary>
    public bool UseDateOnlyForDates { get; init; }

    /// <summary>
    /// Make attributes of value types nullable, as elements are, so that a missing attribute is null and stays out of
    /// the XML instead of being written as 0. From version 2.
    /// </summary>
    public bool UseNullableValueTypeAttributes { get; init; }

    /// <summary>
    /// The options of a generator version. A version after <see cref="LatestVersion"/>, which a later Designer wrote,
    /// gets the options of the latest version this Designer knows.
    /// </summary>
    public static DataModelGeneratorOptions FromVersionNumber(int version)
    {
        if (version < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(version),
                version,
                "A data model generator version starts at 0."
            );
        }

        return new DataModelGeneratorOptions
        {
            UseNullableReferenceTypes = version >= 1,
            EnforceRequiredReferenceTypes = version >= 2,
            UseDateOnlyForDates = version >= 2,
            UseNullableValueTypeAttributes = version >= 2,
        };
    }

    /// <summary>
    /// The version of an app whose settings name none, from its <c>useNullableReferenceTypes</c> setting, which apps
    /// had before generator versions.
    /// </summary>
    public static int VersionWithoutVersionSetting(bool useNullableReferenceTypes) => useNullableReferenceTypes ? 1 : 0;
}
