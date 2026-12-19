using System.Diagnostics;
using OpenTelemetry.Trace;

namespace Altinn.Studio.Common.Telemetry;

/// <summary>
/// Records every span, whatever the caller decided or <c>OTEL_TRACES_SAMPLER</c> says, since the collectors sample.
/// The one exception is a span under a local span that isn't recorded, such as a probe the setup left out of traces:
/// its children would otherwise be exported without their parent.
/// </summary>
internal sealed class KeepEveryTraceSampler : Sampler
{
    private static readonly SamplingResult _record = new(SamplingDecision.RecordAndSample);
    private static readonly SamplingResult _drop = new(SamplingDecision.Drop);

    public KeepEveryTraceSampler() => Description = nameof(KeepEveryTraceSampler);

    public override SamplingResult ShouldSample(in SamplingParameters samplingParameters)
    {
        ActivityContext parent = samplingParameters.ParentContext;
        bool underUnrecordedLocalSpan =
            parent.TraceId != default
            && !parent.IsRemote
            && (parent.TraceFlags & ActivityTraceFlags.Recorded) == ActivityTraceFlags.None;
        return underUnrecordedLocalSpan ? _drop : _record;
    }
}
