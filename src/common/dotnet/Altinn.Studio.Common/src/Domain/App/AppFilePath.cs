using System;
using System.Diagnostics.CodeAnalysis;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// The path of a file that an <see cref="AppSource"/> has, relative to the app's root, with <c>/</c> separators. By
/// its form it cannot point outside the app on any operating system: it is relative and has no <c>..</c> segment.
/// </summary>
/// <remarks>
/// Only an <see cref="AppSource"/> creates one, so code that holds one knows that a source had that file, and not
/// only that a string has the form of a path. The form says nothing about links: a link in the app's folder can
/// lead outside it, so a source that reads from disk must not follow links.
/// </remarks>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record AppFilePath
{
    private AppFilePath(string value)
    {
        Value = value;
        int slash = value.LastIndexOf('/');
        FileName = value.Substring(slash + 1);
        Directory = slash < 0 ? string.Empty : value.Substring(0, slash);
    }

    /// <summary>The path, such as <c>App/App.csproj</c>.</summary>
    public string Value { get; }

    /// <summary>The last segment, such as <c>App.csproj</c>.</summary>
    public string FileName { get; }

    /// <summary>The segments before the last, such as <c>App</c>, or empty for a file at the root.</summary>
    public string Directory { get; }

    internal static bool TryCreate(string? value, [NotNullWhen(true)] out AppFilePath? path)
    {
        path = value is not null && AppPaths.IsRelative(value) ? new AppFilePath(value) : null;
        return path is not null;
    }

    /// <summary>Whether the path is another, ignoring case, as apps written on Windows may differ in case.</summary>
    public bool Is(string other) => string.Equals(Value, other, StringComparison.OrdinalIgnoreCase);

    /// <summary>Returns <see cref="Value"/>.</summary>
    public override string ToString() => Value;
}
