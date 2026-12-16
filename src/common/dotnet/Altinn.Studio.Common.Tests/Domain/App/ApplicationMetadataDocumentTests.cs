using System;
using System.Linq;
using System.Text;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

using Assert = Xunit.Assert;

public sealed class ApplicationMetadataDocumentTests
{
    [Fact]
    public void ReadsValuesDerivedFromForms()
    {
        Assert.True(
            FormsApplicationMetadataDocument.TryParse(
                """
        {"dataFields":[{"id":"number","dataTypeId":"model","path":"Info.Number"}],
        "PresentationFields":[{"id":"title","dataTypeId":"second","path":"Name"}]}
        """u8,
                out var document,
                out _
            )
        );
        var parser = new V8ApplicationMetadataParser(document);
        Assert.True(parser.TryParseDataFields(out var data, out _));
        Assert.True(parser.TryParsePresentationFields(out var texts, out _));
        var number = Assert.Single(data);
        Assert.Equal(("number", "model", "Info.Number"), (number.Id, number.DataTypeId, number.Path));
        var title = Assert.Single(texts);
        Assert.Equal(("title", "second", "Name"), (title.Id, title.DataTypeId, title.Path));
    }

    [Theory]
    [InlineData("null", "/dataFields/0")]
    [InlineData("""{"id":"a","ID":"b"}""", "/dataFields/0/id")]
    [InlineData("""{"id":"a"}""", "/dataFields/0/dataTypeId")]
    [InlineData("""{"id":"a","dataTypeId":"form","path":1}""", "/dataFields/0/path")]
    public void MalformedFieldReportsItsPlace(string field, string path)
    {
        Assert.True(
            FormsApplicationMetadataDocument.TryParse(
                Encoding.UTF8.GetBytes("{\"dataFields\":[" + field + "]}"),
                out var document,
                out _
            )
        );
        Assert.False(new V8ApplicationMetadataParser(document).TryParseDataFields(out var fields, out var problem));
        Assert.Empty(fields);
        Assert.Equal(path, problem.Path);
    }

    [Fact]
    public void AFileThatCannotBeParsedSaysWhy()
    {
        byte[] latin1 = Encoding.Latin1.GetBytes("""{"title":"søknad"}""");
        Assert.False(FormsApplicationMetadataDocument.TryParse(latin1, out _, out var notUtf8));
        Assert.IsType<AppFileError.NotUtf8>(notUtf8);

        var broken = TextContent.From("{\n  \"dataTypes\": [\n");
        Assert.False(FormsApplicationMetadataDocument.TryParse(broken.Encode(), out _, out var notJson));
        Assert.Equal(3, Assert.IsType<AppFileError.NotJson>(notJson).Position.Line);

        Assert.False(
            FormsApplicationMetadataDocument.TryParse(TextContent.From("[]").Encode(), out _, out var notAnObject)
        );
        Assert.IsType<AppFileError.NotAnObject>(notAnObject);
    }

    [Theory]
    [InlineData("""{}""", 0, null)]
    [InlineData("""{"dataTypes":null}""", 0, null)]
    [InlineData("""{"dataTypes":[]}""", 0, null)]
    [InlineData("""{/* c */"DataTypes":[{}, 5,],}""", 2, null)]
    [InlineData("""{"dataTypes":{}}""", 0, "WrongType /dataTypes")]
    [InlineData("""{"dataTypes":[{}],"DataTypes":[{},{}]}""", 0, "Repeated /dataTypes")]
    public void TheDocumentFindsTheDataTypesOrSaysWhyItCannot(string text, int count, string? problem)
    {
        var document = Parse(text);
        Assert.Equal(Enumerable.Range(0, count), document.DataTypes.Select(dataType => dataType.Index));
        Assert.Equal(problem, document.Problems.Select(p => $"{p.Kind} {p.Path}").SingleOrDefault());
    }

