using System;
using Altinn.Studio.Designer.Infrastructure.GitRepository;

namespace Altinn.Studio.Designer.Services.Interfaces.Checkouts;

/// <summary>
/// A change to the files of a checkout. It holds the checkout's lock until it is disposed.
/// </summary>
/// <typeparam name="TFiles">The files, by the kind of the repository, such as <see cref="IAppFiles"/>.</typeparam>
public interface IRepoEdit<out TFiles> : IAsyncDisposable
    where TFiles : class, IRepoFiles
{
    /// <summary>
    /// The files to change. Do not use them after disposing the edit.
    /// </summary>
    TFiles Files { get; }
}
