#nullable disable
using System.Collections.Generic;
using Altinn.Studio.Designer.Infrastructure.GitRepository;
using Altinn.Studio.Designer.Models;
using MediatR;

namespace Altinn.Studio.Designer.Events;

public class ProcessDataTypesChangedEvent : INotification
{
    public List<string> NewDataTypes { get; set; }
    public string ConnectedTaskId { get; set; }

    /// <summary>
    /// The files of the app, which the publisher holds the lock on.
    /// </summary>
    public required IAppFiles Files { get; init; }

    /// <summary>
    /// The checkout that <see cref="Files"/> are in.
    /// </summary>
    public AltinnRepoEditingContext EditingContext => Files.EditingContext;
}