    [Fact]
    public void RepeatedIdsKeepTheirCaseAndPositionsAcrossAnInvalidDeclaration()
    {
        var document = Items("""{"id":"z"},{"id":"a"},{"ID":"Z"},{"id":"a"},null,{"id":"z"},{"id":"a"}""");
        var parser = new V9ApplicationMetadataParser(document);
        Assert.Equal(
            ["z", "a", "Z", "a", null, "z", "a"],
            document.DataTypes.Select(entry => parser.TryParse(entry, out var parsed, out _) ? parsed.Id : null)
        );
    }

    [Fact]
    public void AnEntryKnowsWhereItIsWritten()
    {
        var document = Parse("{\n  \"dataTypes\": [\n    {\"id\": \"a\"},\n    5\n  ]\n}");
        Assert.Equal(new TextPosition(3, 5), document.DataTypes[0].Range.Start);
        Assert.Equal(new TextPosition(4, 5), document.DataTypes[1].Range.Start);
    }

    [Theory]
    [InlineData("""{"id":"model"}""", "model", null)]
    [InlineData("""{"ID":"model","taskId":"Task_1"}""", "model", "Task_1")]
    [InlineData("""{"id":"model","TaskId":""}""", "model", null)]
    [InlineData("""{"id":"model","taskId":null}""", "model", null)]
    [InlineData("""{"id":"model","taskId":"Task_1","taskIds":["other", 5]}""", "model", "Task_1")]
    public void V8ParsesTheOneTaskOfADataType(string item, string id, string? taskId)
    {
        var document = Items(item);
        Assert.True(new V8ApplicationMetadataParser(document).TryParse(document.DataTypes[0], out var dataType, out _));
        Assert.Equal(id, dataType.Id);
        Assert.Equal(taskId, dataType.TaskId);
    }

    [Theory]
    [InlineData("""{"id":"model"}""", null)]
    [InlineData("""{"id":"model","appLogic":null}""", null)]
    [InlineData("""{"id":"model","appLogic":{"classRef":""}}""", null)]
    [InlineData("""{"id":"model","AppLogic":{"ClassRef":"Altinn.App.Models.Model"}}""", "Altinn.App.Models.Model")]
    public void V8ParsesTheClassOfTheDataModel(string item, string? classRef)
    {
        var document = Items(item);
        Assert.True(new V8ApplicationMetadataParser(document).TryParse(document.DataTypes[0], out var dataType, out _));
        Assert.Equal(classRef, dataType.ClassRef);
    }

    [Theory]
    [InlineData("""{"id":"model"}""", null)]
    [InlineData("""{"id":"model","taskIds":null}""", null)]
    [InlineData("""{"id":"model","TaskIds":[]}""", "")]
    [InlineData("""{"id":"model","taskIds":["a", "b"]}""", "a,b")]
    [InlineData("""{"id":"model","taskIds":["a"],"taskId":5}""", "a")]
    public void V9ParsesTheTasksOfADataTypeAndNeverTheV8Task(string item, string? taskIds)
    {
        var document = Items(item);
        Assert.True(new V9ApplicationMetadataParser(document).TryParse(document.DataTypes[0], out var dataType, out _));
        Assert.Equal("model", dataType.Id);
        Assert.Equal(taskIds, dataType.TaskIds is { } tasks ? string.Join(",", tasks) : null);
    }

    [Theory]
    [InlineData("""{"id":"model"}""", null, null)]
    [InlineData("""{"id":"model","allowedContributers":null,"allowedContributors":null}""", null, null)]
    [InlineData("""{"id":"model","AllowedContributers":["app:owned"]}""", "app:owned", null)]
    [InlineData("""{"id":"model","allowedContributors":[]}""", null, "")]
    [InlineData(
        """{"id":"model","allowedContributers":["org:ttd"],"allowedContributors":["app:owned", "orgno:1"]}""",
        "org:ttd",
        "app:owned,orgno:1"
    )]
    public void EachVersionParsesTheContributorsUnderItsOwnSpelling(string item, string? v8, string? v9)
    {
        var document = Items(item);
        Assert.True(new V8ApplicationMetadataParser(document).TryParse(document.DataTypes[0], out var before, out _));
        Assert.True(new V9ApplicationMetadataParser(document).TryParse(document.DataTypes[0], out var after, out _));
        Assert.Equal(v8, before.AllowedContributors is { } legacy ? string.Join(",", legacy) : null);
        Assert.Equal(v9, after.AllowedContributors is { } current ? string.Join(",", current) : null);
    }

