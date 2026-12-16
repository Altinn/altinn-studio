using System.Collections.Generic;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Writes the settings of a folder of pages of a v8 app into an <see cref="AppFileEdit"/> of a
/// <see cref="FormsUiSettingsDocument"/>. Everything it does not change stays as written.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class V8UiSettingsWriter
{
    private readonly AppFileEdit _edit;

    /// <summary>A writer into the changes of one document.</summary>
    public V8UiSettingsWriter(AppFileEdit edit)
    {
        SerializationCompat.ThrowIfNull(edit, nameof(edit));
        _edit = edit;
    }

    /// <summary>Sets the page names in <c>pages.order</c>, adding <c>pages</c> when it is absent.</summary>
    public void SetPageOrder(IEnumerable<string> pages) => new FormsPageSettingsWriter(_edit).SetPageOrder(pages);

    /// <summary>Sets the <c>$schema</c> URI of the settings file.</summary>
    public void SetSchema(string schema) => new FormsPageSettingsWriter(_edit).SetSchema(schema);
}
