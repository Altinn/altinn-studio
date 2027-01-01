using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace Altinn.App.SourceGenerator.Integration.Tests.Models;

public abstract class Submission
{
    [JsonPropertyName("reference")]
    public string? Reference { get; set; }
}

public class Complaint : Submission
{
    [JsonPropertyName("claimants")]
    public List<Claimant>? Claimants { get; set; }

    [JsonPropertyName("agent")]
    public Agent? Agent { get; set; }

    public string Title => $"{Reference} from {Claimants?.Count ?? 0}";

    public List<Claimant?> Owners => [.. (Claimants ?? []).Where(claimant => claimant?.Role == "owner")];

    public Contact? FirstContact => Claimants?.FirstOrDefault()?.Contact;

    public ComplaintStage Stage => Reference is null ? ComplaintStage.New : ComplaintStage.Registered;

    // A binding to the alias must not clear the reference
    public string? Alias
    {
        get => Reference;
        private set => Reference = value;
    }

    [JsonIgnore]
    public string Internal => "not in the API";

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWriting)]
    public string? OnlyRead { get; set; }
}

public enum ComplaintStage
{
    New = 1,
    Registered = 2,
}

public class Participant
{
    [JsonPropertyName("altinnRowId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public Guid AltinnRowId { get; set; }

    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("contact")]
    public Contact? Contact { get; set; }
}

public class Claimant : Participant
{
    [JsonPropertyName("role")]
    public string? Role { get; set; }

    public bool IsOwner => Role == "owner";
}

public class Agent : Participant { }

public class Contact
{
    [JsonPropertyName("email")]
    public string? Email { get; set; }

    public string? SF_Phone { get; set; }

    public bool HasEmail => Email is not null;
}
