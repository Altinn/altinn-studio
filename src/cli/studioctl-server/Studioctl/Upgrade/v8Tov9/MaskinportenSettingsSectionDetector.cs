using System.Text.Json;
using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>
/// <para>Warn-only detector for the configuration the built-in Maskinporten client was fed in v8 and that v9
/// never reads. An app has one Maskinporten identity, the client Studio provisions for it, and the app
/// libraries read those credentials from the provisioned settings file rather than from the app's
/// configuration - so every section below is inert, and one holding a private key is a key in the
/// repository for no reason.</para>
/// <para>Two tiers, because they differ in confidence. The <b>bound</b> sections are known: the paths the code
/// handed to <c>ConfigureMaskinportenClient</c> or the Fiks builder's <c>WithMaskinportenConfig</c>, which is
/// how a v8 app pointed the built-in client at a section of its own (<c>my-app--MaskinportenSettings</c> was
/// the convention), plus the default <c>MaskinportenSettings</c> section the client bound when nothing was
/// configured. The <b>leftovers</b> are objects nothing binds but that carry the built-in model's own keys -
/// <c>jwk</c> or <c>jwkBase64</c>, which the external package spells differently, or <c>authority</c> under a
/// name that says Maskinporten. An <c>authority</c> on its own is not evidence: OpenID Connect options use
/// that key too, and would be the false positive.</para>
/// <para>Every hit names its file and configuration path, so the section can be pasted into
/// <c>studioctl app maskinporten set</c> before it is deleted - the one thing a developer may still want
/// from it. An object configuring the external
/// <c>Altinn.ApiClients.Maskinporten</c> package is still read by that package and is not reported - unless
/// the code explicitly bound the built-in client to it, in which case the binding is what is dead.</para>
/// </summary>
internal sealed class MaskinportenSettingsSectionDetector
{
    private const string DefaultSectionName = "MaskinportenSettings";

    private const string BoundSummary =
        "This app fed the built-in Maskinporten client from these configuration sections, which v9 never reads. "
        + "An app has one Maskinporten identity, the client Studio provisions for it, and the app libraries read "
        + "those credentials from the provisioned settings file rather than from the app's configuration. Delete "
        + "the sections; if one holds a private key, that key is worth removing from the repository on its own "
        + "merits. If one holds the client you use for local runs, paste the section into studioctl app "
        + "maskinporten set first, and studioctl provisions the client to the app for local runs the way Studio "
        + "does when the app is deployed. One exception: a default MaskinportenSettings section that configures "
        + "the external Altinn.ApiClients.Maskinporten package, with its Environment and key kept in user "
        + "secrets or a key vault, is still read by that package - keep it. Whatever you do with the section, "
        + "the scopes it names still have to be in place - selected in Studio for the deployed app, and on the "
        + "client you supply for local runs. The scope list below has them, taken from these sections before "
        + "they go. Sections found:";

    private const string LeftoverSummary =
        "These configuration objects look like credentials for the built-in Maskinporten client - they carry "
        + "the keys its settings had - but nothing in the app binds them, and v9 reads nothing there either. "
        + "Most likely leftovers: delete them, and if one is the client you use for local runs, paste it into "
        + "studioctl app maskinporten set first. (An object configuring the external "
        + "Altinn.ApiClients.Maskinporten package is still read by that package and is not reported.) Any "
        + "scopes they name are in the scope list below, which is where to check them before deleting. "
        + "Objects found:";

    /// <summary>
    /// Keys that only ever belong to the external package's settings shape.
    /// </summary>
    private static readonly IReadOnlySet<string> _externalOnlyKeys = new HashSet<string>(
        StringComparer.OrdinalIgnoreCase
    )
    {
        "Environment",
        "EncodedJwk",
        "EncodedX509",
        "CertificatePkcs12Path",
        "CertificatePkcs12Password",
        "CertificateStoreThumbprint",
        "ExhangeToAltinnToken",
        "Scope",
        "ConsumerOrgNo",
        "EnterpriseUserName",
        "EnterpriseUserPassword",
        "EnableDebugLogging",
        "ClientKey",
    };

    /// <summary>
    /// Keys only the built-in client's settings model ever had. The external package's key is <c>EncodedJwk</c>.
    /// </summary>
    private static readonly IReadOnlySet<string> _builtInOnlyKeys = new HashSet<string>(
        StringComparer.OrdinalIgnoreCase
    )
    {
        "jwk",
        "jwkBase64",
    };

    private readonly string _projectFolder;
    private readonly IReadOnlySet<string> _boundSections;

    /// <param name="projectFolder">The app repository root; settings files are found anywhere beneath it.</param>
    /// <param name="boundSections">
    /// The configuration section paths the code bound the built-in client to (from
    /// <see cref="MaskinportenClientOverrideDetector.NamedSections"/>). The default section is always included.
    /// </param>
    public MaskinportenSettingsSectionDetector(string projectFolder, IReadOnlySet<string>? boundSections = null)
    {
        _projectFolder = projectFolder;
        var sections = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { DefaultSectionName };
        if (boundSections is not null)
        {
            sections.UnionWith(boundSections);
        }
        _boundSections = sections;
    }

