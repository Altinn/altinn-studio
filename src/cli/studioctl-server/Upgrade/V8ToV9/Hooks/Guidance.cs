namespace Altinn.Studio.Cli.Upgrade.V8ToV9.Hooks;

internal static class Guidance
{
    public const string PdfGuidance =
        "Use a PDF service task in process.bpmn, or call IPdfService.GeneratePdf and add the bytes with "
        + "dataMutator.AddBinaryDataElement. Use those bytes instead of reading the PDF back. "
        + "The PDF renders stored data. Changes staged in this step, including masking, are invisible to the renderer. "
        + "Verify redaction before rendering.";

    public const string PlannedSupport = "is not yet supported and will be added to the instance data mutator";
    public const string MetadataUpdate = "updating data element metadata or tags " + PlannedSupport;
    public const string SubstatusUpdate = "setting the instance substatus " + PlannedSupport;
    public const string BinaryUpdate =
        "use UpdateBinaryDataElement only when the filename and content type stay the same. "
        + "Renaming an element "
        + PlannedSupport;
    public const string Confirmation =
        "if confirmation belongs at process end, set onProcessEnd.confirm to true and grant the service owner complete at the end event";
}
