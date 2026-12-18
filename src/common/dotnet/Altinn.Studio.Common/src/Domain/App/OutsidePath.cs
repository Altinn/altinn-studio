using System;
using System.Text;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// A path to a file outside an app's folder, in the checkout that holds the app: so many folders up from the app's
/// root, then an <see cref="AppPath"/> down from there, such as <c>../../Directory.Build.props</c>.
/// </summary>
/// <remarks>
/// Only <see cref="AppDescriptionReader"/> asks for one, for the MSBuild files that an app's project imports or
/// references from outside the app's folder. Whoever holds the checkout gives it the file, when the file is in the
/// checkout.
/// </remarks>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record OutsidePath
{
    internal OutsidePath(int up, AppPath down)
    {
        if (up < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(up), up, "A path outside the app goes up at least once.");
        }

        Up = up;
        Down = down;
        var value = new StringBuilder(3 * up + down.Value.Length);
        for (int i = 0; i < up; i++)
        {
            value.Append("../");
        }

        Value = value.Append(down.Value).ToString();
    }

    /// <summary>How many folders up from the app's root the path goes, at least 1.</summary>
    public int Up { get; }

    /// <summary>The path down from the folder <see cref="Up"/> leads to.</summary>
    public AppPath Down { get; }

    /// <summary>The path from the app's root, with <c>/</c> separators, such as <c>../../Directory.Build.props</c>.</summary>
    public string Value { get; }

    /// <summary>Returns <see cref="Value"/>.</summary>
    public override string ToString() => Value;
}
