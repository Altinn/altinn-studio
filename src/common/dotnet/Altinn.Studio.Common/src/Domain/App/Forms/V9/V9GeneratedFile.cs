using System.Collections.Generic;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// A file stored by a built-in v9 task. The v9 instance data unit of work checks its content type
/// against the first data type with the configured ID. v8 could write it directly to storage.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V9GeneratedFile(string DataTypeId, string? TaskId, V9GeneratedFile.Kind Purpose)
{
    /// <summary>The service tasks share this data type.</summary>
    public const string PdfDataType = "ref-data-as-pdf";

    /// <summary>The file stored by the task.</summary>
    public enum Kind
    {
        /// <summary>A payment task's receipt.</summary>
        PaymentReceipt,

        /// <summary>A signing task's PDF.</summary>
        SigningPdf,

        /// <summary>A signing task's signee states.</summary>
        SigneeStates,

        /// <summary>A PDF service task's output.</summary>
        Pdf,

        /// <summary>A subform PDF service task's output.</summary>
        SubformPdf,
    }

    /// <summary>The exact content type the task writes.</summary>
    public string ContentType => Purpose == Kind.SigneeStates ? "application/json" : "application/pdf";

    /// <summary>Enumerates the files declared by the app in task order.</summary>
    public static IEnumerable<V9GeneratedFile> From(FormsProcess process)
    {
        foreach (var task in process.Tasks)
        {
            switch (task.Type)
            {
                case "payment" when task.PaymentReceipt is { } receipt:
                    yield return new(receipt, task.Id, Kind.PaymentReceipt);
                    break;
                case "signing":
                    if (task.SigningPdf is { } signing)
                    {
                        yield return new(signing, task.Id, Kind.SigningPdf);
                    }
                    if (task.HasSigneeProvider && task.SigneeStates is { } states)
                    {
                        yield return new(states, task.Id, Kind.SigneeStates);
                    }
                    break;
                case "pdf":
                    yield return new(PdfDataType, task.Id, Kind.Pdf);
                    break;
                case "subformPdf":
                    yield return new(PdfDataType, task.Id, Kind.SubformPdf);
                    break;
            }
        }
    }
}
