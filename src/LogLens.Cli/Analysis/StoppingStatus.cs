namespace LogLens.Cli.Analysis;

/// <summary>
/// The spinner text while the model starts. Foundry Local finishes loading a model before it looks at Ctrl+C (about
/// 10 s on this laptop), so the first Ctrl+C says at once that LogLens is stopping; without it, the screen looks hung
/// and the second Ctrl+C, which ends the process at once, is pressed. Progress reported after that is not shown, so
/// the stop text is not overwritten by the step Foundry is finishing.
/// </summary>
internal sealed class StoppingStatus : IDisposable
{
    public const string Text = "Stopping: Foundry Local finishes the current step first. Ctrl+C again quits at once.";

    private readonly Action<string> _update;
    private readonly CancellationTokenRegistration _registration;
    private volatile bool _stopping;

    /// <param name="update">Changes the spinner's text.</param>
    /// <param name="cancellationToken">Cancelled by the first Ctrl+C.</param>
    public StoppingStatus(Action<string> update, CancellationToken cancellationToken)
    {
        _update = update;
        _registration = cancellationToken.Register(() =>
        {
            _stopping = true;
            _update(Text);
        });
    }

    /// <summary>Shows <paramref name="text"/>, unless Ctrl+C was pressed.</summary>
    public void Update(string text)
    {
        if (!_stopping)
        {
            _update(text);
        }
    }

    public void Dispose() => _registration.Dispose();
}
