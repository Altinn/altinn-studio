using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Repository.Models;

namespace Altinn.Studio.Designer.Repository;

public interface IAdminAuditLogRepository
{
    /// <summary>
    /// Persists the entry and returns the generated entry id.
    /// </summary>
    Task<long> AddAsync(AdminAuditLogEntry entry, CancellationToken cancellationToken = default);

    Task UpdateStatusAsync(long entryId, string status, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets the status of an entry and its outcome, a JSON object as text. The details of the entry
    /// stay as they were written: the database user Designer runs as may not change them.
    /// </summary>
    Task UpdateStatusAsync(long entryId, string status, string outcome, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AdminAuditLogEntry>> GetForOrgAsync(string org, CancellationToken cancellationToken = default);
}