    [Theory]
    [InlineData("""{"id":"model"}""", null)]
    [InlineData("""{"id":"model","allowedContentTypes":null}""", null)]
    [InlineData("""{"id":"model","allowedContentTypes":[]}""", "")]
    [InlineData(
        """{"id":"model","AllowedContentTypes":["application/pdf", "Application/JSON"]}""",
        "application/pdf,Application/JSON"
    )]
    public void V9ParsesTheContentTypesAsWritten(string item, string? contentTypes)
    {
        var document = Items(item);
        Assert.True(new V9ApplicationMetadataParser(document).TryParse(document.DataTypes[0], out var dataType, out _));
        Assert.Equal(contentTypes, dataType.AllowedContentTypes is { } allowed ? string.Join(",", allowed) : null);
    }

    [Theory]
    [InlineData("5", "WrongType /dataTypes/0", "WrongType /dataTypes/0")]
    [InlineData("""{}""", "Missing /dataTypes/0/id", "Missing /dataTypes/0/id")]
    [InlineData("""{"id":null}""", "Missing /dataTypes/0/id", "Missing /dataTypes/0/id")]
    [InlineData("""{"id":""}""", "Missing /dataTypes/0/id", "Missing /dataTypes/0/id")]
    [InlineData("""{"id":5}""", "WrongType /dataTypes/0/id", "WrongType /dataTypes/0/id")]
    [InlineData("""{"id":"a","Id":"b"}""", "Repeated /dataTypes/0/id", "Repeated /dataTypes/0/id")]
    [InlineData("""{"id":"a","taskId":5}""", "WrongType /dataTypes/0/taskId", null)]
    [InlineData("""{"id":"a","taskId":"x","TaskId":"y"}""", "Repeated /dataTypes/0/taskId", null)]
    [InlineData("""{"id":"a","taskIds":"x"}""", null, "WrongType /dataTypes/0/taskIds")]
    [InlineData("""{"id":"a","taskIds":["x", null]}""", null, "WrongType /dataTypes/0/taskIds/1")]
    [InlineData("""{"id":"a","taskIds":[],"TASKIDS":["x"]}""", null, "Repeated /dataTypes/0/taskIds")]
    [InlineData(
        """{"id":"a","allowedContributers":"app:owned"}""",
        "WrongType /dataTypes/0/allowedContributers",
        "WrongType /dataTypes/0/allowedContributers"
    )]
    [InlineData(
        """{"id":"a","allowedContributers":[],"ALLOWEDCONTRIBUTERS":["x"]}""",
        "Repeated /dataTypes/0/allowedContributers",
        "Repeated /dataTypes/0/allowedContributers"
    )]
    [InlineData("""{"id":"a","allowedContributors":{}}""", null, "WrongType /dataTypes/0/allowedContributors")]
    [InlineData("""{"id":"a","allowedContributors":[1]}""", null, "WrongType /dataTypes/0/allowedContributors/0")]
    [InlineData(
        """{"id":"a","allowedContributors":[],"AllowedContributors":[]}""",
        null,
        "Repeated /dataTypes/0/allowedContributors"
    )]
    [InlineData(
        """{"id":"a","allowedContentTypes":"application/pdf"}""",
        null,
        "WrongType /dataTypes/0/allowedContentTypes"
    )]
    [InlineData("""{"id":"a","allowedContentTypes":[false]}""", null, "WrongType /dataTypes/0/allowedContentTypes/0")]
    [InlineData("""{"id":"a","appLogic":[]}""", "WrongType /dataTypes/0/appLogic", null)]
    [InlineData("""{"id":"a","appLogic":{"classRef":7}}""", "WrongType /dataTypes/0/appLogic/classRef", null)]
    [InlineData("""{"id":"a","appLogic":{},"AppLogic":{}}""", "Repeated /dataTypes/0/appLogic", null)]
    public void ADataTypeThatDoesNotParseGivesItsProblem(string item, string? v8, string? v9)
    {
        var document = Items(item);
        var entry = document.DataTypes[0];
        Assert.Equal(v8 is null, new V8ApplicationMetadataParser(document).TryParse(entry, out _, out var first));
        Assert.Equal(v8, first is null ? null : $"{first.Kind} {first.Path}");
        Assert.Equal(v9 is null, new V9ApplicationMetadataParser(document).TryParse(entry, out _, out var second));
        Assert.Equal(v9, second is null ? null : $"{second.Kind} {second.Path}");
    }

