namespace WorkflowEngine.Models;

/// <summary>
/// When the engine ends a collection's event stream on its own (<c>?until=</c>). Without it, only the client, the
/// collection's deletion or the replica's shutdown ends the stream.
/// </summary>
public enum CollectionEventsUntil
{
    /// <summary>
    /// After the first snapshot in which the collection has settled, as "Collection events" in the engine's technical
    /// guide defines it.
    /// </summary>
    Settled = 0,
}
