using System.Net;
using System.Text;
using Altinn.App.Core.Internal.Pdf.Content;

namespace Altinn.App.Core.Tests.Internal.Pdf.Content;

public class TypstPdfServiceTests
{
    [Fact]
    public async Task Pdf_HasASpan_WithTheContentAndTheRequestInSpansOfTheirOwn()
    {
        const string answer = "%PDF-1.7";
        using var telemetry = new TelemetrySink();
        PrintTestApp app = new PrintTestApp()
            .WithPage("Side1", """{"id":"tekst","type":"Paragraph"}""")
            .WithPdfLayout("""{"id":"egen","type":"Custom"}""")
            .WithTelemetry(telemetry);

        byte[] pdf = await app.MakePdf(new Skjema { Navn = "Kari" }, HttpStatusCode.OK, answer);

        Assert.Equal(answer, Encoding.UTF8.GetString(pdf));
        var spans = telemetry.CapturedActivities.ToDictionary(span => span.OperationName);
        var whole = spans["pdf.generate"];
        Assert.Equal(PrintTestApp.TaskId, whole.GetTagItem("altinn.process.task.id"));
        Assert.Equal(1, whole.GetTagItem("altinn.pdf.unprinted_components.count"));
        Assert.Equal(whole.SpanId, spans["pdf.build_document"].ParentSpanId);
        Assert.Equal(whole.SpanId, spans["pdf.request_generation"].ParentSpanId);
    }
}