    internal static string FormatSection(string path, string key) =>
        $"{path.Replace('/', Path.DirectorySeparatorChar)}: {key}";

    // A section can be exempt from the deletion advice but still contain relevant scopes.
    // Make both decisions from the same file revision and keep the original section order.
    public (
        IReadOnlyList<UpgradeFinding> Findings,
        IReadOnlyList<(string Name, string Path, string Key)> Scopes
    ) Detect()
    {
        var bound = new List<(string Path, string Key)>();
        var leftovers = new List<(string Path, string Key)>();
        var scopes = new List<(string Name, string Path, string Key)>();

        foreach (var file in EnumerateAppSettingsFiles())
        {
            using var document = TryParse(file);
            if (document is null || document.RootElement.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var relativeFile = UpgradeEvidence.Relative(_projectFolder, file);
            var matched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var section in _boundSections.Order(StringComparer.OrdinalIgnoreCase))
            {
                if (!TryResolve(document.RootElement, section, out var element, out var actualPath))
                {
                    continue;
                }

                matched.Add(actualPath);
                // The default section was bound implicitly; shaped for the external package, it is that package's
                // to read. A built-in-only key (jwkBase64, say) beside external keys says the built-in client was
                // meant, whatever else is there. A section the code named explicitly is dead whatever its shape.
                var isDefault = string.Equals(section, DefaultSectionName, StringComparison.OrdinalIgnoreCase);
                if (isDefault && IsExternalPackageObject(element))
                {
                    continue;
                }

                bound.Add((relativeFile, actualPath));
            }

            foreach (var (path, element) in EnumerateObjects(document.RootElement, parentPath: null))
            {
                var isBound = matched.Contains(path);
                if (
                    !isBound
                    && !IsUnderAny(path, matched)
                    && LooksLikeBuiltInCredentials(element, path)
                    && !IsExternalPackageObject(element)
                )
                    leftovers.Add((relativeFile, path));

                // Scopes declared for the external package are its client's grants. An unrelated
                // object with a Scope key alone is equally weak evidence of the built-in client.
                if (
                    string.Equals(path, DefaultSectionName, StringComparison.OrdinalIgnoreCase)
                    && IsExternalPackageObject(element)
                )
                    continue;
                if (!isBound && !IsMaskinportenShaped(element, path))
                    continue;
                foreach (var scope in ScopeValues(element))
                    scopes.Add((scope, relativeFile, path));
            }
        }

        var findings = new List<UpgradeFinding>();
        AddSections(findings, "maskinporten.boundSections", BoundSummary, bound);
        AddSections(findings, "maskinporten.unboundSections", LeftoverSummary, leftovers);
        return (findings, scopes);
    }

    private static void AddSections(
        List<UpgradeFinding> findings,
        string code,
        string summary,
        List<(string Path, string Key)> sections
    )
    {
        if (sections.Count == 0)
            return;
        findings.Add(
            UpgradeFinding.Warning(
                code,
                summary,
                [.. sections.Select(section => UpgradeEvidence.File(section.Path)).Distinct()]
            )
        );
        foreach (var (path, key) in sections)
            findings.Add(
                UpgradeFinding.Warning(code, FormatSection(path, key), [UpgradeEvidence.File(path, symbol: key)])
            );
    }

    /// <summary>
    /// Whether an object is recognizably a Maskinporten client's configuration: its path says so, or it
    /// carries a client id beside key material in either client's spelling.
    /// </summary>
    private static bool IsMaskinportenShaped(JsonElement element, string path)
    {
        if (path.Contains("maskinporten", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return HasKey(element, "clientId")
            && (
                HasAnyKey(element, _builtInOnlyKeys) || HasKey(element, "EncodedJwk") || HasKey(element, "EncodedX509")
            );
    }

    /// <summary>
    /// The scopes in an object's <c>Scope</c> member, which the built-in and external settings shapes spell
    /// the same way but structure differently: a single string, a space- or comma-separated list of them, or
    /// an array.
    /// </summary>
    private static IEnumerable<string> ScopeValues(JsonElement element)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (!string.Equals(property.Name, "scope", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (property.Value.ValueKind == JsonValueKind.String)
            {
                foreach (var part in Split(property.Value.GetString()))
                {
                    yield return part;
                }
            }
            else if (property.Value.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in property.Value.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.String)
                    {
                        continue;
                    }

                    foreach (var part in Split(item.GetString()))
                    {
                        yield return part;
                    }
                }
            }
        }
    }

    private static IEnumerable<string> Split(string? value) =>
        (value ?? string.Empty).Split(
            [' ', ',', '\t'],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
        );

