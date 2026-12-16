using System.Text.Json;
using NuGet.Versioning;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>
/// NuGet still writes the dependency graph when it rejects a downgrade. A minimum comes from what a resolved
/// package asks for, even when a direct reference made NuGet choose a lower version.
/// </summary>
internal sealed record RestoreResult(IReadOnlyDictionary<string, NuGetVersion> Minimums, string? Error)
{
    internal static RestoreResult Read(ReadOnlyMemory<byte> assets)
    {
        using var document = JsonDocument.Parse(assets);
        var root = document.RootElement;
        var minimums = new Dictionary<string, NuGetVersion>(StringComparer.OrdinalIgnoreCase);
        var errors = new List<string>();
        var requests = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        if (root.TryGetProperty("logs", out var logs))
        {
            foreach (var log in logs.EnumerateArray())
            {
                var code = log.GetProperty("code").GetString();
                if (code != "NU1605" && log.GetProperty("level").GetString() != "Error")
                    continue;

                var message = log.GetProperty("message").GetString();
                if (log.TryGetProperty("libraryId", out var library) && library.GetString() is { } id)
                {
                    errors.Add($"{code} ({id}): {message}");
                    requests.TryAdd(id, []);
                }
                else
                    errors.Add($"{code}: {message}");
            }
        }

        var packages = root.GetProperty("targets")
            .EnumerateObject()
            .SelectMany(target => target.Value.EnumerateObject());
        foreach (var package in packages)
        {
            if (!package.Value.TryGetProperty("dependencies", out var dependencies))
                continue;
            foreach (var dependency in dependencies.EnumerateObject())
            {
                var id = dependency.Name;
                var required = dependency.Value.GetString();
                if (requests.TryGetValue(id, out var by))
                    by.Add($"{package.Name} requires {id} {required}.");

                if (
                    required is not null
                    && VersionRange.TryParse(required, out var range)
                    && range.IsMinInclusive
                    && range.MinVersion is { } min
                    && (!minimums.TryGetValue(id, out var previous) || min > previous)
                )
                    minimums[id] = min;
            }
        }

        foreach (var by in requests.Values)
            errors.AddRange(by.Distinct(StringComparer.Ordinal));
        return new RestoreResult(minimums, errors.Count == 0 ? null : string.Join(Environment.NewLine, errors));
    }
}