    [Fact]
    public void AProblemSaysWhereItIsAndOneBadDataTypeDoesNotStopTheNext()
    {
        var document = Parse("{\"dataTypes\":[\n{\"id\":\"a\",\n\"taskId\":7},\n{\"id\":\"b\",\"taskId\":\"T\"}]}");
        var parser = new V8ApplicationMetadataParser(document);
        Assert.False(parser.TryParse(document.DataTypes[0], out _, out var problem));
        Assert.Equal(new TextPosition(3, 10), problem.Range.Start);
        Assert.True(parser.TryParse(document.DataTypes[1], out var second, out _));
        Assert.Equal("T", second.TaskId);
    }

    [Fact]
    public void AVersionReadsOnlyItsOwnPropertyFromTheSameDocument()
    {
        var legacy = Parse(TaskBindingApps.Legacy.ReadText(AppPaths.Metadata));
        Assert.True(new V8ApplicationMetadataParser(legacy).TryParse(legacy.DataTypes[0], out var v8, out _));
        Assert.True(new V9ApplicationMetadataParser(legacy).TryParse(legacy.DataTypes[0], out var v9, out _));
        Assert.Equal("Task_1", v8.TaskId);
        Assert.Null(v9.TaskIds);

        var conflicting = Parse(TaskBindingApps.Conflicting.ReadText(AppPaths.Metadata));
        Assert.True(new V8ApplicationMetadataParser(conflicting).TryParse(conflicting.DataTypes[0], out v8, out _));
        Assert.True(new V9ApplicationMetadataParser(conflicting).TryParse(conflicting.DataTypes[0], out v9, out _));
        Assert.Equal("Task_1", v8.TaskId);
        Assert.Equal(["Task_2"], v9.TaskIds);
    }

    [Fact]
    public void ParsedDataTypesCompareByWhatTheySay()
    {
        var (one, other) = (Items("""{"id":"a","taskIds":["x"]}"""), Items("""{ "taskIds" : [ "x" ], "ID":"a" }"""));
        Assert.True(new V9ApplicationMetadataParser(one).TryParse(one.DataTypes[0], out var first, out _));
        Assert.True(new V9ApplicationMetadataParser(other).TryParse(other.DataTypes[0], out var second, out _));
        Assert.Equal(first, second);
    }

    [Fact]
    public void AParserParsesOnlyItsOwnDocument()
    {
        var (one, other) = (Items("{}"), Items("{}"));
        Assert.Throws<ArgumentException>(() =>
            new V8ApplicationMetadataParser(one).TryParse(other.DataTypes[0], out _, out _)
        );
        Assert.Throws<ArgumentException>(() =>
            new V9ApplicationMetadataParser(one).TryParse(other.DataTypes[0], out _, out _)
        );
    }

