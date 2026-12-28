using System;
using System.Diagnostics.CodeAnalysis;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// A lexically valid path inside an app, relative to the app's root, with <c>/</c> separators. By its form it cannot
/// point outside the app on any operating system: it is non-empty, relative, and has no <c>.</c> or <c>..</c> segment,
/// backslash, colon, or NUL character.
/// </summary>
/// <remarks>
/// The form says nothing about links, repository metadata, or existence on disk: a link in the app's folder can lead
/// outside it, so code that reads or writes on disk must resolve segments safely without following links.
/// </remarks>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record AppPath : IComparable<AppPath>
{
    private AppPath(string value)
    {
        Value = value;
        int slash = value.LastIndexOf('/', StringComparison.Ordinal);
        FileName = value.Substring(slash + 1);
        Directory = slash < 0 ? string.Empty : value.Substring(0, slash);
    }

    /// <summary>The canonical path, such as <c>App/App.csproj</c> or <c>App/ui</c>.</summary>
    public string Value { get; }

    /// <summary>The last segment, such as <c>App.csproj</c>.</summary>
    public string FileName { get; }

    /// <summary>The segments before the last, such as <c>App</c>, or empty for a path at the root.</summary>
    public string Directory { get; }

    /// <summary>The parent directory path, or <c>null</c> for a path at the app root.</summary>
    public AppPath? Parent => Directory.Length == 0 ? null : new AppPath(Directory);

    /// <summary>Parses a validated app-relative path, throwing <see cref="ArgumentException"/> when invalid.</summary>
    public static AppPath Parse(string value) =>
        TryParse(value, out AppPath? path)
            ? path
            : throw new ArgumentException($"'{value}' is not a valid path inside an app.", nameof(value));

    /// <summary>Tries to parse a validated app-relative path.</summary>
    public static bool TryParse(string? value, [NotNullWhen(true)] out AppPath? path)
    {
        path = value is not null && AppPaths.IsRelative(value) ? new AppPath(value) : null;
        return path is not null;
    }

    /// <summary>Appends a validated relative path beneath this path.</summary>
    public AppPath Combine(string relative) =>
        TryCombine(relative, out AppPath? path)
            ? path
            : throw new ArgumentException($"'{relative}' is not a valid relative path.", nameof(relative));

    /// <summary>Tries to append a validated relative path beneath this path.</summary>
    public bool TryCombine(string? relative, [NotNullWhen(true)] out AppPath? path)
    {
        if (relative is null || !AppPaths.IsRelative(relative))
        {
            path = null;
            return false;
        }

        path = new AppPath(Value + "/" + relative);
        return true;
    }

    /// <summary>Whether this path equals <paramref name="other"/> using <paramref name="comparison"/>.</summary>
    public bool Equals(AppPath? other, StringComparison comparison) =>
        other is not null && string.Equals(Value, other.Value, comparison);

    /// <summary>Whether this path equals <paramref name="other"/> using <paramref name="comparison"/>.</summary>
    public bool Equals(string? other, StringComparison comparison) => string.Equals(Value, other, comparison);

    /// <inheritdoc />
    public int CompareTo(AppPath? other) => other is null ? 1 : string.CompareOrdinal(Value, other.Value);

    /// <summary>Compares two paths ordinally.</summary>
    public static bool operator <(AppPath? left, AppPath? right) =>
        left is null ? right is not null : left.CompareTo(right) < 0;

    /// <summary>Compares two paths ordinally.</summary>
    public static bool operator <=(AppPath? left, AppPath? right) => left is null || left.CompareTo(right) <= 0;

    /// <summary>Compares two paths ordinally.</summary>
    public static bool operator >(AppPath? left, AppPath? right) => left is not null && left.CompareTo(right) > 0;

    /// <summary>Compares two paths ordinally.</summary>
    public static bool operator >=(AppPath? left, AppPath? right) =>
        left is null ? right is null : left.CompareTo(right) >= 0;

    /// <inheritdoc />
    public bool Equals(AppPath? other) =>
        other is not null && string.Equals(Value, other.Value, StringComparison.Ordinal);

    /// <inheritdoc />
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value);

    /// <summary>Returns <see cref="Value"/>.</summary>
    public override string ToString() => Value;
}
