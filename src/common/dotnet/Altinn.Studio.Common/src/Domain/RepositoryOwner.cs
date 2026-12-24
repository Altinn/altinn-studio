using System;

namespace Altinn.Studio.Common.Domain;

/// <summary>The organization or user in Altinn Studio that owns a repository, such as <c>ttd</c>.</summary>
/// <remarks>
/// Follows the rule Designer's routes use, <c>^[a-zA-Z0-9][a-zA-Z0-9-_\.]*$</c>, which is wider than the one for a
/// <see cref="ServiceOwnerCode"/>: a user owns repositories too, and so do organizations that are no service owner.
/// Gitea, which holds the repositories, compares owners without regard to case. Equality here is exact.
/// It is a struct, so <c>default</c> is an instance that no parsing produced. Reading its value throws.
/// </remarks>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
readonly record struct RepositoryOwner
{
    private readonly string? _value;

    private RepositoryOwner(string value)
    {
        _value = value;
    }

    /// <summary>The owner's name, such as <c>ttd</c>.</summary>
    /// <exception cref="InvalidOperationException">This is the default value of the type.</exception>
    public string Value => _value ?? throw DefaultValue.Of(nameof(RepositoryOwner));

    /// <summary>Parses a name that follows the rule for repository owners.</summary>
    public static bool TryParse(string? value, out RepositoryOwner owner)
    {
        owner = default;
        if (value is null || value.Length == 0 || !AsciiText.IsLetterOrDigit(value[0]))
        {
            return false;
        }

        foreach (char c in value)
        {
            if (!AsciiText.IsLetterOrDigit(c) && c is not ('-' or '_' or '.'))
            {
                return false;
            }
        }

        owner = new RepositoryOwner(value);
        return true;
    }

    /// <summary>Parses a name, or throws when it does not follow the rule for repository owners.</summary>
    /// <exception cref="ArgumentException">The name is not valid.</exception>
    public static RepositoryOwner Parse(string value) =>
        TryParse(value, out RepositoryOwner owner)
            ? owner
            : throw new ArgumentException($"'{value}' is not a valid repository owner.", nameof(value));

    /// <summary>Returns <see cref="Value"/>.</summary>
    public override string ToString() => _value ?? string.Empty;
}
