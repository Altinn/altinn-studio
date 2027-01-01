using System;
using Altinn.Studio.Common.Domain;

namespace Altinn.Studio.Designer.Exceptions.SourceControl;

/// <summary>
/// The request is for another kind of repository than the one it names, such as an app's files in a repository with an
/// organization's code lists.
/// </summary>
/// <param name="repository">The repository.</param>
/// <param name="kind">What it holds.</param>
public class RepositoryKindException(string repository, RepositoryKind kind)
    : Exception($"{repository} does not have the files this is for, since it is of the kind {kind}.");
