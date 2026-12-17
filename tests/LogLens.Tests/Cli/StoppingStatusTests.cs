using LogLens.Cli.Analysis;

namespace LogLens.Tests.Cli;

public class StoppingStatusTests
{
    [Fact]
    public void Progress_is_shown_until_ctrl_c_then_only_the_stop_text()
    {
        using var stop = new CancellationTokenSource();
        var shown = new List<string>();
        using var status = new StoppingStatus(shown.Add, stop.Token);

        status.Update("Loading the model");
        stop.Cancel();
        status.Update("Asking the model a test question");

        Assert.Equal(["Loading the model", StoppingStatus.Text], shown);
    }

    [Fact]
    public void A_status_made_after_ctrl_c_shows_the_stop_text_at_once()
    {
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        var shown = new List<string>();

        using var status = new StoppingStatus(shown.Add, stop.Token);
        status.Update("Loading the model");

        Assert.Equal([StoppingStatus.Text], shown);
    }

    [Fact]
    public void Ctrl_c_after_the_status_is_disposed_changes_nothing()
    {
        using var stop = new CancellationTokenSource();
        var shown = new List<string>();
        var status = new StoppingStatus(shown.Add, stop.Token);
        status.Dispose();

        stop.Cancel();

        Assert.Empty(shown);
    }
}
