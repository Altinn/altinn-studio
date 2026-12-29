using System.Collections.Immutable;
using System.Runtime.CompilerServices;

namespace Altinn.App.Core.Models.Immutable.Utils;

/// <summary>
/// Checks that the collection a property is initialized with can be read, for the init accessors of immutable types:
/// <c>init => field = ImmutableCollectionGuard.NotDefault(value);</c>. Readers of such a property then never meet a
/// default <see cref="ImmutableArray{T}"/> or a null collection.
/// </summary>
internal static class ImmutableCollectionGuard
{
    /// <summary>
    /// Returns <paramref name="value"/> when it is not a default array.
    /// </summary>
    /// <param name="value">The array a property is initialized with</param>
    /// <param name="propertyName">The property, filled in by the compiler when called from its accessor</param>
    /// <exception cref="ArgumentException"><paramref name="value"/> is a default array.</exception>
    public static ImmutableArray<T> NotDefault<T>(
        ImmutableArray<T> value,
        [CallerMemberName] string propertyName = ""
    ) =>
        value.IsDefault
            ? throw new ArgumentException(
                $"{propertyName} cannot be a default ImmutableArray; use an empty one.",
                propertyName
            )
            : value;

    /// <summary>
    /// Returns <paramref name="value"/> when it is null or an initialized array, for a property where null means
    /// something else than empty.
    /// </summary>
    /// <param name="value">The array a property is initialized with, or null</param>
    /// <param name="propertyName">The property, filled in by the compiler when called from its accessor</param>
    /// <exception cref="ArgumentException"><paramref name="value"/> is a default array.</exception>
    public static ImmutableArray<T>? NotDefault<T>(
        ImmutableArray<T>? value,
        [CallerMemberName] string propertyName = ""
    ) => value is { } array ? NotDefault(array, propertyName) : null;

    /// <summary>
    /// Returns <paramref name="value"/> when it is not null.
    /// </summary>
    /// <param name="value">The collection a property is initialized with</param>
    /// <param name="propertyName">The property, filled in by the compiler when called from its accessor</param>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is null.</exception>
    public static T NotNull<T>(T? value, [CallerMemberName] string propertyName = "")
        where T : class =>
        value ?? throw new ArgumentNullException(propertyName, $"{propertyName} cannot be null; use an empty one.");
}
