namespace Altinn.Studio.Common.Domain.App;

/// <summary>Namespaces used in process files.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
static class FormsProcess
{
    /// <summary>The namespace for the process elements.</summary>
    public const string BpmnNamespace = "http://www.omg.org/spec/BPMN/20100524/MODEL";

    /// <summary>The namespace for the app's task extensions.</summary>
    public const string AltinnNamespace = "http://altinn.no/process";

    /// <summary>BPMN shapes and edges in the diagram.</summary>
    public const string BpmnDiagramNamespace = "http://www.omg.org/spec/BPMN/20100524/DI";

    /// <summary>Diagram coordinates and bounds.</summary>
    public const string DiagramCoordinatesNamespace = "http://www.omg.org/spec/DD/20100524/DC";

    /// <summary>Diagram waypoints.</summary>
    public const string DiagramNamespace = "http://www.omg.org/spec/DD/20100524/DI";
}
