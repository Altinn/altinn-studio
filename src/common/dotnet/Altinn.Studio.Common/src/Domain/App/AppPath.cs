using System;
using System.Diagnostics.CodeAnalysis;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// A validated path inside an app, relative to the app's root, with <c>/</c> separators. By its form it cannot point
/// outside the app on any operating system: it is non-empty, relative, and has no <c>.</c> or <c>..</c> segment,
/// backslash, colon, or NUL character.
/// </summary>
/// <remarks>
/// The form says nothing about links or existence on disk: a link in the app's folder can lead outside it, so code
/// that reads or writes on disk must resolve segments safely without following links.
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
        int slash = value.LastIndexOf('/');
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

    /// <summary>
    /// The extension of <see cref="FileName"/> including the leading dot (such as <c>.json</c>), or empty if none.
    /// Dotfiles such as <c>.env</c> have no extension.
    /// </summary>
    public string Extension
    {
        get
        {
            int dot = FileName.LastIndexOf('.');
            return dot <= 0 || dot == FileName.Length - 1 ? string.Empty : FileName.Substring(dot);
        }
    }

    /// <summary><see cref="FileName"/> without its <see cref="Extension"/>.</summary>
    public string FileNameWithoutExtension => FileName.Substring(0, FileName.Length - Extension.Length);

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

    /// <summary>Whether <paramref name="segment"/> is a single valid path segment (no separators, dots, or colons).</summary>
    public static bool IsSingleSegment(string? segment) =>
        segment is not null && segment.AsSpan().IndexOf('/') < 0 && AppPaths.IsRelative(segment);

    /// <summary>Combines an optional parent directory (<c>null</c> for the app root) with a relative path.</summary>
    public static AppPath Combine(AppPath? parent, string relative) =>
        parent is null ? Parse(relative) : parent.Combine(relative);

    /// <summary>Tries to combine an optional parent directory (<c>null</c> for the app root) with a relative path.</summary>
    public static bool TryCombine(AppPath? parent, string? relative, [NotNullWhen(true)] out AppPath? path) =>
        parent is null ? TryParse(relative, out path) : parent.TryCombine(relative, out path);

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

    /// <summary>Tries to append a single validated path segment beneath this path.</summary>
    public bool TryCombineSegment(string? segment, [NotNullWhen(true)] out AppPath? path)
    {
        if (!IsSingleSegment(segment) || segment is null)
        {
            path = null;
            return false;
        }

        path = new AppPath(Value + "/" + segment);
        return true;
    }

    /// <summary>Whether <see cref="Extension"/> matches <paramref name="extension"/> ignoring case.</summary>
    public bool HasExtension(string extension) =>
        string.Equals(Extension, extension, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether this path equals <paramref name="other"/> using <paramref name="comparison"/>.</summary>
    public bool Equals(AppPath? other, StringComparison comparison) =>
        other is not null && string.Equals(Value, other.Value, comparison);

    /// <summary>Whether this path equals <paramref name="other"/> using <paramref name="comparison"/>.</summary>
    public bool Equals(string? other, StringComparison comparison) => string.Equals(Value, other, comparison);

    /// <summary>Whether this path lies strictly beneath <paramref name="directory"/>.</summary>
    public bool IsUnder(AppPath directory, StringComparison comparison = StringComparison.Ordinal) =>
        Value.Length > directory.Value.Length
        && Value[directory.Value.Length] == '/'
        && Value.StartsWith(directory.Value, comparison);

    /// <summary>
    /// Returns the portion of this path beneath <paramref name="directory"/>, or <c>null</c> if it is not under it.
    /// </summary>
    public AppPath? RelativeTo(AppPath directory, StringComparison comparison = StringComparison.Ordinal) =>
        IsUnder(directory, comparison) ? new AppPath(Value.Substring(directory.Value.Length + 1)) : null;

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
