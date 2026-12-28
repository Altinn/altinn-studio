using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Designer.Tests.Controllers.ApiTests;
using Designer.Tests.Utils;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace Designer.Tests.Controllers.LayoutController;

/// <summary>
/// The PDF page is named by pdfLayoutName in Settings.json and is usually in neither the page order nor
/// a page group. These tests pin that deleting it removes its layout file and that name, and leaves the
/// other pages as they were, whether the layout set uses a page order or page groups. An app can also
/// list the PDF page in the order or a group, and then it leaves that too.
/// </summary>
public class DeletePageTests(WebApplicationFactory<Program> factory)
    : DesignerEndpointsTestsBase<DeletePageTests>(factory),
        IClassFixture<WebApplicationFactory<Program>>
{
    private const string Org = "ttd";
    private const string Developer = "testUser";
    private const string PdfPageId = "PdfPage";

    [Theory]
    [InlineData("app-with-layoutsets-v9", "Task_1", "order")]
    [InlineData("app-with-groups-and-task-navigation", "form", "groups")]
    public async Task DeletePage_WhenPageIsThePdfPage_DeletesItsLayoutFileAndPdfLayoutName(
        string repository,
        string layoutSetName,
        string pagesPropertyName
    )
    {
        // Arrange
        string targetRepository = TestDataHelper.GenerateTestRepoName();
        await CopyRepositoryForTest(Org, repository, Developer, targetRepository);
        JsonNode pagesBefore = ReadPages(targetRepository, layoutSetName)[pagesPropertyName].DeepClone();
        AddPdfPage(targetRepository, layoutSetName);

        // Act
        using HttpResponseMessage response = await HttpClient.DeleteAsync(
            $"/designer/api/{Org}/{targetRepository}/layouts/layoutSet/{layoutSetName}/pages/{PdfPageId}"
        );

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(File.Exists(PdfLayoutFilePath(targetRepository, layoutSetName)));
        JsonObject pagesAfter = ReadPages(targetRepository, layoutSetName);
        Assert.False(pagesAfter.ContainsKey("pdfLayoutName"));
        Assert.True(JsonNode.DeepEquals(pagesBefore, pagesAfter[pagesPropertyName]));
    }

    [Fact]
    public async Task DeletePage_WhenThePdfPageIsAlsoInTheOrder_RemovesItFromBoth()
    {
        // Arrange
        const string LayoutSetName = "Task_1";
        const string PageId = "Side1";
        string targetRepository = TestDataHelper.GenerateTestRepoName();
        await CopyRepositoryForTest(Org, "app-with-layoutsets-v9", Developer, targetRepository);
        string settingsPath = SettingsFilePath(targetRepository, LayoutSetName);
        JsonObject settings = JsonNode.Parse(File.ReadAllText(settingsPath)).AsObject();
        settings["pages"]["pdfLayoutName"] = PageId;
        File.WriteAllText(settingsPath, settings.ToJsonString());

        // Act
        using HttpResponseMessage response = await HttpClient.DeleteAsync(
            $"/designer/api/{Org}/{targetRepository}/layouts/layoutSet/{LayoutSetName}/pages/{PageId}"
        );

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        JsonObject pagesAfter = ReadPages(targetRepository, LayoutSetName);
        Assert.False(pagesAfter.ContainsKey("pdfLayoutName"));
        Assert.Empty(pagesAfter["order"].AsArray());
    }

    [Theory]
    [InlineData("info1", 4)]
    [InlineData("important", 3)]
    public async Task DeletePage_WhenThePdfPageIsAlsoInAGroup_RemovesItFromBothAndDropsAnEmptyGroup(
        string pageId,
        int expectedGroupCount
    )
    {
        // Arrange
        const string LayoutSetName = "form";
        string targetRepository = TestDataHelper.GenerateTestRepoName();
        await CopyRepositoryForTest(Org, "app-with-groups-and-task-navigation", Developer, targetRepository);
        string settingsPath = SettingsFilePath(targetRepository, LayoutSetName);
        JsonObject settings = JsonNode.Parse(File.ReadAllText(settingsPath)).AsObject();
        settings["pages"]["pdfLayoutName"] = pageId;
        File.WriteAllText(settingsPath, settings.ToJsonString());

        // Act
        using HttpResponseMessage response = await HttpClient.DeleteAsync(
            $"/designer/api/{Org}/{targetRepository}/layouts/layoutSet/{LayoutSetName}/pages/{pageId}"
        );

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        JsonObject pagesAfter = ReadPages(targetRepository, LayoutSetName);
        Assert.False(pagesAfter.ContainsKey("pdfLayoutName"));
        JsonArray groupsAfter = pagesAfter["groups"].AsArray();
        Assert.Equal(expectedGroupCount, groupsAfter.Count);
        Assert.DoesNotContain(
            groupsAfter,
            group => group["order"].AsArray().Any(page => page.GetValue<string>() == pageId)
        );
    }

    [Fact]
    public async Task DeletePage_WhenThePdfPageHasNoLayoutFile_RemovesPdfLayoutName()
    {
        // Arrange: Settings.json names a PDF page whose layout file is gone, as after an edit outside Designer.
        const string LayoutSetName = "Task_1";
        string targetRepository = TestDataHelper.GenerateTestRepoName();
        await CopyRepositoryForTest(Org, "app-with-layoutsets-v9", Developer, targetRepository);
        AddPdfPage(targetRepository, LayoutSetName);
        File.Delete(PdfLayoutFilePath(targetRepository, LayoutSetName));

        // Act
        using HttpResponseMessage response = await HttpClient.DeleteAsync(
            $"/designer/api/{Org}/{targetRepository}/layouts/layoutSet/{LayoutSetName}/pages/{PdfPageId}"
        );

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(ReadPages(targetRepository, LayoutSetName).ContainsKey("pdfLayoutName"));
    }

    [Fact]
    public async Task DeletePage_WhenPageIsThePdfPage_KeepsTheNavigationButtonsOfTheOnlyPage()
    {
        // Arrange: deleting a page that leaves one page in the order removes that page's navigation buttons, but
        // the PDF page is not in the order, so deleting it leaves the order as it was.
        const string LayoutSetName = "Task_1";
        string targetRepository = TestDataHelper.GenerateTestRepoName();
        await CopyRepositoryForTest(Org, "app-with-layoutsets-v9", Developer, targetRepository);
        AddPdfPage(targetRepository, LayoutSetName);
        string side1Path = Path.Combine(LayoutSetDirectory(targetRepository, LayoutSetName), "layouts", "Side1.json");
        JsonObject side1 = new()
        {
            ["data"] = new JsonObject
            {
                ["layout"] = new JsonArray(new JsonObject { ["id"] = "nav", ["type"] = "NavigationButtons" }),
            },
        };
        File.WriteAllText(side1Path, side1.ToJsonString());

        // Act
        using HttpResponseMessage response = await HttpClient.DeleteAsync(
            $"/designer/api/{Org}/{targetRepository}/layouts/layoutSet/{LayoutSetName}/pages/{PdfPageId}"
        );

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        JsonArray side1Components = JsonNode.Parse(File.ReadAllText(side1Path))["data"]["layout"].AsArray();
        Assert.Single(side1Components, component => component["type"].GetValue<string>() == "NavigationButtons");
    }

    [Fact]
    public async Task DeletePage_WhenPageIsThePdfPage_RemovesSummariesOfItsComponents()
    {
        // Arrange
        const string LayoutSetName = "Task_1";
        const string PdfComponentId = "pdf-paragraph";
        string targetRepository = TestDataHelper.GenerateTestRepoName();
        await CopyRepositoryForTest(Org, "app-with-layoutsets-v9", Developer, targetRepository);
        AddPdfPage(targetRepository, LayoutSetName);
        JsonObject pdfLayout = new()
        {
            ["data"] = new JsonObject
            {
                ["layout"] = new JsonArray(new JsonObject { ["id"] = PdfComponentId, ["type"] = "Paragraph" }),
            },
        };
        File.WriteAllText(PdfLayoutFilePath(targetRepository, LayoutSetName), pdfLayout.ToJsonString());
        string side1Path = Path.Combine(LayoutSetDirectory(targetRepository, LayoutSetName), "layouts", "Side1.json");
        JsonObject side1 = new()
        {
            ["data"] = new JsonObject
            {
                ["layout"] = new JsonArray(
                    new JsonObject
                    {
                        ["id"] = "summary-of-pdf-paragraph",
                        ["type"] = "Summary2",
                        ["target"] = new JsonObject { ["type"] = "component", ["id"] = PdfComponentId },
                    }
                ),
            },
        };
        File.WriteAllText(side1Path, side1.ToJsonString());

        // Act
        using HttpResponseMessage response = await HttpClient.DeleteAsync(
            $"/designer/api/{Org}/{targetRepository}/layouts/layoutSet/{LayoutSetName}/pages/{PdfPageId}"
        );

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        JsonArray side1ComponentsAfter = JsonNode.Parse(File.ReadAllText(side1Path))["data"]["layout"].AsArray();
        Assert.Empty(side1ComponentsAfter);
    }

    /// <summary>
    /// Writes a PDF page into the layout set the way Designer leaves it: a layout file, and its name as
    /// pdfLayoutName in Settings.json, outside the page order and the page groups.
    /// </summary>
    /// <param name="repository">The repository to write the page into.</param>
    /// <param name="layoutSetName">The name of the layout set to write the page into.</param>
    private static void AddPdfPage(string repository, string layoutSetName)
    {
        JsonObject layout = new() { ["data"] = new JsonObject { ["layout"] = new JsonArray() } };
        File.WriteAllText(PdfLayoutFilePath(repository, layoutSetName), layout.ToJsonString());

        string settingsPath = SettingsFilePath(repository, layoutSetName);
        JsonObject settings = JsonNode.Parse(File.ReadAllText(settingsPath)).AsObject();
        settings["pages"]["pdfLayoutName"] = PdfPageId;
        File.WriteAllText(settingsPath, settings.ToJsonString());
    }

    private static JsonObject ReadPages(string repository, string layoutSetName) =>
        JsonNode.Parse(File.ReadAllText(SettingsFilePath(repository, layoutSetName)))["pages"].AsObject();

    private static string PdfLayoutFilePath(string repository, string layoutSetName) =>
        Path.Combine(LayoutSetDirectory(repository, layoutSetName), "layouts", $"{PdfPageId}.json");

    private static string SettingsFilePath(string repository, string layoutSetName) =>
        Path.Combine(LayoutSetDirectory(repository, layoutSetName), "Settings.json");

    private static string LayoutSetDirectory(string repository, string layoutSetName) =>
        Path.Combine(
            TestDataHelper.GetTestDataRepositoryDirectory(Org, repository, Developer),
            "App",
            "ui",
            layoutSetName
        );
}
