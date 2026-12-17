using System.Diagnostics.CodeAnalysis;
using LogLens.AI.Backends;
using LogLens.AI.Foundry;
using Microsoft.Extensions.AI;

namespace LogLens.Tests.AI;

/// <summary>The engine choice with fake engines, so it runs without an NPU or GPU.</summary>
public class BackendSelectorTests
{
    [Fact]
    public async Task The_first_engine_that_can_run_is_started()
    {
        var phiSilica = new FakeBackend("Phi Silica");
        var foundry = new FakeBackend("Foundry Local");

        var selection = await BackendSelector.StartFirstAsync([phiSilica, foundry]);

        Assert.Equal("Phi Silica", selection.Session.Description);
        Assert.Empty(selection.Skipped);
        Assert.False(foundry.Started);
    }

    [Fact]
    public async Task An_engine_that_cannot_run_is_skipped_with_its_reason()
    {
        var phiSilica = new FakeBackend("Phi Silica") { CannotRunBecause = "no NPU" };
        var foundry = new FakeBackend("Foundry Local");

        var selection = await BackendSelector.StartFirstAsync([phiSilica, foundry]);

        Assert.Equal("Foundry Local", selection.Session.Description);
        Assert.Equal([new SkippedBackend("Phi Silica", "no NPU")], selection.Skipped);
        Assert.False(phiSilica.Started);
    }

    [Fact]
    public async Task An_engine_whose_check_throws_is_skipped()
    {
        var phiSilica = new FakeBackend("Phi Silica") { CheckThrows = new InvalidOperationException("class not registered") };
        var foundry = new FakeBackend("Foundry Local");

        var selection = await BackendSelector.StartFirstAsync([phiSilica, foundry]);

        Assert.Equal("Foundry Local", selection.Session.Description);
        Assert.Equal([new SkippedBackend("Phi Silica", "class not registered")], selection.Skipped);
    }

    [Fact]
    public async Task An_engine_that_fails_to_start_is_skipped()
    {
        var phiSilica = new FakeBackend("Phi Silica") { StartThrows = new InvalidOperationException("download failed") };
        var foundry = new FakeBackend("Foundry Local");

        var selection = await BackendSelector.StartFirstAsync([phiSilica, foundry]);

        Assert.Equal("Foundry Local", selection.Session.Description);
        Assert.Equal([new SkippedBackend("Phi Silica", "download failed")], selection.Skipped);
    }

    [Fact]
    public async Task When_no_engine_can_run_every_reason_is_listed()
    {
        var phiSilica = new FakeBackend("Phi Silica") { CannotRunBecause = "no NPU" };
        var foundry = new FakeBackend("Foundry Local") { StartThrows = new InvalidOperationException("host crashed") };

        var e = await Assert.ThrowsAsync<NoBackendAvailableException>(() => BackendSelector.StartFirstAsync([phiSilica, foundry]));

        Assert.Equal("No AI engine could be started:\n- Phi Silica: no NPU\n- Foundry Local: host crashed", e.Message);
        Assert.Equal(2, e.Skipped.Count);
    }

    [Fact]
    public async Task Cancelling_stops_without_trying_the_next_engine()
    {
        using var cancel = new CancellationTokenSource();
        var phiSilica = new FakeBackend("Phi Silica") { OnStart = cancel.Cancel };
        var foundry = new FakeBackend("Foundry Local");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => BackendSelector.StartFirstAsync([phiSilica, foundry], cancellationToken: cancel.Token));

        Assert.False(foundry.Started);
    }

    [Fact]
    public async Task An_empty_list_is_refused()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => BackendSelector.StartFirstAsync([]));
    }

    /// <summary>An engine whose answers the test sets.</summary>
    private sealed class FakeBackend(string name) : IExplanationBackend
    {
        public string? CannotRunBecause { get; init; }
        public Exception? CheckThrows { get; init; }
        public Exception? StartThrows { get; init; }

        /// <summary>Runs inside StartAsync, before it finishes; e.g. the user cancelling while it loads.</summary>
        public Action? OnStart { get; init; }

        public bool Started { get; private set; }

        public string Name => name;

        public bool CanRun([NotNullWhen(false)] out string? reason)
        {
            if (CheckThrows is not null)
            {
                throw CheckThrows;
            }

            reason = CannotRunBecause;
            return reason is null;
        }

        public Task<IBackendSession> StartAsync(IProgress<BackendProgress>? progress, CancellationToken cancellationToken)
        {
            Started = true;
            OnStart?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();
            if (StartThrows is not null)
            {
                throw StartThrows;
            }

            return Task.FromResult<IBackendSession>(new FakeSession(name));
        }
    }

    private sealed class FakeSession(string description) : IBackendSession
    {
        public string Description => description;
        public IChatClient ChatClient => throw new NotSupportedException("The selector never asks.");
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
