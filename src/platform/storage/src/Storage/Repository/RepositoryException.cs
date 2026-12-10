#nullable disable

using System;
using System.Net;
using Altinn.Platform.Storage.Interface.Enums;

namespace Altinn.Platform.Storage.Repository;

/// <summary>
/// Exception thrown by the repository layer. Constructed only from a completed-and-failed
/// server response (a PostgreSQL error or a repository-detected failed outcome), never from
/// a transport failure whose commit outcome is unknown; consumers rely on this to treat a
/// RepositoryException as proof that the failed operation did not commit.
/// </summary>
public class RepositoryException : Exception
{
    /// <summary>
    /// Suggested status code to return to the client
    /// </summary>
    public virtual HttpStatusCode? StatusCodeSuggestion { get; }

    /// <summary>
    /// Create RepositoryException with message and optional suggested status code
    /// </summary>
    /// <param name="message">Exception message</param>
    /// <param name="statusCodeSuggestion">Optional suggested <see cref="HttpStatusCode"/> to return to the client</param>
    public RepositoryException(string message, HttpStatusCode? statusCodeSuggestion = null)
        : base(message)
    {
        StatusCodeSuggestion = statusCodeSuggestion;
    }

    /// <summary>
    /// Create RepositoryException with message, inner exception and optional suggested status code
    /// </summary>
    /// <param name="message">Exception message</param>
    /// <param name="innerException">Inner exception</param>
    /// <param name="statusCodeSuggestion">Optional suggested <see cref="HttpStatusCode"/> to return to the client</param>
    public RepositoryException(
        string message,
        Exception innerException,
        HttpStatusCode? statusCodeSuggestion = null
    )
        : base(message, innerException)
    {
        StatusCodeSuggestion = statusCodeSuggestion;
    }
}

/// <summary>
/// Exception thrown when the instance does not exist, or is deleted, so it cannot be changed.
/// </summary>
public sealed class InstanceNotFoundException : RepositoryException
{
    /// <summary>
    /// Create InstanceNotFoundException with a message and the not found status.
    /// </summary>
    /// <param name="message">Exception message</param>
    public InstanceNotFoundException(string message)
        : base(message, HttpStatusCode.NotFound) { }
}

/// <summary>
/// Exception thrown when the data element does not exist, or is deleted, so it cannot be changed.
/// </summary>
public sealed class DataElementNotFoundException : RepositoryException
{
    /// <summary>
    /// Create DataElementNotFoundException with a message and the not found status.
    /// </summary>
    /// <param name="message">Exception message</param>
    public DataElementNotFoundException(string message)
        : base(message, HttpStatusCode.NotFound) { }
}

/// <summary>
/// Exception thrown when the data element is locked and cannot be changed.
/// </summary>
public sealed class DataElementLockedException : RepositoryException
{
    /// <summary>
    /// Create DataElementLockedException with a message and the conflict status.
    /// </summary>
    /// <param name="message">Exception message</param>
    public DataElementLockedException(string message)
        : base(message, HttpStatusCode.Conflict) { }
}

/// <summary>
/// Exception thrown when the idempotency key was already used for a mutation of another instance.
/// </summary>
public sealed class IdempotencyKeyInstanceMismatchException : RepositoryException
{
    /// <summary>
    /// Create IdempotencyKeyInstanceMismatchException with the conflict status.
    /// </summary>
    public IdempotencyKeyInstanceMismatchException()
        : base("Idempotency key was already used for another instance.", HttpStatusCode.Conflict)
    { }
}

/// <summary>
/// Exception thrown when a data element blob version precondition does not match.
/// </summary>
public class DataElementBlobVersionMismatchException : RepositoryException
{
    /// <summary>
    /// Create DataElementBlobVersionMismatchException with message, conflict status and current storage versions.
    /// </summary>
    /// <param name="message">Exception message</param>
    /// <param name="currentInstanceVersion">Current aggregate instance version.</param>
    /// <param name="currentProcessStateVersion">Current process-state version.</param>
    public DataElementBlobVersionMismatchException(
        string message,
        int currentInstanceVersion,
        int currentProcessStateVersion
    )
        : base(message, HttpStatusCode.Conflict)
    {
        CurrentInstanceVersion = currentInstanceVersion;
        CurrentProcessStateVersion = currentProcessStateVersion;
    }

    /// <summary>
    /// Current aggregate instance version.
    /// </summary>
    public int CurrentInstanceVersion { get; }

    /// <summary>
    /// Current process-state version.
    /// </summary>
    public int CurrentProcessStateVersion { get; }
}

/// <summary>
/// Exception thrown when the persisted process status does not match the mutation precondition.
/// </summary>
public sealed class ProcessStatusConflictException : RepositoryException
{
    /// <summary>
    /// Creates a process-status conflict carrying the current persisted status.
    /// </summary>
    /// <param name="currentProcessStatus">Current persisted process status.</param>
    public ProcessStatusConflictException(ProcessStatus currentProcessStatus)
        : base(
            $"Process status did not match expected status. Current status: '{currentProcessStatus.ToString().ToLowerInvariant()}'.",
            HttpStatusCode.Conflict
        )
    {
        CurrentProcessStatus = currentProcessStatus;
    }

    /// <summary>
    /// Current persisted process status.
    /// </summary>
    public ProcessStatus CurrentProcessStatus { get; }
}

/// <summary>
/// Exception thrown when a supplied storage-owned version precondition does not match.
/// </summary>
public abstract class StorageVersionMismatchException : RepositoryException
{
    /// <summary>
    /// Create a storage version mismatch exception.
    /// </summary>
    protected StorageVersionMismatchException(
        string message,
        int currentInstanceVersion,
        int currentProcessStateVersion
    )
        : base(message, HttpStatusCode.PreconditionFailed)
    {
        CurrentInstanceVersion = currentInstanceVersion;
        CurrentProcessStateVersion = currentProcessStateVersion;
    }

    /// <summary>
    /// Current aggregate instance version.
    /// </summary>
    public int CurrentInstanceVersion { get; }

    /// <summary>
    /// Current process-state version.
    /// </summary>
    public int CurrentProcessStateVersion { get; }
}

/// <summary>
/// Exception thrown when If-Instance-Version-Match does not match.
/// </summary>
public sealed class InstanceVersionMismatchException : StorageVersionMismatchException
{
    /// <summary>
    /// Create an instance-version mismatch exception.
    /// </summary>
    public InstanceVersionMismatchException(
        int currentInstanceVersion,
        int currentProcessStateVersion
    )
        : base(
            "Instance version did not match expected version.",
            currentInstanceVersion,
            currentProcessStateVersion
        ) { }
}

/// <summary>
/// Exception thrown when If-Process-State-Version-Match does not match.
/// </summary>
public sealed class ProcessStateVersionMismatchException : StorageVersionMismatchException
{
    /// <summary>
    /// Create a process-state-version mismatch exception.
    /// </summary>
    public ProcessStateVersionMismatchException(
        int currentInstanceVersion,
        int currentProcessStateVersion
    )
        : base(
            "Process state version did not match expected version.",
            currentInstanceVersion,
            currentProcessStateVersion
        ) { }
}
