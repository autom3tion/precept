using Precept.Dashboard;

namespace Precept.Tests;

[TestSuite("Watch board")]
[TestCategory("unit")]
public class WatchBoardTests
{
    private static readonly WatchKey Key = new("run", "a", "");
    private static readonly Guid PageOne = Guid.NewGuid();
    private static readonly Guid PageTwo = Guid.NewGuid();

    [Test("The first watch reaches the run; the same watch again does not")]
    public void FirstWatchChanges()
    {
        var board = new WatchBoard();

        Check.Equal(new WatchChange(Key, "thumb"), board.Set(PageOne, Key, "thumb").Single(), "the run is told");
        Check.Equal(0, board.Set(PageOne, Key, "thumb").Count, "and not told twice");
    }

    [Test("The run streams the closest any page is watching")]
    public void HighestModeWins()
    {
        var board = new WatchBoard();
        board.Set(PageOne, Key, "thumb");

        Check.Equal(new WatchChange(Key, "full"), board.Set(PageTwo, Key, "full").Single(), "full beats thumb");
        Check.Equal(new WatchChange(Key, "thumb"), board.Clear(PageTwo).Single(), "back to thumb when the full page leaves");
        Check.Equal(new WatchChange(Key, null), board.Clear(PageOne).Single(), "and stopped when nobody watches");
    }

    [Test("A page stepping down does not step down a session another page watches closely")]
    public void OtherPageKeepsFull()
    {
        var board = new WatchBoard();
        board.Set(PageOne, Key, "full");
        board.Set(PageTwo, Key, "full");

        Check.Equal(0, board.Set(PageOne, Key, null).Count, "page two still watches in full");
        Check.Equal(new[] { PageTwo }, board.Watchers(Key).ToArray(), "and is the only one sent frames");
    }

    [Test("An unknown mode is ignored")]
    public void UnknownModeIgnored()
    {
        var board = new WatchBoard();

        Check.Equal(0, board.Set(PageOne, Key, "cinema").Count, "nothing to tell the run");
        Check.Equal(0, board.Watchers(Key).Count, "and nobody is watching");
    }

    [Test("A page cannot hold more than its share of watches")]
    public void WatchCap()
    {
        var board = new WatchBoard();
        for (var i = 0; i < WatchBoard.MaxWatchesPerPage; i++)
        {
            board.Set(PageOne, new WatchKey("run", $"t{i}", ""), "thumb");
        }

        Check.Equal(0, board.Set(PageOne, new WatchKey("run", "one-too-many", ""), "thumb").Count, "a runaway page cannot make every test stream");
    }

    [Test("A reconnecting run is sent what is watched in it, and only that")]
    public void ForRunListsCurrent()
    {
        var board = new WatchBoard();
        board.Set(PageOne, Key, "thumb");
        board.Set(PageTwo, Key, "full");
        board.Set(PageOne, new WatchKey("other-run", "a", ""), "thumb");

        Check.Equal((Key, "full"), board.ForRun("run").Single(), "the effective mode for this run's sessions");
    }
}
