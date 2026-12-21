namespace Altinn.Studio.Designer.Configuration;

public class CacheSettings
{
    /// <summary>
    /// How long, in seconds, resource admin caches lists fetched from other services, such as the resource
    /// registry's resource list for each environment.
    /// </summary>
    public int DataNorgeApiCacheTimeout { get; set; }

    /// <summary>
    /// How long, in seconds, resource admin caches the list of service owners.
    /// </summary>
    public int OrgListCacheTimeout { get; set; }
}
