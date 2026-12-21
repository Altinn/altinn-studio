using System.Diagnostics;

namespace Altinn.App.Core.Features;

partial class Telemetry
{
    internal Activity? StartSerializeToXmlActivity(Type typeToSerialize)
    {
        var activity = LibraryActivitySource.StartActivity("serialization.serialize_xml");
        activity?.SetTag("altinn.data.model.type", typeToSerialize.FullName);
        return activity;
    }

    internal Activity? StartSerializeToJsonActivity(Type typeToSerialize)
    {
        var activity = LibraryActivitySource.StartActivity("serialization.serialize_json");
        activity?.SetTag("altinn.data.model.type", typeToSerialize.FullName);
        return activity;
    }

    internal Activity? StartDeserializeFromXmlActivity(Type typeToDeserialize)
    {
        var activity = LibraryActivitySource.StartActivity("serialization.deserialize_xml");
        activity?.SetTag("altinn.data.model.type", typeToDeserialize.FullName);
        return activity;
    }

    internal Activity? StartDeserializeFromJsonActivity(Type typeToDeserialize)
    {
        var activity = LibraryActivitySource.StartActivity("serialization.deserialize_json");
        activity?.SetTag("altinn.data.model.type", typeToDeserialize.FullName);
        return activity;
    }
}
