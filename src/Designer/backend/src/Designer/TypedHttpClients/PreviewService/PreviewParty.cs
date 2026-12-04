namespace Altinn.Studio.Designer.TypedHttpClients.PreviewService;

/// <summary>Whom the user in preview acts for.</summary>
public enum PreviewParty
{
    /// <summary>Themself, a person.</summary>
    Person,

    /// <summary>An organization.</summary>
    Organization,

    /// <summary>A subunit of the organization.</summary>
    Subunit,

    /// <summary>A bankruptcy estate.</summary>
    BankruptcyEstate,
}
