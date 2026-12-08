using System;

namespace Altinn.Studio.Common.Serialization;

#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class NanoYamlException : Exception
{
    public NanoYamlException() { }

    public NanoYamlException(string message)
        : base(message) { }

    public NanoYamlException(string message, Exception innerException)
        : base(message, innerException) { }

    public NanoYamlException(string message, YamlMark start, int? maxDepth = null)
        : base($"{message} ({start})")
    {
        Start = start;
        MaxDepth = maxDepth;
    }

    public YamlMark Start { get; }
    public int Line => Start.Line;
    public int Column => Start.Column;
    public int? MaxDepth { get; }
    public bool IsMaxDepthExceeded => MaxDepth.HasValue;
}
