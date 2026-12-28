using System.Collections.Generic;
using System.Reflection;

namespace Altinn.Studio.Common.Telemetry.Tests;

/// <summary>
/// The processors of a provider, in the order they run. The SDK keeps them internal, so they're read by reflection.
/// </summary>
internal static class Pipeline
{
    private const BindingFlags Members =
        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.IgnoreCase;

    public static List<object> Processors(object provider)
    {
        var processors = new List<object>();
        Collect(Read(provider, "Processor"), processors);
        return processors;
    }

    public static object? ExporterOf(object processor) => Read(processor, "exporter");

    private static void Collect(object? processor, List<object> processors)
    {
        if (processor is null)
        {
            return;
        }

        // CompositeProcessor keeps its children in a linked list.
        object? node = Read(processor, "Head");
        if (node is null)
        {
            processors.Add(processor);
            return;
        }

        for (; node is not null; node = Read(node, "Next"))
        {
            Collect(Read(node, "Value"), processors);
        }
    }

    private static object? Read(object target, string name)
    {
        for (System.Type? type = target.GetType(); type is not null; type = type.BaseType)
        {
            if (type.GetField(name, Members) is { } field)
            {
                return field.GetValue(target);
            }
            if (type.GetProperty(name, Members) is { } property && property.GetIndexParameters().Length == 0)
            {
                return property.GetValue(target);
            }
        }
        return null;
    }
}
