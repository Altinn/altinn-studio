using System.Linq;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

using Assert = Xunit.Assert;

internal static class ProcessFixture
{
    internal const string Namespaces =
        "xmlns:bpmn=\"http://www.omg.org/spec/BPMN/20100524/MODEL\" xmlns:altinn=\"http://altinn.no/process\"";

    internal static FormsProcessDocument Process(params string[] elements)
    {
        string xml =
            $"<bpmn:definitions {Namespaces}>\n  <bpmn:process id=\"p\">\n"
            + string.Concat(elements.Select(e => "    " + e + "\n"))
            + "  </bpmn:process>\n</bpmn:definitions>\n";
        Assert.True(FormsProcessDocument.TryParse(TextContent.From(xml).Encode(), out var document, out _));
        return document;
    }

    internal static string Typed(string id, string type, string element = "task") =>
        $"<bpmn:{element} id=\"{id}\"><bpmn:extensionElements><altinn:taskExtension><altinn:taskType>{type}</altinn:taskType></altinn:taskExtension></bpmn:extensionElements></bpmn:{element}>";
}
