namespace Altinn.App.Core.Internal.ProvisionedSecrets;

/// <summary>
/// One of the files we provision into the runtime directory's provisioned secrets.
/// </summary>
/// <param name="FileName">The file's name.</param>
/// <param name="SectionName">
/// The root object the file wraps its contents in, and therefore the configuration section they bind from.
/// </param>
internal sealed record ProvisionedSecretFile(string FileName, string SectionName);
