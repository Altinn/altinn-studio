namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// The names in an authorization policy of what a request is about: the categories Altinn authorization reads, and the
/// attributes of a request for an app.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
static class PolicyAttributes
{
    /// <summary>The category of who makes the request.</summary>
    public const string SubjectCategory = "urn:oasis:names:tc:xacml:1.0:subject-category:access-subject";

    /// <summary>The category of what the request is for.</summary>
    public const string ResourceCategory = "urn:oasis:names:tc:xacml:3.0:attribute-category:resource";

    /// <summary>The category of what the request is to do.</summary>
    public const string ActionCategory = "urn:oasis:names:tc:xacml:3.0:attribute-category:action";

    /// <summary>A service owner: who makes a request with its token, and who owns the app a request is for.</summary>
    public const string Org = "urn:altinn:org";

    /// <summary>The name of the app a request is for.</summary>
    public const string App = "urn:altinn:app";

    /// <summary>The task the instance is in when the request is made.</summary>
    public const string Task = "urn:altinn:task";

    /// <summary>The end event the process of the instance has ended at when the request is made.</summary>
    public const string EndEvent = "urn:altinn:end-event";

    /// <summary>What the request is to do, such as <c>read</c>.</summary>
    public const string ActionId = "urn:oasis:names:tc:xacml:1.0:action:action-id";

    /// <summary>The data type of every value in a request for an app.</summary>
    public const string StringDataType = "http://www.w3.org/2001/XMLSchema#string";
}
