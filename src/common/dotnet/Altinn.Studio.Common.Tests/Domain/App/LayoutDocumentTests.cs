using System;
using System.Linq;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

using Assert = Xunit.Assert;

public sealed class LayoutDocumentTests
{
    private static FormsLayoutDocument Document(string text)
    {
        Assert.True(FormsLayoutDocument.TryParse(TextContent.From(text), out var document, out _));
        return document;
    }

    private static FormsLayoutDocument Page(params string[] components) =>
        Document("{\"data\":{\"layout\":[" + string.Join(",", components) + "]}}");

    [Fact]
    public void NullPropertiesBelongToTheComponentAndDocumentTheyWereReadFrom()
    {
        var page = Page("""{"type":"Summary2","id":"a","overrides":[{"hidden":null,"text":null}]}""");
        var properties = new V8LayoutParser(page).NullProperties(page.Components[0]);
        Assert.Equal([true, false], properties.Select(p => p.ShowsComponent));
        var edit = page.Edit();
        var writer = new V9LayoutWriter(edit);
        writer.ShowInOverride(properties[0]);
        writer.Remove(properties[1]);
        Assert.Equal(
            Page("""{"type":"Summary2","id":"a","overrides":[{"hidden":false}]}""").Content.Value,
            edit.ToContent().Value
        );
        Assert.Throws<ArgumentException>(() => new V9LayoutWriter(Page().Edit()).Remove(properties[1]));
    }

