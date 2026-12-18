using Microsoft.Extensions.Options;

namespace Altinn.App.Tests.Common;

/// <summary>
/// An <see cref="IOptionsMonitor{TOptions}"/> that returns one fixed value.
/// </summary>
public sealed class TestOptionsMonitor<TOptions>(TOptions currentValue) : IOptionsMonitor<TOptions>
{
    public TOptions CurrentValue { get; } = currentValue;

    public TOptions Get(string? name) => CurrentValue;

    public IDisposable? OnChange(Action<TOptions, string?> listener) => null;
}
