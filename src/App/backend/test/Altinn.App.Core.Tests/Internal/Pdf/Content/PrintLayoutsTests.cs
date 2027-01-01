using System.Diagnostics;
using Altinn.App.Core.Internal.Pdf.Content;
using Altinn.App.Core.Models.Layout.Components;
using Altinn.App.Core.Models.Layout.Components.Base;
using Altinn.App.Tests.Common;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Altinn.App.Core.Tests.Internal.Pdf.Content;

/// <summary>What the app keeps from one PDF to the next.</summary>
public class PrintLayoutsTests
{
    private const string NameInput = """
        {"id":"navn","type":"Input","textResourceBindings":{"title":"Navn"},"dataModelBindings":{"simpleBinding":"navn"}}
        """;

    [Fact]
    public void WhatIsWorkedOutFromTheLayouts_IsKept()
    {
        (FolderLayouts layouts, List<BaseComponent> components) = Read(NameInput);

        Assert.Same(layouts.GetDataTypes("skjema"), layouts.GetDataTypes("skjema"));
        Assert.Same(
            layouts.GetSettings<CommonSettings>(components[0]),
            layouts.GetSettings<CommonSettings>(components[0])
        );
    }

    [Fact]
    public void SettingsOfAnotherType_AreNotFound_AfterThoseOfAComponentWithTheSameId()
    {
        (FolderLayouts layouts, List<BaseComponent> components) = Read(
            """{"id":"tekst","type":"Heading"}""",
            """{"id":"tekst","type":"Paragraph"}"""
        );

        layouts.GetSettings<HeadingSettings>(components[0]);

        Assert.Throws<UnreachableException>(() => layouts.GetSettings<HeadingSettings>(components[1]));
    }

    [Fact]
    public async Task App_KeepsTheLayoutsBetweenRequests()
    {
        await using WebApplication app = AppBuilder.Build();
        await using AsyncServiceScope first = app.Services.CreateAsyncScope();
        await using AsyncServiceScope second = app.Services.CreateAsyncScope();

        Assert.Same(
            first.ServiceProvider.GetRequiredService<PrintLayouts>(),
            second.ServiceProvider.GetRequiredService<PrintLayouts>()
        );
    }

    /// <summary>A folder with each component on a page of its own.</summary>
    private static (FolderLayouts Layouts, List<BaseComponent> Components) Read(params string[] components)
    {
        var layouts = new FolderLayouts(
            $"{{{string.Join(',', components.Select((component, page) => $$"""
                "{{page}}":{"data":{"layout":[{{component}}]} }
                """))}}}"
        );
        return (
            layouts,
            [.. layouts.Pages.SelectMany(page => PageComponent.Parse(page.Value, page.Name, "Task_1").ChildComponents)]
        );
    }
}
