using Tagr.Core.Audio;

namespace Tagr.Core.Tests;

public class AnalysisJobsTests
{
    [Fact]
    public void Analysing_a_few_songs_after_stopping_the_library_does_only_those()
    {
        var jobs = new AnalysisJobs();
        var done = new HashSet<string> { "a" };
        jobs.Start(["a", "b", "c", "d"]);
        jobs.Stop(done.Contains);

        var run = jobs.Start(["x"]);

        Assert.Equal(new[] { "x" }, run);
        Assert.True(jobs.CanResume(done.Contains)); // the library run is still there to resume
    }

    [Fact]
    public void Resume_carries_on_only_what_the_stopped_run_had_left()
    {
        var jobs = new AnalysisJobs();
        var done = new HashSet<string> { "a", "b" };
        jobs.Start(["a", "b", "c", "d"]);
        jobs.Stop(done.Contains);
        jobs.Start(["x"]);
        jobs.Finish();

        Assert.Equal(new[] { "c", "d" }, jobs.Resume());
        Assert.False(jobs.CanResume(done.Contains));
    }

    [Fact]
    public void Songs_added_while_running_join_the_run()
    {
        var jobs = new AnalysisJobs();
        jobs.Start(["a", "b"]);

        Assert.Equal(new[] { "c" }, jobs.Add(["b", "c"]));
        Assert.Equal(new[] { "a", "b", "c" }, jobs.Current);
    }
}
