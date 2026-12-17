using System;
using System.Diagnostics.CodeAnalysis;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// The <c>org/app</c> identifier of a forms app as the app library (<c>Altinn.App.Core.Models.AppIdentifier</c>) reads
/// it from <c>applicationmetadata.json</c>: non-empty org and app segments separated by a single <c>/</c>, without
/// Designer's naming restrictions for new apps.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record FormsApplicationId
{
    internal FormsApplicationId(string org, string app)
    {
        Org = org;
        App = app;
    }

    /// <summary>The service owner segment before <c>/</c>.</summary>
    public string Org { get; }

    /// <summary>The app name segment after <c>/</c>.</summary>
    public string App { get; }

    /// <summary>
    /// Parses an <c>org/app</c> id with the app library's rule: non-empty segments separated by a single <c>/</c>.
    /// </summary>
    internal static bool TryParse(string value, [NotNullWhen(true)] out FormsApplicationId? id)
    {
        int slash = value.AsSpan().IndexOf('/');
        if (slash <= 0 || slash >= value.Length - 1 || value.AsSpan(slash + 1).IndexOf('/') >= 0)
        {
            id = null;
            return false;
        }

        id = new FormsApplicationId(value.Substring(0, slash), value.Substring(slash + 1));
        return true;
    }

    /// <summary>Returns <c>org/app</c>.</summary>
    public override string ToString() => $"{Org}/{App}";
}