    [Theory]
    [InlineData("""{"id":"ttd/myapp"}""", "ttd/myapp", false)]
    [InlineData("""{"ID":"ttd/myapp","autoDeleteOnProcessEnd":true}""", "ttd/myapp", true)]
    [InlineData("""{"id":"ttd/myapp","AutoDeleteOnProcessEnd":null}""", "ttd/myapp", false)]
    [InlineData("""{"id":"ttd/claims--archive","autoDeleteOnProcessEnd":true}""", "ttd/claims--archive", true)]
    [InlineData("""{"id":"TTD/My_App"}""", "TTD/My_App", false)]
    [InlineData("""{"id":"ttd/a"}""", "ttd/a", false)]
    public void V9ParsesWhoTheAppIsAndWhetherItDeletesItsInstancesAtProcessEnd(string text, string id, bool autoDelete)
    {
        Assert.True(new V9ApplicationMetadataParser(Parse(text)).TryParseApplication(out var application, out _));
        Assert.Equal((id, autoDelete), (application.Id.ToString(), application.AutoDeleteOnProcessEnd));
    }

    [Theory]
    [InlineData("""{"org":"ttd"}""", "Missing /id")]
    [InlineData("""{"id":""}""", "WrongType /id")]
    [InlineData("""{"id":"myapp"}""", "WrongType /id")]
    [InlineData("""{"id":"ttd//myapp"}""", "WrongType /id")]
    [InlineData("""{"id":"ttd/"}""", "WrongType /id")]
    [InlineData("""{"id":"/myapp"}""", "WrongType /id")]
    [InlineData("""{"id":5}""", "WrongType /id")]
    [InlineData("""{"id":"ttd/a","Id":"ttd/b"}""", "Repeated /id")]
    [InlineData("""{"id":"ttd/myapp","autoDeleteOnProcessEnd":"true"}""", "WrongType /autoDeleteOnProcessEnd")]
    [InlineData(
        """{"id":"ttd/myapp","autoDeleteOnProcessEnd":true,"AutoDeleteOnProcessEnd":false}""",
        "Repeated /autoDeleteOnProcessEnd"
    )]
    public void AnAppThatDoesNotSayWhoItIsOrSaysItWronglyGivesAProblem(string text, string problem)
    {
        Assert.False(new V9ApplicationMetadataParser(Parse(text)).TryParseApplication(out _, out var found));
        Assert.Equal(problem, $"{found.Kind} {found.Path}");
    }

    private static FormsApplicationMetadataDocument Items(string items) => Parse($$"""{"dataTypes":[{{items}}]}""");

    private static FormsApplicationMetadataDocument Parse(string text) =>
        JsonDocumentTest.Read<FormsApplicationMetadataDocument>(text, FormsApplicationMetadataDocument.TryParse);

    [Theory]
    [InlineData("""{"id":"ttd/myapp"}""", null)]
    [InlineData("""{"id":"ttd/myapp","onProcessEnd":null}""", null)]
    [InlineData("""{"id":"ttd/myapp","onProcessEnd":{}}""", null)]
    [InlineData("""{"id":"ttd/myapp","onProcessEnd":{"confirm":null}}""", null)]
    [InlineData("""{"id":"ttd/myapp","OnProcessEnd":{"Confirm":true}}""", true)]
    [InlineData("""{"id":"ttd/myapp","onProcessEnd":{"confirm":false}}""", false)]
    public void V9ParsesWhetherTheAppConfirmsItsInstancesAtProcessEnd(string text, bool? confirm)
    {
        Assert.True(new V9ApplicationMetadataParser(Parse(text)).TryParseApplication(out var application, out _));
        Assert.Equal(confirm, application.ConfirmOnProcessEnd);
    }

