using System.Linq;
using System.Xml;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

using Assert = Xunit.Assert;

public sealed class FormsProcessTests
{
    [Fact]
    public void V9StoresEachOutputInItsConfiguredDataTypeInProcessOrder()
    {
        var process = FormsProcess.Parse(
            $$"""
            <definitions xmlns="{{FormsProcess.BpmnNamespace}}" xmlns:a="{{FormsProcess.AltinnNamespace}}">
              <process>
                <task id="Pay">
                  <extensionElements><a:taskExtension>
                    <a:taskType>payment</a:taskType>
                    <a:paymentConfig>
                      <a:paymentReceiptPdfDataType>receipt</a:paymentReceiptPdfDataType>
                      <a:paymentReceiptPdfDataType>ignored</a:paymentReceiptPdfDataType>
                    </a:paymentConfig>
                  </a:taskExtension></extensionElements>
                </task>
                <task id="Sign">
                  <extensionElements><a:taskExtension>
                    <a:taskType>signing</a:taskType>
                    <a:signatureConfig>
                      <a:signingPdfDataType>signed</a:signingPdfDataType>
                      <a:signeeProviderId/>
                      <a:signeeStatesDataTypeId>states</a:signeeStatesDataTypeId>
                    </a:signatureConfig>
                  </a:taskExtension></extensionElements>
                </task>
                <serviceTask id="Create">
                  <extensionElements><a:taskExtension><a:taskType>subformPdf</a:taskType></a:taskExtension></extensionElements>
                </serviceTask>
              </process>
            </definitions>
            """
        );

        Assert.True(process.HasSingleProcess);
        var files = V9GeneratedFile.From(process).ToArray();
        Assert.Equal(
            [
                new("receipt", "Pay", V9GeneratedFile.Kind.PaymentReceipt),
                new("signed", "Sign", V9GeneratedFile.Kind.SigningPdf),
                new("states", "Sign", V9GeneratedFile.Kind.SigneeStates),
                new("ref-data-as-pdf", "Create", V9GeneratedFile.Kind.SubformPdf),
            ],
            files
        );
        Assert.Equal(
            ["application/pdf", "application/pdf", "application/json", "application/pdf"],
            files.Select(f => f.ContentType)
        );
    }

    [Fact]
    public void RuntimeSelectionDoesNotHideAmbiguityFromEditors()
    {
        var process = FormsProcess.Parse(
            $$"""
            <definitions xmlns="{{FormsProcess.BpmnNamespace}}" xmlns:a="{{FormsProcess.AltinnNamespace}}">
              <process>
                <serviceTask>
                  <extensionElements><a:taskExtension>
                    <a:taskType>pdf</a:taskType>
                    <a:taskType>payment</a:taskType>
                  </a:taskExtension></extensionElements>
                </serviceTask>
              </process>
              <process><task id="ignored"/></process>
            </definitions>
            """
        );

        Assert.False(process.HasSingleProcess);
        Assert.True(Assert.Single(process.Tasks).HasAmbiguousType);
        var file = Assert.Single(V9GeneratedFile.From(process));
        Assert.Null(file.TaskId);
        Assert.Equal(V9GeneratedFile.Kind.Pdf, file.Purpose);
    }

    [Fact]
    public void RejectsADocumentTypeDeclaration() =>
        Assert.Throws<XmlException>(() => FormsProcess.Parse("<!DOCTYPE definitions><definitions/>"));
}
