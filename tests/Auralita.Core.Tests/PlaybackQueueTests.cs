using Auralita.Core.Domain;
using Auralita.Core.Playback;
using Xunit;

namespace Auralita.Core.Tests;

public sealed class PlaybackQueueTests
{
    [Fact]
    public void EnqueueSelectsFirstEntryAndKeepsItsIdentity()
    {
        var queue = new PlaybackQueue();

        var first = queue.Enqueue(CreateTrack("First"));
        queue.Enqueue(CreateTrack("Second"));

        Assert.Equal(first.Id, queue.Snapshot.CurrentEntryId);
        Assert.Equal(2, queue.Snapshot.Entries.Count);
    }

    [Fact]
    public void MovePreservesCurrentEntry()
    {
        var queue = new PlaybackQueue();
        var first = queue.Enqueue(CreateTrack("First"));
        var second = queue.Enqueue(CreateTrack("Second"));
        var third = queue.Enqueue(CreateTrack("Third"));

        Assert.True(queue.TryMove(third.Id, 0));

        var snapshot = queue.Snapshot;
        Assert.Equal(third.Id, snapshot.Entries[0].Id);
        Assert.Equal(first.Id, snapshot.CurrentEntryId);
        Assert.Equal(second.Id, snapshot.Entries[2].Id);
    }

    [Fact]
    public void RemovingCurrentEntrySelectsTheNextEntry()
    {
        var queue = new PlaybackQueue();
        var first = queue.Enqueue(CreateTrack("First"));
        var second = queue.Enqueue(CreateTrack("Second"));
        queue.Enqueue(CreateTrack("Third"));

        Assert.True(queue.TryRemove(first.Id));

        Assert.Equal(second.Id, queue.Snapshot.CurrentEntryId);
    }

    [Fact]
    public void RemovingLastCurrentEntrySelectsPreviousEntry()
    {
        var queue = new PlaybackQueue();
        queue.Enqueue(CreateTrack("First"));
        var second = queue.Enqueue(CreateTrack("Second"));
        Assert.True(queue.TrySelect(second.Id));

        Assert.True(queue.TryRemove(second.Id));

        Assert.Equal(queue.Snapshot.Entries[0].Id, queue.Snapshot.CurrentEntryId);
    }

    [Fact]
    public void NavigationStopsAtQueueBoundaries()
    {
        var queue = new PlaybackQueue();
        var first = queue.Enqueue(CreateTrack("First"));
        var second = queue.Enqueue(CreateTrack("Second"));

        Assert.False(queue.TrySelectPrevious());
        Assert.True(queue.TrySelectNext());
        Assert.Equal(second.Id, queue.Snapshot.CurrentEntryId);
        Assert.False(queue.TrySelectNext());
        Assert.True(queue.TrySelect(first.Id));
        Assert.False(queue.TrySelectPrevious());
    }

    [Fact]
    public void RepeatOneRepeatsNaturallyButManualNextStillSkips()
    {
        var queue = new PlaybackQueue();
        var first = queue.Enqueue(CreateTrack("First"));
        var second = queue.Enqueue(CreateTrack("Second"));
        queue.SetRepeatMode(RepeatMode.One);

        Assert.True(queue.TrySelectNext(naturalEnd: true));
        Assert.Equal(first.Id, queue.Snapshot.CurrentEntryId);

        Assert.True(queue.TrySelectNext());
        Assert.Equal(second.Id, queue.Snapshot.CurrentEntryId);
    }

    [Fact]
    public void RepeatAllWrapsAtBothQueueBoundaries()
    {
        var queue = new PlaybackQueue();
        var first = queue.Enqueue(CreateTrack("First"));
        var second = queue.Enqueue(CreateTrack("Second"));
        queue.SetRepeatMode(RepeatMode.All);

        Assert.True(queue.TrySelectPrevious());
        Assert.Equal(second.Id, queue.Snapshot.CurrentEntryId);
        Assert.True(queue.TrySelectNext());
        Assert.Equal(first.Id, queue.Snapshot.CurrentEntryId);
    }

    [Fact]
    public void ShuffleVisitsEveryQueuedEntryAndPreviousRestoresHistory()
    {
        var queue = new PlaybackQueue();
        var entries = Enumerable.Range(0, 5)
            .Select(index => queue.Enqueue(CreateTrack($"Track {index}")))
            .ToArray();
        queue.SetShuffle(true);
        var visited = new List<Guid> { entries[0].Id };

        for (var index = 0; index < entries.Length - 1; index++)
        {
            Assert.True(queue.TrySelectNext());
            visited.Add(queue.Snapshot.CurrentEntryId!.Value);
        }

        var previouslyPlayed = visited[^2];
        var current = visited[^1];
        Assert.Equal(entries.Length, visited.Distinct().Count());
        Assert.False(queue.TrySelectNext());
        Assert.True(queue.TrySelectPrevious());
        Assert.Equal(previouslyPlayed, queue.Snapshot.CurrentEntryId);
        Assert.True(queue.TrySelectNext());
        Assert.Equal(current, queue.Snapshot.CurrentEntryId);
    }

    [Fact]
    public void ShuffleRangeEnqueueKeepsAllEntriesInTheUpcomingOrder()
    {
        var queue = new PlaybackQueue();
        queue.SetShuffle(true);
        var tracks = Enumerable.Range(0, 5)
            .Select(index => CreateTrack($"Track {index}"))
            .ToArray();

        queue.EnqueueRange(tracks);

        var visited = new HashSet<Guid> { queue.Snapshot.CurrentEntryId!.Value };
        for (var index = 0; index < tracks.Length - 1; index++)
        {
            Assert.True(queue.TrySelectNext());
            visited.Add(queue.Snapshot.CurrentEntryId!.Value);
        }

        Assert.Equal(tracks.Length, visited.Count);
    }

    [Fact]
    public void NavigationCapabilitiesFollowRepeatModeAndCurrentEntry()
    {
        var queue = new PlaybackQueue();
        var first = queue.Enqueue(CreateTrack("First"));
        queue.Enqueue(CreateTrack("Second"));

        Assert.False(queue.CanSelectPrevious);
        Assert.True(queue.CanSelectNext);
        queue.SetRepeatMode(RepeatMode.All);
        Assert.True(queue.CanSelectPrevious);
        Assert.True(queue.TrySelect(first.Id));
        Assert.True(queue.TrySelectPrevious());
        Assert.True(queue.CanSelectNext);
    }

    [Fact]
    public void MoveRejectsAnIndexOutsideTheQueue()
    {
        var queue = new PlaybackQueue();
        var entry = queue.Enqueue(CreateTrack("First"));

        Assert.Throws<ArgumentOutOfRangeException>(() => queue.TryMove(entry.Id, 1));
    }

    [Fact]
    public void TrackRequiresTitleAndArtist()
    {
        Assert.Throws<ArgumentException>(() => new Track(" ", "Artist"));
        Assert.Throws<ArgumentException>(() => new Track("Title", ""));
    }

    private static Track CreateTrack(string title) => new(title, "Test Artist");
}
