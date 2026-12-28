using Altinn.Studio.Common.AppTesting;

namespace Studioctl.Tests.Upgrade;

internal static class TestPage
{
    public const string Page = "App/ui/form/layouts/Start.json";

    public static TestApp WithPage(string text) => TestApp.Empty().WithFile(Page, text);

    public static TestApp WithComponents(params string[] components) =>
        WithPage("""{"data":{"layout":[""" + string.Join(",", components) + "]}}");
}