    [Fact]
    public void ADocumentGivesTheComponentsAsPlacesInTheOrderTheyAreWritten()
    {
        var document = Document(
            """
            {
              "$schema": "https://altinncdn.no/schemas/json/layout/layout.schema.v1.json",
              // a page with comments, which the app reads
              "data": {
                "layout": [
                  { "id": "title", "type": "Header" },
                  { "id": "name", "type": "Input", },
                ],
              },
            }
            """
        );

        Assert.Empty(document.Problems);
        Assert.Equal([0, 1], document.Components.Select(component => component.Index));
        Assert.Equal([6, 7], document.Components.Select(component => component.Range.Start.Line));
    }

    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{"data":null}""")]
    [InlineData("""{"data":{}}""")]
    [InlineData("""{"data":{"layout":null}}""")]
    [InlineData("""{"data":{"layout":[]}}""")]
    [InlineData("""{"Data":{"layout":[{"id":"a","type":"Input"}]}}""")]
    public void ADocumentWithoutComponentsHasNoneAndNoProblem(string text)
    {
        var document = Document(text);

        Assert.Empty(document.Components);
        Assert.Empty(document.Problems);
    }

    [Theory]
    [InlineData("""{"data":{},"data":{}}""", nameof(AppFileProblemKind.Repeated), "/data")]
    [InlineData("""{"data":[]}""", nameof(AppFileProblemKind.WrongType), "/data")]
    [InlineData("""{"data":{"layout":[],"layout":[]}}""", nameof(AppFileProblemKind.Repeated), "/data/layout")]
    [InlineData("""{"data":{"layout":{}}}""", nameof(AppFileProblemKind.WrongType), "/data/layout")]
    public void ComponentsThatCannotBeFoundAreAProblemOfTheDocument(string text, string kind, string path)
    {
        var document = Document(text);

        Assert.Empty(document.Components);
        var problem = Assert.Single(document.Problems);
        Assert.Equal((kind, path), (problem.Kind.ToString(), problem.Path));
    }

    [Fact]
    public void AFileThatIsNotAJsonObjectHasNoDocument()
    {
        Assert.False(FormsLayoutDocument.TryParse(TextContent.From("[]"), out _, out var notObject));
        Assert.IsType<AppFileError.NotAnObject>(notObject);
        Assert.False(FormsLayoutDocument.TryParse(TextContent.From("{"), out _, out var notJson));
        Assert.IsType<AppFileError.NotJson>(notJson);
    }

    [Fact]
    public void AComponentHasAnIdAndATypeAndAHeadingHasItsSize()
    {
        var document = Page(
            """{"id":"name","type":"Input","size":7}""",
            """{"id":"old","type":"Header","size":"L"}""",
            """{"id":"new","type":"Heading"}"""
        );
        var parser = new V8LayoutParser(document);

        Assert.True(parser.TryParse(document.Components[0], out var input, out _));
        Assert.True(parser.TryParse(document.Components[1], out var old, out _));
        Assert.True(parser.TryParse(document.Components[2], out var current, out _));

        // A size means something else on a component that is not a heading, and is not read there.
        Assert.Equal(("name", "Input"), (input.Id, input.Type));
        Assert.IsNotType<V8Header>(input);
        Assert.Equal(("old", "Header", "L"), Heading(old));
        Assert.Equal(("new", "Heading", null), Heading(current));

        static (string, string, string?) Heading(V8LayoutComponent component) =>
            component is V8Header heading
                ? (heading.Id, heading.Type, heading.Size)
                : throw new InvalidOperationException("Not a heading.");
    }

    [Theory]
    [InlineData("""7""", nameof(AppFileProblemKind.WrongType), "/data/layout/0")]
    [InlineData("""{"type":"Input"}""", nameof(AppFileProblemKind.Missing), "/data/layout/0/id")]
    [InlineData("""{"id":"","type":"Input"}""", nameof(AppFileProblemKind.Missing), "/data/layout/0/id")]
    [InlineData("""{"id":7,"type":"Input"}""", nameof(AppFileProblemKind.WrongType), "/data/layout/0/id")]
    [InlineData("""{"id":"a","id":"b","type":"Input"}""", nameof(AppFileProblemKind.Repeated), "/data/layout/0/id")]
    [InlineData("""{"id":"a"}""", nameof(AppFileProblemKind.Missing), "/data/layout/0/type")]
    [InlineData("""{"id":"a","Type":"Input"}""", nameof(AppFileProblemKind.Missing), "/data/layout/0/type")]
    [InlineData("""{"id":"a","type":"Header","size":2}""", nameof(AppFileProblemKind.WrongType), "/data/layout/0/size")]
    [InlineData("""{"id":"a","type":"Input","grid":7}""", nameof(AppFileProblemKind.WrongType), "/data/layout/0/grid")]
    [InlineData(
        """{"id":"a","type":"Input","grid":{},"grid":{}}""",
        nameof(AppFileProblemKind.Repeated),
        "/data/layout/0/grid"
    )]
    [InlineData(
        """{"id":"a","type":"Input","grid":{"xl":2,"xl":3}}""",
        nameof(AppFileProblemKind.Repeated),
        "/data/layout/0/grid/xl"
    )]
    [InlineData(
        """{"id":"a","type":"Input","grid":{"innerGrid":12}}""",
        nameof(AppFileProblemKind.WrongType),
        "/data/layout/0/grid/innerGrid"
    )]
    [InlineData(
        """{"id":"a","type":"Input","grid":{"labelGrid":{"xl":2,"xl":3}}}""",
        nameof(AppFileProblemKind.Repeated),
        "/data/layout/0/grid/labelGrid/xl"
    )]
    [InlineData(
        """{"id":"a","type":"Datepicker","timeStamp":"yes"}""",
        nameof(AppFileProblemKind.WrongType),
        "/data/layout/0/timeStamp"
    )]
    [InlineData(
        """{"id":"a","type":"Datepicker","timeStamp":true,"timeStamp":false}""",
        nameof(AppFileProblemKind.Repeated),
        "/data/layout/0/timeStamp"
    )]
    [InlineData(
        """{"id":"a","type":"NavigationButtons","showBackButton":"true"}""",
        nameof(AppFileProblemKind.WrongType),
        "/data/layout/0/showBackButton"
    )]
    [InlineData(
        """{"id":"a","type":"Input","saveWhileTyping":"400"}""",
        nameof(AppFileProblemKind.WrongType),
        "/data/layout/0/saveWhileTyping"
    )]
    [InlineData(
        """{"id":"a","type":"Address","saveWhileTyping":true,"saveWhileTyping":false}""",
        nameof(AppFileProblemKind.Repeated),
        "/data/layout/0/saveWhileTyping"
    )]
    [InlineData(
        """{"id":"a","type":"PersonLookup","dataModelBindings":[]}""",
        nameof(AppFileProblemKind.WrongType),
        "/data/layout/0/dataModelBindings"
    )]
    [InlineData(
        """{"id":"a","type":"OrganisationLookup","dataModelBindings":{"orgnr":"a","orgnr":"b"}}""",
        nameof(AppFileProblemKind.Repeated),
        "/data/layout/0/dataModelBindings/orgnr"
    )]
    [InlineData(
        """{"id":"a","type":"RepeatingGroup","textResourceBindings":{"add_button":"a","add_button":"b"}}""",
        nameof(AppFileProblemKind.Repeated),
        "/data/layout/0/textResourceBindings/add_button"
    )]
    [InlineData(
        """{"id":"a","type":"Datepicker","format":1}""",
        nameof(AppFileProblemKind.WrongType),
        "/data/layout/0/format"
    )]
    [InlineData(
        """{"id":"a","type":"Input","showValidations":"Schema"}""",
        nameof(AppFileProblemKind.WrongType),
        "/data/layout/0/showValidations"
    )]
    [InlineData(
        """{"id":"a","type":"Input","showValidations":["Schema",1]}""",
        nameof(AppFileProblemKind.WrongType),
        "/data/layout/0/showValidations/1"
    )]
    [InlineData(
        """{"id":"a","type":"RepeatingGroup","validateOnSaveRow":{}}""",
        nameof(AppFileProblemKind.WrongType),
        "/data/layout/0/validateOnSaveRow"
    )]
    [InlineData(
        """{"id":"a","type":"NavigationButtons","validateOnNext":["Schema"]}""",
        nameof(AppFileProblemKind.WrongType),
        "/data/layout/0/validateOnNext"
    )]
    [InlineData(
        """{"id":"a","type":"NavigationBar","validateOnBackward":{"show":"All"}}""",
        nameof(AppFileProblemKind.WrongType),
        "/data/layout/0/validateOnBackward/show"
    )]
    [InlineData(
        """{"id":"a","type":"CustomButton","actions":[{"id":"nextPage"},7]}""",
        nameof(AppFileProblemKind.WrongType),
        "/data/layout/0/actions/1"
    )]
    [InlineData(
        """{"id":"a","type":"CustomButton","actions":[{"validation":{"show":["All"],"show":[]}}]}""",
        nameof(AppFileProblemKind.Repeated),
        "/data/layout/0/actions/0/validation/show"
    )]
    [InlineData(
        """{"id":"a","type":"Dropdown","optionsId":7}""",
        nameof(AppFileProblemKind.WrongType),
        "/data/layout/0/optionsId"
    )]
    [InlineData(
        """{"id":"a","type":"Checkboxes","options":{}}""",
        nameof(AppFileProblemKind.WrongType),
        "/data/layout/0/options"
    )]
    [InlineData(
        """{"id":"a","type":"RadioButtons","source":"group"}""",
        nameof(AppFileProblemKind.WrongType),
        "/data/layout/0/source"
    )]
    [InlineData(
        """{"id":"a","type":"MultipleSelect","secure":"true"}""",
        nameof(AppFileProblemKind.WrongType),
        "/data/layout/0/secure"
    )]
    [InlineData(
        """{"id":"a","type":"Group","children":"b"}""",
        nameof(AppFileProblemKind.WrongType),
        "/data/layout/0/children"
    )]
    [InlineData(
        """{"id":"a","type":"Tabs","tabs":[{"children":[1]}]}""",
        nameof(AppFileProblemKind.WrongType),
        "/data/layout/0/tabs/0/children/0"
    )]
    [InlineData(
        """{"id":"a","type":"Grid","rows":[{"cells":[{"component":2}]}]}""",
        nameof(AppFileProblemKind.WrongType),
        "/data/layout/0/rows/0/cells/0/component"
    )]
    [InlineData(
        """{"id":"a","type":"Input","hidden":true,"hidden":false}""",
        nameof(AppFileProblemKind.Repeated),
        "/data/layout/0/hidden"
    )]
    [InlineData(
        """{"id":"a","type":"Summary2","overrides":[7]}""",
        nameof(AppFileProblemKind.WrongType),
        "/data/layout/0/overrides/0"
    )]
    [InlineData("""{"id":"a","type":"Button","mode":7}""", nameof(AppFileProblemKind.WrongType), "/data/layout/0/mode")]
    [InlineData(
        """{"id":"a","type":"Dropdown","mapping":{"A":"a","A":"b"}}""",
        nameof(AppFileProblemKind.Repeated),
        "/data/layout/0/mapping/A"
    )]
    [InlineData(
        """{"id":"a","type":"List","bindingToShowInSummary":["x"]}""",
        nameof(AppFileProblemKind.WrongType),
        "/data/layout/0/bindingToShowInSummary"
    )]
    [InlineData(
        """{"id":"a","type":"Panel","required":true,"required":true}""",
        nameof(AppFileProblemKind.Repeated),
        "/data/layout/0/required"
    )]
    [InlineData(
        """{"id":"a","type":"Input","labelSettings":true}""",
        nameof(AppFileProblemKind.WrongType),
        "/data/layout/0/labelSettings"
    )]
    [InlineData(
        """{"id":"a","type":"Dropdown","labelSettings":{"optionalIndicator":"yes"}}""",
        nameof(AppFileProblemKind.WrongType),
        "/data/layout/0/labelSettings/optionalIndicator"
    )]
    public void AComponentThatCannotBeReadIsAProblemAndDoesNotKeepTheOthersFromBeingParsed(
        string component,
        string kind,
        string path
    )
    {
        var document = Page(component, """{"id":"next","type":"Input"}""");
        var parser = new V8LayoutParser(document);

        Assert.False(parser.TryParse(document.Components[0], out _, out var problem));
        Assert.Equal((kind, path), (problem.Kind.ToString(), problem.Path));
        Assert.True(parser.TryParse(document.Components[1], out _, out _));
    }

    [Theory]
    [InlineData("""{"id":"a","type":"Input"}""", null)]
    [InlineData("""{"id":"a","type":"Input","grid":null}""", null)]
    [InlineData("""{"id":"a","type":"Input","grid":{"xs":12,"lg":6}}""", false)]
    [InlineData("""{"id":"a","type":"Input","grid":{"XL":6,"innerGrid":null}}""", false)]
    [InlineData("""{"id":"a","type":"Input","grid":{"xl":6}}""", true)]
    [InlineData("""{"id":"a","type":"Header","grid":{"innerGrid":{"xl":"auto"}}}""", true)]
    [InlineData("""{"id":"a","type":"Datepicker","grid":{"labelGrid":{"xl":4}}}""", true)]
    [InlineData("""{"id":"a","type":"Custom","grid":{"validationGrid":{"xl":4}}}""", true)]
    public void EveryComponentHasItsGridAndWhetherItHasAWidthForTheWidestScreens(string component, bool? hasXl)
    {
        var document = Page(component);
        var parser = new V8LayoutParser(document);

        Assert.True(parser.TryParse(document.Components[0], out var read, out _));

        Assert.Equal(hasXl, read.Grid?.HasXl);
    }

    [Fact]
    public void AV8WriterRemovesTheWidthForTheWidestScreensFromAGridAndTheGridsInsideIt()
    {
        var document = Document(
            """
            {
              "data": {
                "layout": [
                  {
                    "id": "a",
                    "type": "Input",
                    "grid": {
                      "xs": 12,
                      "xl": 6,
                      "innerGrid": { "md": 6, "xl": 4 },
                      "labelGrid": { "xl": 3 },
                      "validationGrid": { "xs": 12, "xl": 10 }
                    }
                  },
                  { "id": "b", "type": "Input", "grid": { "xl": 8, "Xl": 2 }, "xl": 1 }
                ]
              }
            }
            """
        );
        var edit = document.Edit();
        var writer = new V8LayoutWriter(edit);

        writer.RemoveGridXl(document.Components[0]);
        writer.RemoveGridXl(document.Components[1]);

        Assert.Equal(
            """
            {
              "data": {
                "layout": [
                  {
                    "id": "a",
                    "type": "Input",
                    "grid": {
                      "xs": 12,
                      "innerGrid": { "md": 6 },
                      "labelGrid": { },
                      "validationGrid": { "xs": 12 }
                    }
                  },
                  { "id": "b", "type": "Input", "grid": { "Xl": 2 }, "xl": 1 }
                ]
              }
            }
            """,
            edit.ToContent().Value
        );
    }

    [Fact]
    public void AV8WriterDoesNotChooseBetweenTwoOfTheSameAndWritesOnlyIntoItsOwnDocument()
    {
        var document = Page("""{"id":"a","type":"Input","grid":{"xl":1,"xl":2}}""");
        var writer = new V8LayoutWriter(document.Edit());
        var other = Page("""{"id":"a","type":"Input","grid":{"xl":1}}""");

        Assert.Throws<InvalidOperationException>(() => writer.RemoveGridXl(document.Components[0]));
        Assert.Throws<ArgumentException>(() => writer.RemoveGridXl(other.Components[0]));
    }

    [Fact]
    public void ADatepickerHasWhetherItStoresTheTimeAndItsFormat()
    {
        var document = Page(
            """{"id":"plain","type":"Datepicker"}""",
            """{"id":"set","type":"Datepicker","timeStamp":false,"format":"DD.MM.YYYY"}""",
            """{"id":"name","type":"Input","timeStamp":"no","format":7}"""
        );
        var parser = new V8LayoutParser(document);

        Assert.True(parser.TryParse(document.Components[0], out var plain, out _));
        Assert.True(parser.TryParse(document.Components[1], out var set, out _));
        Assert.True(parser.TryParse(document.Components[2], out var input, out _));

        Assert.Equal(("plain", "Datepicker", null, null), Datepicker(plain));
        Assert.Equal(("set", "Datepicker", false, "DD.MM.YYYY"), Datepicker(set));
        Assert.IsNotType<V8Datepicker>(input);

        static (string, string, bool?, string?) Datepicker(V8LayoutComponent component) =>
            component is V8Datepicker datepicker
                ? (datepicker.Id, datepicker.Type, datepicker.TimeStamp, datepicker.Format)
                : throw new InvalidOperationException("Not a date picker.");
    }

    [Fact]
    public void AWriterGivesADatepickerWhetherItStoresTheTimeAndItsFormat()
    {
        var document = Page(
            """{"id":"a","type":"Datepicker","format":"DD.MM.YYYY"}""",
            """{"id":"b","type":"Datepicker","timeStamp":false}"""
        );
        var edit = document.Edit();
        var writer = new V9LayoutWriter(edit);

        writer.SetTimeStamp(document.Components[0], true);
        writer.SetFormat(document.Components[0], "dd.MM.yyyy");
        writer.SetTimeStamp(document.Components[1], true);

        Assert.Equal(
            """{"data":{"layout":[{"id":"a","type":"Datepicker","format":"dd.MM.yyyy","timeStamp":true},{"id":"b","type":"Datepicker","timeStamp":true}]}}""",
            edit.ToContent().Value
        );
    }

    [Fact]
    public void NavigationButtonsHaveWhetherTheyShowTheBackButton()
    {
        var document = Page(
            """{"id":"a","type":"NavigationButtons"}""",
            """{"id":"b","type":"NavigationButtons","showBackButton":true}""",
            """{"id":"c","type":"NavigationButtons","showBackButton":false}""",
            """{"id":"d","type":"Input","showBackButton":"yes"}"""
        );
        var parser = new V8LayoutParser(document);

        var read = document.Components.Select(component =>
            parser.TryParse(component, out var value, out _) ? value : throw new InvalidOperationException()
        );

        Assert.Equal(
            [null, true, false],
            read.Take(3).Select(component => Assert.IsType<V8NavigationButtons>(component).ShowBackButton)
        );
        Assert.IsNotType<V8NavigationButtons>(read.Last());
    }

    [Fact]
    public void AWriterMakesNavigationButtonsShowTheBackButtonAsV9DoesWhenNothingIsWritten()
    {
        var document = Page(
            """{"id":"a","type":"NavigationButtons","showBackButton":true,"showPrevious":1}""",
            """{"id":"b","type":"NavigationButtons"}"""
        );
        var edit = document.Edit();
        var writer = new V9LayoutWriter(edit);

        writer.ShowBackButton(document.Components[0]);
        writer.ShowBackButton(document.Components[1]);

        Assert.Equal(
            """{"data":{"layout":[{"id":"a","type":"NavigationButtons","showPrevious":1},{"id":"b","type":"NavigationButtons"}]}}""",
            edit.ToContent().Value
        );
    }

    [Theory]
    [InlineData("""{"id":"a","type":"Input"}""", null)]
    [InlineData("""{"id":"a","type":"TextArea","saveWhileTyping":true}""", true)]
    [InlineData("""{"id":"a","type":"Address","saveWhileTyping":false}""", false)]
    [InlineData("""{"id":"a","type":"Input","saveWhileTyping":4000}""", null)]
    [InlineData("""{"id":"a","type":"Input","saveWhileTyping":null}""", null)]
    public void AComponentAPersonTypesIntoHasWhetherItSavesWhileTyping(string component, bool? saveWhileTyping)
    {
        var document = Page(component);
        var parser = new V8LayoutParser(document);

        Assert.True(parser.TryParse(document.Components[0], out var read, out _));

        Assert.Equal(saveWhileTyping, Assert.IsType<V8TypingComponent>(read).SaveWhileTyping);
    }

    [Fact]
    public void WhetherAComponentSavesWhileTypingIsReadOnlyForComponentsAPersonTypesInto()
    {
        var document = Page("""{"id":"a","type":"Dropdown","saveWhileTyping":"no"}""");
        var parser = new V8LayoutParser(document);

        Assert.True(parser.TryParse(document.Components[0], out var read, out _));

        Assert.IsNotType<V8TypingComponent>(read);
    }

    [Fact]
    public void WritersGiveAComponentHowLongItWaitsBeforeSavingOrRemoveWhatOnlyV8Reads()
    {
        var document = Page(
            """{"id":"a","type":"Input","saveWhileTyping":true}""",
            """{"id":"b","type":"Input","saveWhileTyping":false}""",
            """{"id":"c","type":"Input"}"""
        );
        var edit = document.Edit();

        new V8LayoutWriter(edit).RemoveSaveWhileTyping(document.Components[0]);
        new V9LayoutWriter(edit).SetSaveWhileTyping(document.Components[1], 4000);
        new V8LayoutWriter(edit).RemoveSaveWhileTyping(document.Components[2]);

        Assert.Equal(
            """{"data":{"layout":[{"id":"a","type":"Input"},{"id":"b","type":"Input","saveWhileTyping":4000},{"id":"c","type":"Input"}]}}""",
            edit.ToContent().Value
        );
    }

    [Fact]
    public void LookupsHaveTheNamesOfTheirDataModelBindingsARepeatingGroupThoseOfItsTextsAndASubformItsLayoutSet()
    {
        var document = Page(
            """{"id":"old","type":"OrganisationLookup","dataModelBindings":{"organisation_lookup_orgnr":"a","Name":"b"}}""",
            """{"id":"new","type":"OrganizationLookup"}""",
            """{"id":"person","type":"PersonLookup","dataModelBindings":{"person_lookup_ssn":"a"}}""",
            """{"id":"group","type":"RepeatingGroup","textResourceBindings":{"add_button":"a","title":"b"}}""",
            """{"id":"list","type":"Input","dataModelBindings":{"a":"a","a":"b"},"textResourceBindings":7}""",
            """{"id":"items","type":"Subform","layoutSet":"item"}"""
        );
        var parser = new V8LayoutParser(document);

        var read = document
            .Components.Select(component =>
                parser.TryParse(component, out var value, out _) ? value : throw new InvalidOperationException()
            )
            .ToArray();

        Assert.Equal(
            ["organisation_lookup_orgnr", "Name"],
            Assert.IsType<V8OrganisationLookup>(read[0]).DataModelBindingNames
        );
        Assert.Empty(Assert.IsType<V8OrganisationLookup>(read[1]).DataModelBindingNames);
        Assert.Equal(["person_lookup_ssn"], Assert.IsType<V8PersonLookup>(read[2]).DataModelBindingNames);
        Assert.Equal(["add_button", "title"], Assert.IsType<V8RepeatingGroup>(read[3]).TextResourceBindingNames);
        Assert.Equal(typeof(V8TypingComponent), read[4].GetType());
        Assert.Equal("item", Assert.IsType<V8Subform>(read[5]).LayoutSet);
    }

    [Fact]
    public void AWriterGivesABindingTheNameV9KnowsItByAndLeavesItsValueAsWritten()
    {
        var document = Page(
            """{"id":"org","type":"OrganisationLookup","dataModelBindings":{ "organisation_lookup_orgnr" : "Org.Nr" }}""",
            """{"id":"group","type":"RepeatingGroup","textResourceBindings":{"add_button":"add","addButton":"x"}}"""
        );
        var edit = document.Edit();
        var writer = new V9LayoutWriter(edit);

        writer.RenameDataModelBinding(document.Components[0], "organisation_lookup_orgnr", "orgnr");

        Assert.Equal(
            """{"data":{"layout":[{"id":"org","type":"OrganisationLookup","dataModelBindings":{ "orgnr" : "Org.Nr" }},{"id":"group","type":"RepeatingGroup","textResourceBindings":{"add_button":"add","addButton":"x"}}]}}""",
            edit.ToContent().Value
        );
        Assert.Throws<InvalidOperationException>(() =>
            writer.RenameTextResourceBinding(document.Components[1], "add_button", "addButton")
        );
        Assert.Throws<InvalidOperationException>(() =>
            writer.RenameTextResourceBinding(document.Components[1], "save_button", "saveButton")
        );
        Assert.Throws<InvalidOperationException>(() => writer.RenameDataModelBinding(document.Components[1], "a", "b"));
    }

    [Fact]
    public void ComponentsHaveTheValidationsTheyShowWhereTheAppFrontendReadsThem()
    {
        var document = Page(
            """{"id":"input","type":"Input","showValidations":["Schema","Required"],"validateOnSaveRow":7}""",
            """{"id":"group","type":"RepeatingGroup","validateOnSaveRow":["All"]}""",
            """{"id":"buttons","type":"NavigationButtons","validateOnNext":{"page":"current","show":["Schema"]},"validateOnPrevious":{"page":"all"}}""",
            """{"id":"bar","type":"NavigationBar","validateOnForward":{"show":[]},"validateOnBackward":null}""",
            """{"id":"custom","type":"CustomButton","actions":[{"id":"nextPage","validation":{"show":["Component"]}},{"id":"x"}]}""",
            """{"id":"plain","type":"Input"}"""
        );
        var parser = new V8LayoutParser(document);

        var read = document
            .Components.Select(component =>
                parser.TryParse(component, out var value, out _) ? value : throw new InvalidOperationException()
            )
            .ToArray();

        Assert.Equal(["Schema", "Required"], read[0].ShowValidations?.Types);
        Assert.Equal(["All"], Assert.IsType<V8RepeatingGroup>(read[1]).ValidateOnSaveRow?.Types);
        var buttons = Assert.IsType<V8NavigationButtons>(read[2]);
        Assert.Equal(["Schema"], buttons.ValidateOnNext?.Types);
        Assert.Null(buttons.ValidateOnPrevious);
        var bar = Assert.IsType<V8NavigationBar>(read[3]);
        Assert.Equal(0, bar.ValidateOnForward?.Types.Count);
        Assert.Null(bar.ValidateOnBackward);
        var custom = Assert.IsType<V8CustomButton>(read[4]);
        Assert.Equal(
            ["Component"],
            Assert.Single(custom.Actions.Select(action => action.Validation).OfType<V8ShownValidations>()).Types
        );
        Assert.Null(read[5].ShowValidations);
    }

    [Theory]
    [InlineData("""{"data":{"layout":[]}}""", null)]
    [InlineData("""{"data":{"layout":[],"validationOnNavigation":{"page":"current"}}}""", null)]
    [InlineData("""{"data":{"layout":[],"validationOnNavigation":{"show":["Schema"]}}}""", "Schema")]
    [InlineData("""{"data":[]}""", null)]
    public void APageHasTheValidationsShownWhenAPersonLeavesIt(string text, string? shown)
    {
        var parser = new V8LayoutParser(Document(text));

        Assert.True(parser.TryParsePage(out var page, out _));

        Assert.Equal(shown, page.ValidationOnNavigation?.Types.Single());
    }

    [Fact]
    public void APageThatCannotBeReadIsAProblem()
    {
        var parser = new V8LayoutParser(Document("""{"data":{"validationOnNavigation":{"show":[2]}}}"""));

        Assert.False(parser.TryParsePage(out _, out var problem));

        Assert.Equal(
            (nameof(AppFileProblemKind.WrongType), "/data/validationOnNavigation/show/0"),
            (problem.Kind.ToString(), problem.Path)
        );
    }

    [Fact]
    public void AWriterSaysWhichValidationsAPlaceShows()
    {
        var document = Document(
            """
            {
              "data": {
                "validationOnNavigation": { "show": [ "Schema" ] },
                "layout": [
                  {
                    "id": "a",
                    "type": "Input",
                    "showValidations": [
                      "Schema",
                      "Required"
                    ]
                  }
                ]
              }
            }
            """
        );
        var parser = new V8LayoutParser(document);
        Assert.True(parser.TryParsePage(out var page, out _));
        Assert.True(parser.TryParse(document.Components[0], out var input, out _));
        var edit = document.Edit();
        var writer = new V9LayoutWriter(edit);

        writer.SetShownValidations(page.ValidationOnNavigation!, ["Schema", "Invalid"]);
        writer.SetShownValidations(input.ShowValidations!, ["Schema", "Invalid", "Required"]);

        Assert.Equal(
            """
            {
              "data": {
                "validationOnNavigation": { "show": ["Schema", "Invalid"] },
                "layout": [
                  {
                    "id": "a",
                    "type": "Input",
                    "showValidations": ["Schema", "Invalid", "Required"]
                  }
                ]
              }
            }
            """,
            edit.ToContent().Value
        );
        var other = Page("""{"id":"a","type":"Input","showValidations":[]}""");
        Assert.True(new V8LayoutParser(other).TryParse(other.Components[0], out var elsewhere, out _));
        Assert.Throws<ArgumentException>(() => writer.SetShownValidations(elsewhere.ShowValidations!, []));
    }

    [Theory]
    [InlineData("""{"id":"a","type":"Dropdown"}""", "", null)]
    [InlineData("""{"id":"a","type":"Dropdown","optionsId":"list","options":null}""", "OptionsId", "OptionsId")]
    [InlineData("""{"id":"a","type":"Dropdown","optionsId":"","options":[]}""", "OptionsId Options", "Options")]
    [InlineData("""{"id":"a","type":"Likert","optionsId":"","secure":true}""", "OptionsId", "OptionsId")]
    [InlineData(
        """{"id":"a","type":"Checkboxes","source":{},"optionsId":"list","options":[{}]}""",
        "Source OptionsId Options",
        "Source"
    )]
    [InlineData(
        """{"id":"a","type":"FileUploadWithTag","options":[],"optionsId":"tags"}""",
        "OptionsId Options",
        "OptionsId"
    )]
    public void AComponentWithOptionsHasTheSourcesThatAreWrittenAndTheOneTheAppFrontendUses(
        string component,
        string sources,
        string? used
    )
    {
        var document = Page(component);
        var parser = new V8LayoutParser(document);

        Assert.True(parser.TryParse(document.Components[0], out var read, out _));

        var options = Assert.IsType<V8OptionsComponent>(read);
        Assert.Equal(sources, string.Join(" ", options.Sources));
        Assert.Equal(used, options.UsedSource?.ToString());
    }

    [Fact]
    public void AComponentWithOptionsHasWhatEachSourceHolds()
    {
        var document = Page(
            """{"id":"a","type":"RadioButtons","source":{"group":"g"},"optionsId":"list","options":[{},{}],"secure":false}""",
            """{"id":"b","type":"Input","source":7,"optionsId":7}"""
        );
        var parser = new V8LayoutParser(document);

        Assert.True(parser.TryParse(document.Components[0], out var read, out _));
        Assert.True(parser.TryParse(document.Components[1], out var input, out _));

        var options = Assert.IsType<V8OptionsComponent>(read);
        Assert.Equal(
            (true, "list", 2, false),
            (options.HasSource, options.OptionsId, options.OptionCount, options.Secure)
        );
        Assert.IsNotType<V8OptionsComponent>(input);
    }

    [Fact]
    public void AWriterLeavesAComponentOneSourceOfOptions()
    {
        var document = Page(
            """{"id":"a","type":"Checkboxes","source":{"group":"g"},"optionsId":"list","options":[],"secure":true}""",
            """{"id":"b","type":"Dropdown","optionsId":"list","options":[],"secure":true}""",
            """{"id":"c","type":"Dropdown","optionsId":"","options":[],"secure":false}"""
        );
        var edit = document.Edit();
        var writer = new V9LayoutWriter(edit);

        writer.SetOptionSource(document.Components[0], ComponentOptionSource.Source);
        writer.SetOptionSource(document.Components[1], ComponentOptionSource.OptionsId);
        writer.SetOptionSource(document.Components[2], ComponentOptionSource.Options);

        Assert.Equal(
            """{"data":{"layout":[{"id":"a","type":"Checkboxes","source":{"group":"g"}},{"id":"b","type":"Dropdown","optionsId":"list","secure":true},{"id":"c","type":"Dropdown","options":[]}]}}""",
            edit.ToContent().Value
        );
    }

    [Theory]
    [InlineData("""{"id":"a","type":"Group","children":["b","1:c","x:d",":e"]}""", "b c x:d e")]
    [InlineData("""{"id":"a","type":"Accordion","children":["b"]}""", "b")]
    [InlineData("""{"id":"a","type":"Tabs","tabs":[{"children":["b"]},{"children":["c"]}]}""", "b c")]
    [InlineData("""{"id":"a","type":"Cards","cards":[{"children":["b","c"]}]}""", "b c")]
    [InlineData(
        """{"id":"a","type":"Grid","rows":[{"cells":[{"component":"b"},null,{"text":"t"}]},{"cells":[{"component":"c"}]}]}""",
        "b c"
    )]
    [InlineData("""{"id":"a","type":"Input","children":["b"],"children":7}""", "")]
    public void AComponentThatHoldsOthersHasTheirIds(string component, string children)
    {
        var document = Page(component);
        var parser = new V8LayoutParser(document);

        Assert.True(parser.TryParse(document.Components[0], out var read, out _));

        Assert.Equal(children, string.Join(" ", read.Children));
    }

    [Theory]
    [InlineData("""{"id":"a","type":"Input"}""", false)]
    [InlineData("""{"id":"a","type":"Input","hidden":false}""", false)]
    [InlineData("""{"id":"a","type":"Input","hidden":null}""", false)]
    [InlineData("""{"id":"a","type":"Input","hidden":true}""", true)]
    [InlineData("""{"id":"a","type":"Input","hidden":["equals",1,1]}""", true)]
    public void AComponentSaysWhetherItCanBeHidden(string component, bool canBeHidden)
    {
        var document = Page(component);
        var parser = new V8LayoutParser(document);

        Assert.True(parser.TryParse(document.Components[0], out var read, out _));

        Assert.Equal(canBeHidden, read.CanBeHidden);
    }

    [Theory]
    [InlineData("""{"id":"a","type":"Input"}""", null)]
    [InlineData("""{"id":"a","type":"Input","hidden":null}""", null)]
    [InlineData("""{"id":"a","type":"Input","hidden":false}""", """["not", false]""")]
    [InlineData(
        """{"id":"a","type":"Input","hidden":["or",["equals",["dataModel","a.b"],"ja"],["notEquals",1.5,null],true]}""",
        """["not", ["or", ["equals", ["dataModel", "a.b"], "ja"], ["notEquals", 1.5, null], true]]"""
    )]
    public void AComponentHasWhenItIsHiddenAsAnExpressionThatAWriterWrites(string component, string? written)
    {
        var document = Page(component);
        var edit = document.Edit();

        Assert.True(new V8LayoutParser(document).TryParse(document.Components[0], out var read, out _));
        if (read.Hidden is { } hidden)
            new V9LayoutWriter(edit).SetHidden(
                document.Components[0],
                new FormsExpression.FunctionCall("not", [hidden])
            );

        Assert.Equal(
            written is null ? null : """{"data":{"layout":[{"id":"a","type":"Input","hidden":""" + written + "}]}}",
            read.Hidden is null ? null : edit.ToContent().Value
        );
    }

    [Fact]
    public void AWriterSaysWhenAComponentIsHiddenWhereNothingSaidIt()
    {
        var document = Page("""{"id":"a","type":"Input"}""");
        var edit = document.Edit();

        new V9LayoutWriter(edit).SetHidden(
            document.Components[0],
            new FormsExpression.FunctionCall(
                "equals",
                [new FormsExpression.Text("x\"y"), new FormsExpression.Number(0.1), FormsExpression.Null.Value]
            )
        );

        Assert.Equal(
            """{"data":{"layout":[{"id":"a","type":"Input","hidden":["equals", "x\"y", 0.1, null]}]}}""",
            edit.ToContent().Value
        );
    }

    [Theory]
    [InlineData("""{"id":"a","type":"Input","hidden":"yes"}""")]
    [InlineData("""{"id":"a","type":"Input","hidden":7}""")]
    [InlineData("""{"id":"a","type":"Input","hidden":[1,2]}""")]
    [InlineData("""{"id":"a","type":"Input","hidden":["and",{"a":1}]}""")]
    [InlineData("""{"id":"a","type":"Input","hidden":[]}""")]
    public void HiddenThatIsNeitherTrueOrFalseNorAnExpressionIsAProblem(string component)
    {
        var document = Page(component);

        Assert.False(new V8LayoutParser(document).TryParse(document.Components[0], out _, out var problem));
        Assert.Equal("WrongType /data/layout/0/hidden", $"{problem.Kind} {problem.Path}");
    }

    [Theory]
    [InlineData("""{"id":"a","type":"Input"}""", null)]
    [InlineData("""{"id":"a","type":"Input","dataModelBindings":{"address":"a.b"}}""", null)]
    [InlineData("""{"id":"a","type":"Input","dataModelBindings":{"simpleBinding":"a.b"}}""", "a.b ")]
    [InlineData(
        """{"id":"a","type":"Input","dataModelBindings":{"simpleBinding":{"field":"a.b","dataType":"other"}}}""",
        "a.b other"
    )]
    [InlineData("""{"id":"a","type":"Input","dataModelBindings":{"simpleBinding":{"field":"a.b"}}}""", "a.b ")]
    public void AComponentHasTheFieldItBindsItsValueTo(string component, string? binding)
    {
        var document = Page(component);

        Assert.True(new V8LayoutParser(document).TryParse(document.Components[0], out var read, out _));
        Assert.Equal(binding, read.SimpleBinding is { } bound ? bound.Field + " " + bound.DataType : null);
    }

    [Theory]
    [InlineData(
        """{"id":"a","type":"Input","dataModelBindings":{"simpleBinding":7}}""",
        "WrongType /data/layout/0/dataModelBindings/simpleBinding"
    )]
    [InlineData(
        """{"id":"a","type":"Input","dataModelBindings":{"simpleBinding":{}}}""",
        "Missing /data/layout/0/dataModelBindings/simpleBinding/field"
    )]
    [InlineData(
        """{"id":"a","type":"Input","dataModelBindings":{"simpleBinding":{"field":"a","dataType":1}}}""",
        "WrongType /data/layout/0/dataModelBindings/simpleBinding/dataType"
    )]
    [InlineData("""{"id":"a","type":"Input","dataModelBindings":[]}""", "WrongType /data/layout/0/dataModelBindings")]
    public void ABindingThatCannotBeReadIsAProblem(string component, string expected)
    {
        var document = Page(component);

        Assert.False(new V8LayoutParser(document).TryParse(document.Components[0], out _, out var problem));
        Assert.Equal(expected, $"{problem.Kind} {problem.Path}");
    }

    [Fact]
    public void AComponentWithOptionsHasTheValuesOfTheOptionsListedOnIt()
    {
        var document = Page(
            """{"id":"a","type":"RadioButtons","options":[{"value":"yes","label":"Yes"},{"value":1},{"label":"none"},{"value":"no","value":"nei"}]}""",
            """{"id":"b","type":"Dropdown","options":["yes"]}"""
        );
        var parser = new V8LayoutParser(document);

        Assert.True(parser.TryParse(document.Components[0], out var read, out _));
        Assert.False(parser.TryParse(document.Components[1], out _, out var problem));

        var options = Assert.IsType<V8OptionsComponent>(read).Options;
        Assert.Equal(["yes", null, null, null], options?.Select(option => option.Value) ?? []);
        Assert.Equal("WrongType /data/layout/1/options/0", $"{problem.Kind} {problem.Path}");
    }

    [Theory]
    [InlineData("""{"data":{"layout":[]}}""", false)]
    [InlineData("""{"data":{"hidden":["equals",1,1],"layout":[]}}""", true)]
    public void APageSaysWhetherItCanBeHidden(string text, bool canBeHidden)
    {
        Assert.True(new V8LayoutParser(Document(text)).TryParsePage(out var page, out _));

        Assert.Equal(canBeHidden, page.CanBeHidden);
    }

    [Theory]
    [InlineData("""{"id":"g","type":"Group"}""", false, "", false)]
    [InlineData("""{"id":"g","type":"Group","maxCount":1,"dataModelBindings":{"group":"a"}}""", false, "", true)]
    [InlineData("""{"id":"g","type":"Group","maxCount":0}""", true, "", false)]
    [InlineData(
        """{"id":"g","type":"Group","maxCount":5,"textResourceBindings":{"add_button":"a"}}""",
        true,
        "add_button",
        false
    )]
    [InlineData("""{"id":"g","type":"Group","maxCount":"5"}""", false, "", false)]
    public void AGroupHasWhetherItRepeatsAndWhatOnlyARepeatingGroupHas(
        string component,
        bool repeats,
        string texts,
        bool bindings
    )
    {
        var document = Page(component);
        var parser = new V8LayoutParser(document);

        Assert.True(parser.TryParse(document.Components[0], out var read, out _));

        var group = Assert.IsType<V8Group>(read);
        Assert.Equal(
            (repeats, texts, bindings),
            (group.Repeats, string.Join(" ", group.TextResourceBindingNames), group.HasDataModelBindings)
        );
    }

    [Fact]
    public void ASummaryHasWhetherAnOverrideSaysItIsCompactAndAComponentWithOptionsWhetherItHasAutocomplete()
    {
        var document = Page(
            """{"id":"s","type":"Summary2","isCompact":true,"overrides":[{"componentId":"a"},{"componentId":"b","isCompact":false}]}""",
            """{"id":"t","type":"Summary2","isCompact":true,"overrides":[{"componentId":"a"}]}""",
            """{"id":"d","type":"Dropdown","optionsId":"x","autocomplete":"country"}""",
            """{"id":"r","type":"RadioButtons","optionsId":"x"}"""
        );
        var parser = new V8LayoutParser(document);

        var read = document
            .Components.Select(component =>
                parser.TryParse(component, out var value, out _) ? value : throw new InvalidOperationException()
            )
            .ToArray();

        Assert.True(Assert.IsType<V8Summary2>(read[0]).OverridesSayCompact);
        Assert.False(Assert.IsType<V8Summary2>(read[1]).OverridesSayCompact);
        Assert.True(Assert.IsType<V8OptionsComponent>(read[2]).HasAutocomplete);
        Assert.False(Assert.IsType<V8OptionsComponent>(read[3]).HasAutocomplete);
    }

    [Theory]
    [InlineData("""{"id":"a","type":"Input","labelSettings":{"optionalIndicator":true}}""", "True")]
    [InlineData(
        """{"id":"a","type":"RepeatingGroup","children":[],"labelSettings":{"optionalIndicator":false}}""",
        "False"
    )]
    [InlineData("""{"id":"a","type":"Input","labelSettings":{}}""", "")]
    [InlineData("""{"id":"a","type":"Input"}""", "")]
    [InlineData("""{"id":"a","type":"Paragraph","labelSettings":{"optionalIndicator":true}}""", "")]
    [InlineData("""{"id":"a","type":"Paragraph","labelSettings":7}""", "")]
    public void AComponentWithALabelSaysWhetherItShowsThatItIsOptional(string component, string indicator)
    {
        var document = Page(component);
        var parser = new V8LayoutParser(document);

        Assert.True(parser.TryParse(document.Components[0], out var read, out _));

        Assert.Equal(indicator, read.OptionalIndicator?.ToString() ?? "");
    }

    [Theory]
    [InlineData("""{"id":"a","type":"Input","required":true,"readOnly":true}""", "none")]
    [InlineData("""{"id":"a","type":"Paragraph"}""", " False ")]
    [InlineData("""{"id":"a","type":"Paragraph","required":true}""", "True False ")]
    [InlineData("""{"id":"a","type":"Paragraph","required":null}""", "Other False ")]
    [InlineData("""{"id":"a","type":"Group","required":["equals",1,1]}""", "Expression False ")]
    [InlineData("""{"id":"a","type":"List","required":true,"readOnly":null}""", " True ")]
    [InlineData("""{"id":"a","type":"Subform","required":false,"readOnly":false}""", "False True ")]
    [InlineData("""{"id":"a","type":"FileUpload","required":false}""", "False False minNumberOfAttachments=0")]
    [InlineData("""{"id":"a","type":"FileUpload","minNumberOfAttachments":2}""", " False minNumberOfAttachments=2")]
    [InlineData("""{"id":"a","type":"FileUpload","minNumberOfAttachments":["x"]}""", " False minNumberOfAttachments=")]
    [InlineData("""{"id":"a","type":"RepeatingGroup","children":[],"minCount":1.5}""", " False minCount=")]
    public void AComponentSaysWhatV9DoesNotTakeOfWhetherItIsRequiredOrReadOnly(string component, string expected)
    {
        var document = Page(component);
        var parser = new V8LayoutParser(document);

        Assert.True(parser.TryParse(document.Components[0], out var read, out _));

        var properties = read.FormProperties;
        Assert.Equal(
            expected,
            properties is null
                ? "none"
                : $"{properties.Required} {properties.HasReadOnly} "
                    + (properties.MinimumCount is { } count ? $"{count.Name}={count.Value}" : "")
        );
    }

    [Fact]
    public void AComponentHasWhatV9Removed()
    {
        var document = Page(
            """{"id":"b","type":"Button","mode":"instantiate","mapping":{"A":"a","B":7},"queryParameters":{"q":1}}""",
            """{"id":"p","type":"PaymentDetails","mapping":{"A":"a"}}""",
            """{"id":"l","type":"List","dataModelBindings":{"x":"X","y":{"field":"Y"}},"bindingToShowInSummary":"Y"}""",
            """{"id":"t","type":"Paragraph","renderAsSummary":true,"textResourceBindings":{"title":"t","summaryTitle":"s"}}""",
            """{"id":"d","type":"Divider","textResourceBindings":{"title":"t"}}""",
            """{"id":"i","type":"Input","mode":"x","mapping":{"A":"a"},"renderAsSummary":true}"""
        );
        var parser = new V8LayoutParser(document);

        var read = document
            .Components.Select(component =>
                parser.TryParse(component, out var value, out _)
                    ? value.RemovedInV9
                    : throw new InvalidOperationException()
            )
            .ToArray();

        Assert.Equal("instantiate", read[0]?.ButtonMode);
        Assert.Equal(
            "queryParameters False A=a B= q",
            $"{read[0]?.Mapping?.Target} {read[0]?.Mapping?.Refetches} "
                + string.Join(" ", read[0]!.Mapping!.Fields.Select(field => $"{field.Field}={field.Parameter}"))
                + " "
                + string.Join(" ", read[0]!.Mapping!.Existing)
        );
        Assert.True(read[1]?.Mapping?.Refetches);
        Assert.Equal(
            ("Y", "y", false),
            (
                read[2]?.BindingToShowInSummary?.Field,
                read[2]?.BindingToShowInSummary?.BindingName,
                read[2]?.BindingToShowInSummary?.HasSummaryBinding
            )
        );
        Assert.Equal(
            (true, false, "summaryTitle"),
            (read[3]?.HasRenderAsSummary, read[3]?.HasForceShowInSummary, string.Join(" ", read[3]!.Texts))
        );
        Assert.Equal("title", string.Join(" ", read[4]!.Texts));
        Assert.Null(read[5]);
    }

    [Fact]
    public void AV8WriterRemovesWhatV9Removed()
    {
        var document = Page(
            """{"id":"b","type":"Button","mode":"save","mapping":{"A":"a"}}""",
            """{"id":"l","type":"List","bindingToShowInSummary":"Y","renderAsSummary":true,"forceShowInSummary":true}""",
            """{"id":"p","type":"Paragraph","textResourceBindings":{"title":"t","summaryTitle":"s"}}""",
            """{"id":"h","type":"Heading","textResourceBindings":{"summaryTitle":"s","summaryAccessibleTitle":null}}""",
            """{"id":"d","type":"Divider","textResourceBindings":{"title":"t"}}"""
        );
        var edit = document.Edit();
        var writer = new V8LayoutWriter(edit);

        writer.RemoveMode(document.Components[0]);
        writer.RemoveMapping(document.Components[0]);
        writer.RemoveBindingToShowInSummary(document.Components[1]);
        writer.RemoveRenderAsSummary(document.Components[1]);
        writer.RemoveForceShowInSummary(document.Components[1]);
        writer.RemoveSummaryTitles(document.Components[2]);
        writer.RemoveSummaryTitles(document.Components[3]);
        writer.RemoveTextResourceBindings(document.Components[4]);

        Assert.Equal(
            """{"data":{"layout":[{"id":"b","type":"Button"},{"id":"l","type":"List"},{"id":"p","type":"Paragraph","textResourceBindings":{"title":"t"}},{"id":"h","type":"Heading"},{"id":"d","type":"Divider"}]}}""",
            edit.ToContent().Value
        );
    }

    [Fact]
    public void AV9WriterAddsQueryParametersAsExpressionsOfTheDataModel()
    {
        var document = Page(
            """{"id":"a","type":"Dropdown"}""",
            """{"id":"b","type":"Dropdown","queryParameters":{"q":"1"}}""",
            """{"id":"c","type":"PaymentDetails","refetchDependencies":null}""",
            """{"id":"d","type":"List"}"""
        );
        var edit = document.Edit();
        var writer = new V9LayoutWriter(edit);

        writer.AddQueryParameters(document.Components[0], [("x", "X.Y"), ("y", "Z")]);
        writer.AddQueryParameters(document.Components[1], [("x", "X")]);
        writer.AddRefetchDependencies(document.Components[2], [("x", "X")]);
        writer.SetSummaryBinding(document.Components[3], "name");

        Assert.Equal(
            """{"data":{"layout":[{"id":"a","type":"Dropdown","queryParameters":{"x": ["dataModel", "X.Y"], "y": ["dataModel", "Z"]}},{"id":"b","type":"Dropdown","queryParameters":{"q":"1","x":["dataModel", "X"]}},{"id":"c","type":"PaymentDetails","refetchDependencies":{"x": ["dataModel", "X"]}},{"id":"d","type":"List","summaryBinding":"name"}]}}""",
            edit.ToContent().Value
        );
        Assert.Throws<InvalidOperationException>(() =>
            new V9LayoutWriter(document.Edit()).AddQueryParameters(document.Components[1], [("q", "Q")])
        );
        Assert.Throws<InvalidOperationException>(() =>
            new V9LayoutWriter(document.Edit()).AddQueryParameters(document.Components[0], [("q", "Q"), ("q", "R")])
        );
    }

    [Fact]
    public void AWriterRemovesRequiredAndReadOnly()
    {
        var document = Page("""{"id":"a","type":"Subform","required":true,"readOnly":null}""");
        var edit = document.Edit();
        var writer = new V9LayoutWriter(edit);

        writer.RemoveRequired(document.Components[0]);
        writer.RemoveReadOnly(document.Components[0]);

        Assert.Equal("""{"data":{"layout":[{"id":"a","type":"Subform"}]}}""", edit.ToContent().Value);
    }

    [Fact]
    public void AWriterLeavesWhetherAComponentShowsThatItIsOptionalToTheSettings()
    {
        var document = Page(
            """{"id":"a","type":"Input","labelSettings":{"optionalIndicator":true}}""",
            """{"id":"b","type":"Input","labelSettings":{"optionalIndicator":true,"other":1}}""",
            """{"id":"c","type":"Input"}"""
        );
        var edit = document.Edit();
        var writer = new V9LayoutWriter(edit);

        foreach (var component in document.Components)
        {
            writer.FollowOptionalIndicatorSettings(component);
        }

        Assert.Equal(
            """{"data":{"layout":[{"id":"a","type":"Input"},{"id":"b","type":"Input","labelSettings":{"other":1}},{"id":"c","type":"Input"}]}}""",
            edit.ToContent().Value
        );
    }

    [Fact]
    public void AWriterRemovesWhatV9DoesNotTakeOnAComponent()
    {
        var document = Page(
            """{"id":"s","type":"Summary2","isCompact":true,"overrides":[{"componentId":"a","isCompact":true},{"componentId":"b"}]}""",
            """{"id":"d","type":"Dropdown","autocomplete":"country"}""",
            """{"id":"g","type":"Group","dataModelBindings":{"group":"a"},"textResourceBindings":{"title":"t","add_button":"a"}}"""
        );
        var edit = document.Edit();
        var writer = new V9LayoutWriter(edit);

        writer.RemoveCompactFromOverrides(document.Components[0]);
        writer.RemoveAutocomplete(document.Components[1]);
        writer.RemoveTextResourceBinding(document.Components[2], "add_button");
        writer.RemoveTextResourceBinding(document.Components[2], "add_button_full");
        writer.RemoveDataModelBindings(document.Components[2]);

        Assert.Equal(
            """{"data":{"layout":[{"id":"s","type":"Summary2","isCompact":true,"overrides":[{"componentId":"a"},{"componentId":"b"}]},{"id":"d","type":"Dropdown"},{"id":"g","type":"Group","textResourceBindings":{"title":"t"}}]}}""",
            edit.ToContent().Value
        );
    }

    [Fact]
    public void AParserReadsOnlyComponentsOfItsOwnDocument()
    {
        var parser = new V8LayoutParser(Page("""{"id":"a","type":"Input"}"""));
        var other = Page("""{"id":"a","type":"Input"}""");

        Assert.Throws<ArgumentException>(() => parser.TryParse(other.Components[0], out _, out _));
    }

    [Fact]
    public void AWriterChangesWhatItIsToldToAndLeavesTheRestAsWritten()
    {
        var document = Document(
            """
            {
              "data": {
                "layout": [
                  // the title
                  { "id": "title", "type": "Header" },
                  {
                    "id": "sub",
                    "type": "Header",
                    "size": "L"
                  }
                ]
              }
            }
            """
        );
        var edit = document.Edit();
        var writer = new V9LayoutWriter(edit);

        writer.SetType(document.Components[0], "Heading");
        writer.SetSize(document.Components[0], "S");
        writer.SetType(document.Components[1], "Heading");
        writer.SetSize(document.Components[1], "M");

        Assert.Equal(
            """
            {
              "data": {
                "layout": [
                  // the title
                  { "id": "title", "type": "Heading", "size": "S" },
                  {
                    "id": "sub",
                    "type": "Heading",
                    "size": "M"
                  }
                ]
              }
            }
            """,
            edit.ToContent().Value
        );
    }

    [Fact]
    public void AnOptionsComponentReportsWhetherQueryParametersAreAbsentEmptyOrSupplied()
    {
        var document = Page(
            """{"id":"a","type":"Dropdown","optionsId":"list"}""",
            """{"id":"b","type":"Dropdown","optionsId":"list","queryParameters":null}""",
            """{"id":"c","type":"Dropdown","optionsId":"list","queryParameters":{}}""",
            """{"id":"d","type":"Dropdown","optionsId":"list","queryParameters":{"k":"v"}}"""
        );
        var parser = new V8LayoutParser(document);

        var read = document
            .Components.Select(component =>
                parser.TryParse(component, out var value, out _)
                    ? Assert.IsType<V8OptionsComponent>(value)
                    : throw new InvalidOperationException()
            )
            .ToArray();

        Assert.Null(read[0].QueryParameters);
        Assert.Null(read[1].QueryParameters);
        Assert.NotNull(read[2].QueryParameters);
        Assert.Empty(read[2].QueryParameters!);
        Assert.Equal(["k"], read[3].QueryParameters);
    }

    [Fact]
    public void AWriterDoesNotChooseBetweenTwoOfTheSameAndWritesOnlyIntoItsOwnDocument()
    {
        var document = Page("""{"id":"a","type":"Header","type":"Header"}""");
        var writer = new V9LayoutWriter(document.Edit());
        var other = Page("""{"id":"a","type":"Header"}""");

        Assert.Throws<InvalidOperationException>(() => writer.SetType(document.Components[0], "Heading"));
        Assert.Throws<ArgumentException>(() => writer.SetType(other.Components[0], "Heading"));
    }

    [Fact]
    public void V9WriterRemovesAComponentAndLeavesTheOthers()
    {
        var document = Document(
            """
            {
              "data": {
                "layout": [
                  { "id": "keep", "type": "Paragraph" },
                  { "id": "copy", "type": "Subform", "layoutSet": "sub" }
                ]
              }
            }
            """
        );
        var edit = document.Edit();

        new V9LayoutWriter(edit).RemoveComponent(document.Components[1]);

        Assert.Equal(
            """
            {
              "data": {
                "layout": [
                  { "id": "keep", "type": "Paragraph" }
                ]
              }
            }
            """,
            edit.ToContent().Value
        );
    }

    [Fact]
    public void ADocumentReportsWhetherItHasOnlyLayoutAndComparesLayoutsIgnoringPropertyOrder()
    {
        var plain = Document(
            """
            {
              "$schema": "https://example.com/schema.json",
              "data": { "layout": [{ "type": "Heading", "id": "a", "size": "L" }] }
            }
            """
        );
        var reordered = Document("""{"data":{"layout":[{"id":"a","size":"L","type":"Heading"}]}}""");
        var withExtraData = Document("""{"data":{"hidden":true,"layout":[]}}""");
        var withExtraRoot = Document("""{"extra":1,"data":{"layout":[]}}""");

        Assert.True(plain.HasOnlyLayout);
        Assert.True(reordered.HasOnlyLayout);
        Assert.True(plain.LayoutEquals(reordered));
        Assert.False(withExtraData.HasOnlyLayout);
        Assert.False(withExtraRoot.HasOnlyLayout);
    }

    [Fact]
    public void FormsExpressionParsesJsonText()
    {
        Assert.True(FormsExpression.TryParse("""["equals", ["gatewayAction"], "sign"]""", out var expr));
        var call = Assert.IsType<FormsExpression.FunctionCall>(expr);
        Assert.Equal("equals", call.Function);
        Assert.Equal(2, call.Arguments.Count);
        Assert.False(FormsExpression.TryParse("{not json", out _));
    }

    [Fact]
    public void V8ParserReadsComponentIdentityReferencesSummary2TargetAndLegacySummary()
    {
        var document = Document(
            """
            {
              "data": {
                "hidden": ["equals", ["component", "field-a"], "x"],
                "layout": [
                  { "id": "s2", "type": "Summary2", "target": { "type": "page", "id": "Page1" } },
                  {
                    "id": "old",
                    "type": "Summary",
                    "componentRef": "group-1",
                    "excludedChildren": ["child-1"],
                    "display": { "hideChangeButton": true },
                    "hidden": ["linkToPage", "go", "Page2"]
                  }
                ]
              }
            }
            """
        );
        var parser = new V8LayoutParser(document);

        var pageRefs = parser.ReadPageReferences();
        Assert.Single(pageRefs);
        Assert.Equal(
            ("hidden", "component", "field-a"),
            (pageRefs[0].PropertyName, pageRefs[0].Reference.Function, pageRefs[0].Reference.Target)
        );

        Assert.True(parser.TryReadComponentIdentity(document.Components[0], out var id0, out var type0));
        Assert.Equal(("s2", "Summary2"), (id0, type0));
        Assert.True(parser.TryReadSummary2Target(document.Components[0], out var target));
        Assert.Equal(("page", "Page1", false), (target?.Type, target?.Id, target?.HasTaskId));

        var compRefs = parser.ReadComponentReferences(document.Components[1]);
        Assert.Single(compRefs);
        Assert.Equal(("linkToPage", "Page2"), (compRefs[0].Function, compRefs[0].Target));
        Assert.True(parser.TryReadLegacySummary(document.Components[1], out var legacy));
        Assert.Equal("group-1", legacy.ComponentRef);
        Assert.Equal(["child-1"], legacy.ExcludedChildren);
        Assert.Equal(["display"], legacy.DroppedProperties);
    }

    [Fact]
    public void V9WriterRetargetsSummary2AndConvertsLegacySummary()
    {
        var document = Document(
            """
            {
              "data": {
                "layout": [
                  { "id": "s2-none", "type": "Summary2" },
                  { "id": "s2-page", "type": "Summary2", "target": { "type": "page", "id": "Page1" } },
                  {
                    "id": "old",
                    "type": "Summary",
                    "componentRef": "group-1",
                    "excludedChildren": ["child-1"],
                    "display": { "hideChangeButton": true },
                    "grid": { "xs": 12 }
                  }
                ]
              }
            }
            """
        );
        var edit = document.Edit();
        var writer = new V9LayoutWriter(edit);

        writer.SetSummary2LayoutSetTarget(document.Components[0], "Task_1");
        writer.SetSummary2TargetTaskId(document.Components[1], "Task_1");
        new V8LayoutWriter(edit).RemoveSummary(document.Components[2]);
        writer.SetType(document.Components[2], "Summary2");
        writer.SetSummary2ComponentTarget(document.Components[2], "group-1", "Task_1");
        writer.HideInSummary2(document.Components[2], ["child-1"]);

        var updated = Document(edit.ToContent().Value);
        var parser = new V8LayoutParser(updated);
        Assert.True(parser.TryReadSummary2Target(updated.Components[0], out var t0));
        Assert.Equal(("layoutSet", (string?)null, true), (t0?.Type, t0?.Id, t0?.HasTaskId));
        Assert.True(parser.TryReadSummary2Target(updated.Components[1], out var t1));
        Assert.Equal(("page", "Page1", true), (t1?.Type, t1?.Id, t1?.HasTaskId));
        Assert.True(parser.TryReadComponentIdentity(updated.Components[2], out _, out var type2));
        Assert.Equal("Summary2", type2);
        Assert.True(parser.TryReadSummary2Target(updated.Components[2], out var t2));
        Assert.Equal(("component", "group-1", true), (t2?.Type, t2?.Id, t2?.HasTaskId));
        Assert.Contains("\"overrides\"", updated.Content.Value, StringComparison.Ordinal);
        Assert.DoesNotContain("\"componentRef\"", updated.Content.Value, StringComparison.Ordinal);
        Assert.DoesNotContain("\"display\"", updated.Content.Value, StringComparison.Ordinal);
        Assert.Contains("\"grid\"", updated.Content.Value, StringComparison.Ordinal);
    }

    [Fact]
    public void ComponentParsesHiddenRowRemoveWhenHiddenAndDataModelBindingPresence()
    {
        var document = Page(
            """
            { "id": "rep", "type": "RepeatingGroup", "dataModelBindings": { "group": "Model.Rows" },
              "hiddenRow": ["equals", ["dataModel", "Model.Rows.Hide"], true] },
            { "id": "repFalse", "type": "RepeatingGroup", "dataModelBindings": {}, "hiddenRow": false },
            { "id": "opts", "type": "Checkboxes",
              "dataModelBindings": { "group": "Model.Pets", "checked": "Model.Pets.Checked" },
              "removeWhenHidden": false }
            """
        );
        var parser = new V8LayoutParser(document);

        Assert.True(parser.TryParse(document.Components[0], out var rep, out _));
        Assert.True(rep.CanHideRows);
        Assert.False(rep.KeepsDataWhenHidden);
        Assert.True(rep.BindsDataModel);
        Assert.False(rep.HasCheckedBinding);

        Assert.True(parser.TryParse(document.Components[1], out var repFalse, out _));
        Assert.False(repFalse.CanHideRows);
        Assert.False(repFalse.BindsDataModel);

        Assert.True(parser.TryParse(document.Components[2], out var opts, out _));
        Assert.True(opts.BindsDataModel);
        Assert.True(opts.HasCheckedBinding);
        Assert.True(opts.KeepsDataWhenHidden);
    }

    [Fact]
    public void Summary2OverridesReadAndRewriteComponentType()
    {
        var document = Page(
            """{"id":"s","type":"Summary2","overrides":[{"componentType":"Header","hidden":true},{"componentType":"Input"}]}"""
        );
        var parser = new V8LayoutParser(document);

        Assert.True(parser.TryParse(document.Components[0], out var read, out _));
        var summary = Assert.IsType<V8Summary2>(read);
        Assert.Equal(["Header", "Input"], summary.OverrideComponentTypes);

        var edit = document.Edit();
        new V9LayoutWriter(edit).ReplaceOverrideComponentType(document.Components[0], "Header", "Heading");

        Assert.Equal(
            """{"data":{"layout":[{"id":"s","type":"Summary2","overrides":[{"componentType":"Heading","hidden":true},{"componentType":"Input"}]}]}}""",
            edit.ToContent().Value
        );
    }

    [Fact]
    public void LayoutEditPreservesUtf8BomLineEndingsAndTrailingNewline()
    {
        var raw = "{\r\n  \"data\": { \"layout\": [{ \"id\": \"a\", \"type\": \"FileUploadWithTag\" }] }\r\n}\r\n";
        var content = TextContent.From(raw, hasBom: true);
        Assert.True(FormsLayoutDocument.TryParse(content, out var document, out _));

        var edit = document.Edit();
        new V9LayoutWriter(edit).SetType(document.Components[0], "FileUpload");
        var updated = edit.ToContent();

        Assert.True(updated.HasBom);
        Assert.Equal(
            "{\r\n  \"data\": { \"layout\": [{ \"id\": \"a\", \"type\": \"FileUpload\" }] }\r\n}\r\n",
            updated.Value
        );
    }
}
