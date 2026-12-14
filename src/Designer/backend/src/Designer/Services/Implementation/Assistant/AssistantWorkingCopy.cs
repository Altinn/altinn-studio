using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Configuration;
using Altinn.Studio.Designer.Helpers;
using Altinn.Studio.Designer.Middleware.UserRequestSynchronization.Abstractions;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Models.Assistant;
using Altinn.Studio.Designer.Services.Interfaces.Assistant;
using Microsoft.Extensions.Options;

namespace Altinn.Studio.Designer.Services.Implementation.Assistant;

internal sealed class AssistantWorkingCopy(
    IOptions<ServiceRepositorySettings> repositorySettings,
    ILockService lockService
) : IAssistantWorkingCopy
{
    internal const long MaxFilesBytes = 20 * 1024 * 1024;

    private static readonly TimeSpan s_lockTimeout = TimeSpan.FromSeconds(30);

    public AssistantWorkingCopyFiles? ReadFiles(AltinnRepoEditingContext editingContext)
    {
        string root = RepositoryPath(editingContext);
        using var repo = new LibGit2Sharp.Repository(root);
        long size = 0;
        var appFiles = new List<(string AbsolutePath, string RelativePath)>();
        foreach (string absolutePath in RepositoryFileAccess.GetFiles(root, root, recursive: true))
        {
            string relativePath = Path.GetRelativePath(root, absolutePath).Replace('\\', '/');
            // An app can commit a file that .gitignore matches.
            if (!repo.Ignore.IsPathIgnored(relativePath) || repo.Index[relativePath] is not null)
            {
                appFiles.Add((absolutePath, relativePath));
                size += new FileInfo(absolutePath).Length;
            }
        }

        if (size > MaxFilesBytes)
        {
            return null;
        }

        List<AssistantWorkflowFile> files =
        [
            .. appFiles.Select(appFile => new AssistantWorkflowFile(
                appFile.RelativePath,
                File.ReadAllBytes(appFile.AbsolutePath)
            )),
        ];
        return new AssistantWorkingCopyFiles(repo.Head.FriendlyName, files);
    }

    public async Task<AssistantChangeSetOutcome> Apply(
        AltinnRepoEditingContext editingContext,
        string branch,
        IReadOnlyList<AssistantFileChange> changes,
        CancellationToken cancellationToken = default
    )
    {
        // The same lock as the requests that change the working copy, such as a commit or a file save.
        await using var _ = await lockService.AcquireRepoUserWideLockAsync(
            editingContext,
            s_lockTimeout,
            cancellationToken
        );
        string root = RepositoryPath(editingContext);
        using var repo = new LibGit2Sharp.Repository(root);
        if (repo.Head.FriendlyName != branch)
        {
            return new AssistantChangeSetOutcome.BranchChanged();
        }

        var writes = new List<FileWrite>();
        var conflicts = new List<string>();
        foreach (AssistantFileChange change in changes)
        {
            // A model made the change set, so each path must pass the checks of the file APIs.
            string fullPath = RepositoryFileAccess.Validate(root, Path.Join(root, change.Path));
            byte[]? current = File.Exists(fullPath) ? File.ReadAllBytes(fullPath) : null;
            string? currentSha256 = current is null ? null : Sha256(current);
            if (currentSha256 == change.BaseSha256)
            {
                writes.Add(new FileWrite(fullPath, current, change.Content));
            }
            // Two replicas can get the same answer. A file that has the new content is already applied.
            else if (currentSha256 != (change.Content is null ? null : Sha256(change.Content)))
            {
                conflicts.Add(change.Path);
            }
        }

        if (conflicts.Count > 0)
        {
            return new AssistantChangeSetOutcome.Conflict(conflicts);
        }

        if (writes.Count > 0)
        {
            WriteAllOrNothing(writes, repo.Info.Path);
            AssistantAttribution.Mark(repo.Info.Path);
        }

        return new AssistantChangeSetOutcome.Applied();
    }

    /// <summary>
    /// If a write fails, puts back the files written before it and the file that failed, which can be half written.
    /// The working copy is marked only if that fails too, since then some of the assistant's changes can be left.
    /// </summary>
    private static void WriteAllOrNothing(List<FileWrite> writes, string gitDirectory)
    {
        int written = 0;
        try
        {
            for (; written < writes.Count; written++)
            {
                Write(writes[written].FullPath, writes[written].Content);
            }
        }
        catch
        {
            bool restored = true;
            for (int i = written; i >= 0; i--)
            {
                try
                {
                    Write(writes[i].FullPath, writes[i].Original);
                }
                catch (Exception)
                {
                    restored = false;
                }
            }

            if (!restored)
            {
                AssistantAttribution.Mark(gitDirectory);
            }

            throw;
        }
    }

    private static void Write(string fullPath, byte[]? content)
    {
        if (content is null)
        {
            // File.Exists is false for a directory, which File.Delete refuses.
            if (File.Exists(fullPath))
            {
                File.Delete(fullPath);
            }

            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllBytes(fullPath, content);
    }

    private string RepositoryPath(AltinnRepoEditingContext editingContext) =>
        repositorySettings.Value.GetServicePath(editingContext.Org, editingContext.Repo, editingContext.Developer);

    private static string Sha256(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    private sealed record FileWrite(string FullPath, byte[]? Original, byte[]? Content);
}