    [Theory]
    [InlineData("""{"id":"ttd/myapp","onProcessEnd":true}""", "WrongType /onProcessEnd")]
    [InlineData("""{"id":"ttd/myapp","onProcessEnd":{},"OnProcessEnd":{}}""", "Repeated /onProcessEnd")]
    [InlineData("""{"id":"ttd/myapp","onProcessEnd":{"confirm":"true"}}""", "WrongType /onProcessEnd/confirm")]
    [InlineData(
        """{"id":"ttd/myapp","onProcessEnd":{"confirm":true,"Confirm":true}}""",
        "Repeated /onProcessEnd/confirm"
    )]
    public void AnOnProcessEndThatIsNotAnObjectWithATrueOrFalseConfirmGivesAProblem(string text, string problem)
    {
        Assert.False(new V9ApplicationMetadataParser(Parse(text)).TryParseApplication(out _, out var found));
        Assert.Equal(problem, $"{found.Kind} {found.Path}");
    }

    [Theory]
    [InlineData("""{"id":"ttd/myapp"}""", null)]
    [InlineData("""{"id":"ttd/myapp","enablePdfCreation":true}""", true)]
    [InlineData("""{"id":"ttd/myapp","EnablePdfCreation":false}""", false)]
    public void V8ParsesRootEnablePdfCreation(string text, bool? expected)
    {
        Assert.True(new V8ApplicationMetadataParser(Parse(text)).TryParseEnablePdfCreation(out var value, out _));
        Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData("""{"enablePdfCreation":null}""", "WrongType /enablePdfCreation")]
    [InlineData("""{"enablePdfCreation":"true"}""", "WrongType /enablePdfCreation")]
    [InlineData("""{"enablePdfCreation":true,"EnablePdfCreation":false}""", "Repeated /enablePdfCreation")]
    public void InvalidRootEnablePdfCreationGivesAProblem(string text, string expected)
    {
        Assert.False(new V8ApplicationMetadataParser(Parse(text)).TryParseEnablePdfCreation(out _, out var problem));
        Assert.Equal(expected, $"{problem.Kind} {problem.Path}");
    }

    [Fact]
    public void V8ParsesPdfCreationAutoCreateAndShadowFieldsOnADataType()
    {
        var document = Items(
            """
            {
              "id": "model",
              "taskId": "Task_1",
              "EnablePdfCreation": true,
              "appLogic": {
                "classRef": "Altinn.App.Models.Model",
                "autoCreate": true,
                "shadowFields": { "saveToDataType": "shadow" }
              }
            }
            """
        );
        var parser = new V8ApplicationMetadataParser(document);
        Assert.True(parser.HasEnablePdfCreation(document.DataTypes[0]));
        Assert.True(parser.TryParse(document.DataTypes[0], out var dataType, out _));
        Assert.Equal(true, dataType.EnablePdfCreation);
        Assert.True(dataType.AutoCreate);
        Assert.Equal("shadow", dataType.SaveShadowFieldsTo);
    }

    [Theory]
    [InlineData("""{"id":"a","enablePdfCreation":null}""", "WrongType /dataTypes/0/enablePdfCreation")]
    [InlineData("""{"id":"a","enablePdfCreation":"false"}""", "WrongType /dataTypes/0/enablePdfCreation")]
    [InlineData(
        """{"id":"a","enablePdfCreation":true,"EnablePdfCreation":false}""",
        "Repeated /dataTypes/0/enablePdfCreation"
    )]
    [InlineData("""{"id":"a","appLogic":{"autoCreate":"yes"}}""", "WrongType /dataTypes/0/appLogic/autoCreate")]
    [InlineData("""{"id":"a","appLogic":{"shadowFields":[]}}""", "WrongType /dataTypes/0/appLogic/shadowFields")]
    [InlineData(
        """{"id":"a","appLogic":{"shadowFields":{"saveToDataType":7}}}""",
        "WrongType /dataTypes/0/appLogic/shadowFields/saveToDataType"
    )]
    public void InvalidPdfCreationOrAppLogicGivesAProblem(string item, string expected)
    {
        var document = Items(item);
        Assert.False(new V8ApplicationMetadataParser(document).TryParse(document.DataTypes[0], out _, out var problem));
        Assert.Equal(expected, $"{problem.Kind} {problem.Path}");
    }

