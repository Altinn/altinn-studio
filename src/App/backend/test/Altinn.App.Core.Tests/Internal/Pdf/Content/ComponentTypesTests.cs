using System.Text.Json;
using Altinn.App.Core.Internal.Pdf.Content;
using Altinn.App.Core.Tests.TestUtils;

namespace Altinn.App.Core.Tests.Internal.Pdf.Content;

public class ComponentTypesTests
{
    private const string HowToPrint =
        "An answer (Asked or Given) is read in AnswerReader.Read, and the rest (Other or LayoutOnly) is printed in "
        + "ComponentPrinter.PrintVisible. What PDFs are to leave out, such as a button, is a Control.";

    public static TheoryData<string> Types { get; } = [.. PrintedTypes];

    private static IEnumerable<string> PrintedTypes =>
        ComponentTypes.All.Select(type => type.Name).Order(StringComparer.Ordinal);

    [Fact]
    public void TypeInTheLayoutSchema_IsKnownToThePdf()
    {
        string[] unknown = [.. ReadTypesInSchema().Except(PrintedTypes)];

        Assert.True(
            unknown.Length == 0,
            $"""
            PDFs cannot show these types of component, which layouts can have: {string.Join(", ", unknown)}.
            An app that uses one gets no PDF. Decide how a PDF is to show it, and add it to ComponentTypes.cs in
            src/App/backend/src/Altinn.App.Core/Internal/Pdf/Content, with the kind that it is.
            {HowToPrint}
            """
        );
    }

    [Fact]
    public void TypeThatThePdfKnows_IsInTheLayoutSchema()
    {
        // The frontend makes a LikertItem of each row in a Likert, and the shared expression tests have one
        string[] removed = [.. PrintedTypes.Except(ReadTypesInSchema()).Except(["LikertItem"])];

        Assert.True(
            removed.Length == 0,
            $"""
            PDFs have these types of component, which layouts cannot have: {string.Join(", ", removed)}.
            Remove each from ComponentTypes.cs in src/App/backend/src/Altinn.App.Core/Internal/Pdf/Content, and the code
            there that prints it. Give it the new name instead if the component was renamed.
            """
        );
    }

    [Theory]
    [MemberData(nameof(Types))]
    public async Task TypeThatThePdfKnows_DoesNotStopThePdf(string type)
    {
        // The layout model refuses these bindings in a Map
        string bindings =
            type == "Map" ? "" : "\"group\":\"personer\",\"questions\":\"personer\",\"answer\":\"personer.navn\"";
        PrintTestApp app = new PrintTestApp()
            .WithPage("Side1", """{"id":"tekst","type":"Paragraph"}""")
            .WithPage("Side1", """{"id":"tekst","type":"Paragraph"}""", folder: PrintTestApp.SubformFolder)
            .WithPdfLayout(
                $$"""
                {"id":"komponent","type":"{{type}}","children":[],"rows":[],"cards":[],"tabs":[],"layoutSet":"Fangst",
                 "componentRef":"tekst","layers":[{"url":"https://kart.eksempel.no/{z}/{x}/{y}.png"}],
                 "dataModelBindings":{ {{bindings}} } }
                """
            );
        string? refusal = type is "Payment" or "PaymentDetails" or "SigneeList" or "SigningDocumentList"
            ? $"Component 'komponent' of type {type} cannot be printed. It belongs in a payment or signing task that the app has set up."
            : null;

        Exception? failure = await Record.ExceptionAsync(() => app.Print(new Skjema()));

        Assert.True(
            failure?.Message == refusal,
            $"""
            A component of type {type} did not print as expected in a small app. If the type is new, something in
            src/App/backend/src/Altinn.App.Core/Internal/Pdf/Content has to print it.
            {HowToPrint}
            If it lacks a setting that it always has in an app, add that to the layout in this test.
            {failure?.ToString() ?? "It was printed, although it should be refused outside its task."}
            """
        );
    }

    private static string[] ReadTypesInSchema()
    {
        string path = Path.Join([
            PathUtils.GetCoreTestsPath(),
            .. Enumerable.Repeat("..", 4),
            .. "common/ts/layout-contract/schemas/json/layout/layout.schema.v1.json".Split('/'),
        ]);
        using var schema = JsonDocument.Parse(File.ReadAllText(path));
        return schema
                .RootElement.GetProperty("definitions")
                .GetProperty("AnyComponent")
                .GetProperty("properties")
                .GetProperty("type")
                .GetProperty("enum")
                .Deserialize<string[]>()
            ?? [];
    }
}
