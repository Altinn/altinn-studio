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
    // The start request carries the files as base64 in JSON, which makes them a third larger.
    internal const long MaxFilesBytes = 20 * 1024 * 1024;

    private static readonly TimeSpan s_lockTimeout = TimeSpan.FromSeconds(30);

    public AssistantWorkingCopyFiles? ReadFiles(AltinnRepoEditingContext editingContext)
    {
        string root = RepositoryPath(editingContext);
        using var repo = new LibGit2Sharp.Repository(root);
        var files = new List<AssistantWorkflowFile>();
        long size = 0;
        foreach (string file in RepositoryFileAccess.GetFiles(root, root, recursive: true))
        {
            string path = Path.GetRelativePath(root, file).Replace('\\', '/');
            // An app can commit a file that .gitignore matches.
            if (repo.Ignore.IsPathIgnored(path) && repo.Index[path] is null)
            {
                continue;
            }

            byte[] content = File.ReadAllBytes(file);
            size += content.Length;
            if (size > MaxFilesBytes)
            {
                return null;
            }

            files.Add(new AssistantWorkflowFile(path, content));
        }

        return new AssistantWorkingCopyFiles(repo.Head.FriendlyName, files);
    }

    public async Task<AssistantChangeSetOutcome> ApplyAsync(
        AltinnRepoEditingContext editingContext,
        string? branch,
        IReadOnlyList<AssistantFileChange> changes,
        CancellationToken cancellationToken = default
    )
    {
        string[] paths = changes.Select(change => change.Path).ToArray();
        if (paths.Length == 0)
        {
            return new AssistantChangeSetOutcome([], [], BranchChanged: false);
        }

        // The same lock as the requests that change the working copy, such as a commit or a file save.
        await using var _ = await lockService.AcquireRepoUserWideLockAsync(
            editingContext,
            s_lockTimeout,
            cancellationToken
        );
        string root = RepositoryPath(editingContext);
        using var repo = new LibGit2Sharp.Repository(root);
        if (branch is not null && repo.Head.FriendlyName != branch)
        {
            return new AssistantChangeSetOutcome([], paths, BranchChanged: true);
        }

        var writes = new List<(string FullPath, byte[]? Content)>();
        var conflicts = new List<string>();
        foreach (AssistantFileChange change in changes)
        {
            // A model made the change set, so each path must pass the checks of the file APIs.
            string fullPath = RepositoryFileAccess.Validate(root, Path.Join(root, change.Path));
            string? current = File.Exists(fullPath) ? Sha256(File.ReadAllBytes(fullPath)) : null;
            if (current == change.BaseSha256)
            {
                writes.Add((fullPath, change.Content));
            }
            // Two replicas can get the same answer. A file that has the new content is already applied.
            else if (current != (change.Content is null ? null : Sha256(change.Content)))
            {
                conflicts.Add(change.Path);
            }
        }

        if (conflicts.Count > 0)
        {
            return new AssistantChangeSetOutcome([], conflicts, BranchChanged: false);
        }

        // Before the writes: a commit after a write that failed halfway still names the assistant.
        AssistantAttribution.Mark(repo.Info.Path);
        foreach ((string fullPath, byte[]? content) in writes)
        {
            if (content is null)
            {
                File.Delete(fullPath);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            await File.WriteAllBytesAsync(fullPath, content, cancellationToken);
        }

        return new AssistantChangeSetOutcome(paths, [], BranchChanged: false);
    }

    private string RepositoryPath(AltinnRepoEditingContext editingContext) =>
        repositorySettings.Value.GetServicePath(editingContext.Org, editingContext.Repo, editingContext.Developer);

    private static string Sha256(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));
}
