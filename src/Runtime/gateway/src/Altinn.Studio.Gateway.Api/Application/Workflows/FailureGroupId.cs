using System.Buffers;
using System.Security.Cryptography;
using System.Text.Json;
using Altinn.Studio.Gateway.Contracts.Workflows;

namespace Altinn.Studio.Gateway.Api.Application;

/// <summary>
/// Names the failure group of a bulk resume in telemetry. A group is selected by text from the
/// app's errors, which can hold personal data and never goes in a log, so a log line carries this
/// instead. Designer computes the same value for the same group, which is how its line and the
/// gateway's are matched to each other and to the request in Designer's admin audit log.
/// </summary>
internal static class FailureGroupId
{
    private const int IdBytes = 8;

    /// <summary>The first bytes, as hex, of a SHA-256 hash of the fields that select the group.</summary>
    public static string Of(ResumeFailedWorkflowsRequest request)
    {
        var selection = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(selection))
        {
            writer.WriteStartArray();
            writer.WriteStringValue(request.StepOperationId);
            writer.WriteStartArray();
            foreach (var label in (request.StepLabels ?? []).OrderBy(label => label.Key, StringComparer.Ordinal))
            {
                writer.WriteStartArray();
                writer.WriteStringValue(label.Key);
                writer.WriteStringValue(label.Value);
                writer.WriteEndArray();
            }
            writer.WriteEndArray();
            if (request.HttpStatusCode is { } httpStatusCode)
                writer.WriteNumberValue(httpStatusCode);
            else
                writer.WriteNullValue();
            writer.WriteStringValue(request.ErrorType);
            writer.WriteStringValue(request.MessageContains);
            writer.WriteStringValue(request.NormalizedMessage);
            writer.WriteEndArray();
        }

        return Convert.ToHexString(SHA256.HashData(selection.WrittenSpan).AsSpan(0, IdBytes));
    }
}