    /// <summary>
    /// The object at a configuration path, matched the way .NET configuration matches: case-insensitively,
    /// with <c>:</c> separating levels. The JSON provider flattens <c>"a:b": { "c": ... }</c> and nested
    /// <c>a → b → c</c> to the same path, so at each level the longest key that is a prefix of the remaining
    /// path is taken before descending.
    /// </summary>
    private static bool TryResolve(JsonElement root, string path, out JsonElement element, out string actualPath)
    {
        element = root;
        actualPath = string.Empty;
        var segments = path.Split(':');
        var consumed = 0;

        while (consumed < segments.Length)
        {
            if (element.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            var found = false;
            for (var take = segments.Length - consumed; take >= 1; take--)
            {
                var candidate = string.Join(':', segments, consumed, take);
                if (TryGetProperty(element, candidate, out var next, out var nextName))
                {
                    element = next;
                    actualPath = Join(actualPath, nextName);
                    consumed += take;
                    found = true;
                    break;
                }
            }
            if (!found)
            {
                return false;
            }
        }

        return element.ValueKind == JsonValueKind.Object;
    }

    private static bool TryGetProperty(JsonElement element, string name, out JsonElement value, out string actualName)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                actualName = property.Name;
                return true;
            }
        }

        value = default;
        actualName = string.Empty;
        return false;
    }

    private static string Join(string parent, string name) => parent.Length == 0 ? name : parent + ":" + name;

    private static IEnumerable<(string Path, JsonElement Element)> EnumerateObjects(
        JsonElement element,
        string? parentPath
    )
    {
        foreach (var property in element.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var path = parentPath is null ? property.Name : parentPath + ":" + property.Name;
            yield return (path, property.Value);
            foreach (var nested in EnumerateObjects(property.Value, path))
            {
                yield return nested;
            }
        }
    }

    private static bool IsUnderAny(string path, IEnumerable<string> parents) =>
        parents.Any(parent => path.StartsWith(parent + ":", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Whether an object carries the built-in client's own keys: a <c>jwk</c>/<c>jwkBase64</c> (names only that
    /// model had), or an <c>authority</c> under a name that says Maskinporten. <c>authority</c> alone is what
    /// OpenID Connect options are configured with, so it is deliberately not enough.
    /// </summary>
    private static bool LooksLikeBuiltInCredentials(JsonElement element, string path)
    {
        if (HasAnyKey(element, _builtInOnlyKeys))
        {
            return true;
        }

        return HasKey(element, "authority") && path.Contains("maskinporten", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Whether an object is the external package's, so that package still reads it. A built-in-only key
    /// beside external ones says otherwise: the built-in client was meant, and the object is dead.
    /// </summary>
    private static bool IsExternalPackageObject(JsonElement element) =>
        HasAnyKey(element, _externalOnlyKeys) && !HasAnyKey(element, _builtInOnlyKeys);

    private static bool HasKey(JsonElement element, string key) =>
        element
            .EnumerateObject()
            .Any(property => string.Equals(property.Name, key, StringComparison.OrdinalIgnoreCase));

    private static bool HasAnyKey(JsonElement element, IReadOnlySet<string> keys) =>
        element.EnumerateObject().Any(property => keys.Contains(property.Name));

    private IEnumerable<string> EnumerateAppSettingsFiles()
    {
        if (!Directory.Exists(_projectFolder))
        {
            yield break;
        }

        var files = Directory
            .EnumerateFiles(_projectFolder, AppPaths.AppSettingsFilePattern, SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal);

        foreach (var file in files)
        {
            if (!IsIgnoredPath(Path.GetRelativePath(_projectFolder, file)))
            {
                yield return file;
            }
        }
    }

    /// <summary>
    /// Build output and vendored dependency trees. A settings file inside <c>node_modules</c> belongs to a
    /// third-party package, and attributing its configuration to the app would be a false report.
    /// </summary>
    private static bool IsIgnoredPath(string relativePath)
    {
        if (BuildOutputPaths.IsBuildOutput(relativePath))
        {
            return true;
        }

        var segments = relativePath.Split(
            new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
            StringSplitOptions.RemoveEmptyEntries
        );
        return segments.Any(static segment =>
            segment.Equals("node_modules", StringComparison.OrdinalIgnoreCase)
            || segment.Equals(".git", StringComparison.Ordinal)
        );
    }

    /// <summary>
    /// The parsed file, or <c>null</c> when it cannot be read. Unparsable files are skipped rather than
    /// reported: appsettings files legally contain comments and trailing commas, and a JSON complaint from
    /// an upgrade step about Maskinporten would be a confusing way to learn that.
    /// </summary>
    private static JsonDocument? TryParse(string file)
    {
        try
        {
            var options = new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            };
            return JsonDocument.Parse(File.ReadAllText(file), options);
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
