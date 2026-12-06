#nullable disable
namespace Altinn.Studio.Designer.Hubs.EntityUpdate;

/// <param name="ResourceName">One of <see cref="EntityConstants"/>.</param>
/// <param name="Org">The owner of the app, for an update of one app. A tab of another app ignores the update.</param>
/// <param name="App">The app, for an update of one app.</param>
public record EntityUpdated(string ResourceName, string Org = null, string App = null);
