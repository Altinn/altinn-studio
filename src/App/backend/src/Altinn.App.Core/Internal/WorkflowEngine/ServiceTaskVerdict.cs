using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Altinn.App.Core.Internal.WorkflowEngine;

internal abstract record ServiceTaskVerdict
{
    private ServiceTaskVerdict() { }

    internal sealed record AwaitNextReply : ServiceTaskVerdict;

    internal sealed record Completed : ServiceTaskVerdict;

    internal sealed record EndTask(string? Action) : ServiceTaskVerdict;
}

// A different app version may read the stored verdict. Keep wire names stable and reject unknown fields.
internal static class ServiceTaskVerdictFormat
{
    public const int MaxLength = 4096;

    private const string KindProperty = "kind";
    private const string ActionProperty = "action";

    private const string AwaitNextReplyKind = "awaitNextReply";
    private const string CompletedKind = "completed";
    private const string EndTaskKind = "endTask";

    public static string Write(ServiceTaskVerdict verdict) => ToNode(verdict).ToJsonString();

    public static ServiceTaskVerdict? Read(string? value)
    {
        if (value is null)
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(value);
            return Read(document.RootElement);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string KindOf(ServiceTaskVerdict verdict) =>
        verdict switch
        {
            ServiceTaskVerdict.AwaitNextReply => AwaitNextReplyKind,
            ServiceTaskVerdict.Completed => CompletedKind,
            ServiceTaskVerdict.EndTask => EndTaskKind,
            _ => throw new UnreachableException($"Unknown verdict type: {verdict.GetType().Name}"),
        };

    private static JsonObject ToNode(ServiceTaskVerdict verdict)
    {
        var node = new JsonObject { [KindProperty] = KindOf(verdict) };
        if (verdict is ServiceTaskVerdict.EndTask { Action: { } action })
        {
            node[ActionProperty] = action;
        }

        return node;
    }

    private static ServiceTaskVerdict? Read(JsonElement element)
    {
        if (
            element.ValueKind != JsonValueKind.Object
            || !element.TryGetProperty(KindProperty, out JsonElement kind)
            || kind.ValueKind != JsonValueKind.String
        )
        {
            return null;
        }

        return kind.GetString() switch
        {
            AwaitNextReplyKind when HasOnly(element) => new ServiceTaskVerdict.AwaitNextReply(),
            CompletedKind when HasOnly(element) => new ServiceTaskVerdict.Completed(),
            EndTaskKind when HasOnly(element, ActionProperty) => ReadEndTask(element),
            _ => null,
        };
    }

    private static ServiceTaskVerdict.EndTask? ReadEndTask(JsonElement element)
    {
        if (!element.TryGetProperty(ActionProperty, out JsonElement action))
        {
            return new ServiceTaskVerdict.EndTask(Action: null);
        }

        return action.ValueKind == JsonValueKind.String ? new ServiceTaskVerdict.EndTask(action.GetString()) : null;
    }

    private static bool HasOnly(JsonElement element, params string[] known)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (!seen.Add(property.Name) || (property.Name != KindProperty && !known.Contains(property.Name)))
            {
                return false;
            }
        }

        return true;
    }
}
