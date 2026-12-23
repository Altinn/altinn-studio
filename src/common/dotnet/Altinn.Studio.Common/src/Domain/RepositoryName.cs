using System;

namespace Altinn.Studio.Common.Domain;

/// <summary>The name of a repository in Altinn Studio, such as <c>apps-test</c> or <c>ttd-content</c>.</summary>
/// <remarks>
/// Follows the rule Designer's routes use, <c>^(?!datamodels$)[a-z]+[a-z0-9-]+[a-z0-9]$</c>. It is wider than the one
/// for an <see cref="App.AppName"/>, which also limits the length and refuses <c>--</c>, so that every repository opens
/// in Studio. The name of a repository that an owner's apps share is the exception: it starts with the owner's name,
/// whatever that is, such as <c>Some.User-content</c>.
/// It is a struct, so <c>default</c> is an instance that no parsing produced. Reading its value throws.
/// </remarks>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
readonly record struct RepositoryName
{
    private const int MinLength = 3;

    // Designer's routes refuse this name.
    private const string Reserved = "datamodels";

    private readonly string? _value;

    private RepositoryName(string value)
    {
        _value = value;
    }

    /// <summary>The name, such as <c>apps-test</c>.</summary>
    /// <exception cref="InvalidOperationException">This is the default value of the type.</exception>
    public string Value => _value ?? throw DefaultValue.Of(nameof(RepositoryName));

    /// <summary>Parses a name that follows the rule for repositories.</summary>
    public static bool TryParse(string? value, out RepositoryName name)
    {
        name = default;
        if (value is null || value.Length < MinLength || value == Reserved)
        {
            return false;
        }

        if (!AsciiText.IsLower(value[0]) || value[value.Length - 1] == '-')
        {
            return false;
        }

        foreach (char c in value)
        {
            if (!AsciiText.IsLower(c) && !AsciiText.IsDigit(c) && c != '-')
            {
                return false;
            }
        }

        name = new RepositoryName(value);
        return true;
    }

    /// <summary>Parses a name, or throws when it does not follow the rule for repositories.</summary>
    /// <exception cref="ArgumentException">The name is not valid.</exception>
    public static RepositoryName Parse(string value) =>
        TryParse(value, out RepositoryName name)
            ? name
            : throw new ArgumentException($"'{value}' is not a valid repository name.", nameof(value));

    internal static RepositoryName OfShared(RepositoryOwner owner, string suffix) => new(owner.Value + suffix);

    /// <summary>Returns <see cref="Value"/>.</summary>
    public override string ToString() => _value ?? string.Empty;
}
