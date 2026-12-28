using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade;

internal static class Frontend3App
{
    internal const string Page = "App/ui/layouts/Page.json";
    internal const string Text = "App/config/texts/resource.nb.json";

    internal static TestApp Source() =>
        TestApp
            .Empty()
            .WithFile(AppPaths.Index, """<script src="/altinn-app-frontend/3/altinn-app-frontend.js"></script>""")
            .WithFile(Text, """{"resources":[]}""")
            .WithFile(
                AppPaths.Metadata,
                """{"dataTypes":[{"id":"model","taskId":"Task_1","appLogic":{"classRef":"Example.Model"}}]}"""
            )
            .WithFile(Page, """{"data":{"layout":[]}}""");
}
