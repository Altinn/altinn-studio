namespace LocalTest.Services.TestData;

/// <summary>
/// The app whose test data a request sees, as if that app ran alone. A login for an app carries the app in its
/// token, so the requests the app makes with it see the same test data. A request without an app sees the test
/// data of all running apps together.
/// </summary>
public static class TestDataApp
{
    public const string ClaimType = "urn:altinn:localtest:testdataapp";

    private static readonly object ChosenAppKey = new();

    /// <summary>
    /// Makes the request see the test data of <paramref name="appId"/>, or of all running apps when it is empty,
    /// whatever app its token names.
    /// </summary>
    public static void Choose(HttpContext context, string? appId)
    {
        context.Items[ChosenAppKey] = string.IsNullOrWhiteSpace(appId) ? null : appId;
    }

    public static string? Of(HttpContext? context)
    {
        if (context is null)
        {
            return null;
        }

        if (context.Items.TryGetValue(ChosenAppKey, out var chosenApp))
        {
            return chosenApp as string;
        }

        return context.User.FindFirst(ClaimType)?.Value;
    }
}