    [Fact]
    public void V8ParsesEFormidlingConfiguration()
    {
        var document = Parse(
            """
            {
              "id": "ttd/myapp",
              "eFormidling": {
                "serviceId": "DPO",
                "dpfShipmentType": "altinn3",
                "receiver": "910075918",
                "sendAfterTaskId": "Task_1",
                "process": "urn:no:difi:profile:arkivmelding:administrasjon:ver1.0",
                "standard": "urn:no:difi:arkivmelding:xsd::arkivmelding",
                "typeVersion": "2.0",
                "type": "arkivmelding",
                "securityLevel": 3,
                "dataTypes": ["model", "attachment"],
                "extraField": "ignored"
              }
            }
            """
        );
        Assert.True(new V8ApplicationMetadataParser(document).TryParseEFormidling(out var config, out _));
        Assert.NotNull(config);
        Assert.False(config.IsEmpty);
        Assert.Equal("DPO", config.ServiceId);
        Assert.Equal("altinn3", config.DpfShipmentType);
        Assert.Equal("910075918", config.Receiver);
        Assert.Equal("Task_1", config.SendAfterTaskId);
        Assert.Equal("urn:no:difi:profile:arkivmelding:administrasjon:ver1.0", config.Process);
        Assert.Equal("urn:no:difi:arkivmelding:xsd::arkivmelding", config.Standard);
        Assert.Equal("2.0", config.TypeVersion);
        Assert.Equal("arkivmelding", config.Type);
        Assert.Equal("3", config.SecurityLevel);
        Assert.Equal(["model", "attachment"], config.DataTypes);
        Assert.Equal(["extraField"], config.UnknownProperties);
    }

    [Theory]
    [InlineData("""{"id":"ttd/myapp"}""", true, false)]
    [InlineData("""{"id":"ttd/myapp","eFormidling":null}""", true, false)]
    [InlineData("""{"id":"ttd/myapp","eFormidling":{}}""", false, true)]
    [InlineData("""{"id":"ttd/myapp","eFormidling":{"receiver":"  ","dataTypes":[]}}""", false, true)]
    [InlineData("""{"id":"ttd/myapp","eFormidling":{"securityLevel":"4"}}""", false, false)]
    public void V8ParsesAbsentNullEmptyAndStringSecurityLevelEFormidling(string text, bool isNull, bool isEmpty)
    {
        Assert.True(new V8ApplicationMetadataParser(Parse(text)).TryParseEFormidling(out var config, out _));
        Assert.Equal(isNull, config is null);
        if (config is not null)
        {
            Assert.Equal(isEmpty, config.IsEmpty);
        }
    }

    [Theory]
    [InlineData("""{"eFormidling":{"receiver":"A"},"eFormidling":{}}""", "Repeated /eFormidling")]
    [InlineData("""{"eFormidling":[]}""", "WrongType /eFormidling")]
    [InlineData("""{"eFormidling":{"receiver":123}}""", "WrongType /eFormidling/receiver")]
    [InlineData("""{"eFormidling":{"securityLevel":true}}""", "WrongType /eFormidling/securityLevel")]
    [InlineData("""{"eFormidling":{"securityLevel":"  "}}""", "WrongType /eFormidling/securityLevel")]
    [InlineData("""{"eFormidling":{"dataTypes":"model"}}""", "WrongType /eFormidling/dataTypes")]
    [InlineData("""{"eFormidling":{"dataTypes":["model", 42]}}""", "WrongType /eFormidling/dataTypes/1")]
    public void InvalidEFormidlingGivesAProblem(string text, string expected)
    {
        Assert.False(new V8ApplicationMetadataParser(Parse(text)).TryParseEFormidling(out _, out var problem));
        Assert.Equal(expected, $"{problem.Kind} {problem.Path}");
    }
}
