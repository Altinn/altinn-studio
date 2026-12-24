using System;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Identifies an app as <c>&lt;org&gt;/&lt;app&gt;</c>, such as <c>ttd/apps-test</c>, which is also what its repository
/// in Studio is named.
/// </summary>
/// <remarks>
/// Not every repository holds an app, so no identifier is made for the ones an owner's apps share, such as
/// <c>ttd/ttd-content</c>. A <see cref="RepositoryIdentifier"/> identifies any repository.
/// It is a struct, so <c>default</c> is an instance that no parsing produced. Reading the values of its parts throws.
/// </remarks>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
readonly record struct AppIdentifier
{
    /// <summary>Identifies the app <paramref name="app"/> of the service owner <paramref name="org"/>.</summary>
    /// <exception cref="ArgumentException">
    /// The name is that of a repository the service owner's apps share, such as <c>ttd-content</c>.
    /// </exception>
    public AppIdentifier(ServiceOwnerCode org, AppName app)
    {
        if (!IsApp(org, app))
        {
            throw new ArgumentException($"'{org}/{app}' is a repository that apps share, not an app.", nameof(app));
        }

        Org = org;
        App = app;
    }

    /// <summary>
    /// The <c>org</c> of the app's ID: the code of the service owner that owns the app. A repository in Altinn Studio
    /// whose owner is no service owner's is not identified by this type.
    /// </summary>
    public ServiceOwnerCode Org { get; }

    /// <summary>The app's name.</summary>
    public AppName App { get; }

    /// <summary>Parses a service owner code and an app's name.</summary>
    public static bool TryParse(string? org, string? app, out AppIdentifier identifier)
    {
        bool parsed =
            ServiceOwnerCode.TryParse(org, out ServiceOwnerCode code) & AppName.TryParse(app, out AppName name)
            && IsApp(code, name);
        identifier = parsed ? new AppIdentifier(code, name) : default;
        return parsed;
    }

    /// <summary>Parses a service owner code and an app's name, or throws when one is not valid.</summary>
    /// <exception cref="ArgumentException">
    /// The service owner code or the app's name is not valid, or together they name a repository that apps share.
    /// </exception>
    public static AppIdentifier Parse(string org, string app) => new(ServiceOwnerCode.Parse(org), AppName.Parse(app));

    /// <summary>Parses <c>org/app</c>, the form <see cref="ToString"/> writes.</summary>
    public static bool TryParse(string? value, out AppIdentifier identifier)
    {
        int slash = value.AsSpan().IndexOf('/');
        if (value is null || slash < 0)
        {
            identifier = default;
            return false;
        }

        return TryParse(value.Substring(0, slash), value.Substring(slash + 1), out identifier);
    }

    /// <summary>Returns <c>org/app</c>.</summary>
    public override string ToString() => $"{Org}/{App}";

    private static bool IsApp(ServiceOwnerCode org, AppName app) =>
        RepositoryIdentifier.KindOf(org.Value, app.Value) == RepositoryKind.App;
}
