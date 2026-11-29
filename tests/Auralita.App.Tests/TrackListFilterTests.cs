using Auralita.App;
using Auralita.Core.Domain;
using Xunit;

namespace Auralita.App.Tests;

public sealed class TrackListFilterTests
{
    [Fact]
    public void MatchesTextAcrossTrackMetadataIgnoringCase()
    {
        var entry = CreateEntry("Blue Monday", "New Order", "Power, Corruption & Lies", "https://plex.example/track/1");

        Assert.True(TrackListFilter.Matches(entry, "blue", SourceFilter.All));
        Assert.True(TrackListFilter.Matches(entry, "NEW ORDER", SourceFilter.All));
        Assert.True(TrackListFilter.Matches(entry, "corruption", SourceFilter.All));
        Assert.False(TrackListFilter.Matches(entry, "unknown", SourceFilter.All));
    }

    [Fact]
    public void AppliesPlexAndLocalSourceFiltersWithoutChangingTextMatching()
    {
        var plexEntry = CreateEntry("Plex Track", "Artist", "Album", "https://plex.example/track/1");
        var localEntry = CreateEntry("Local Track", "Artist", "Album", "/Music/local.mp3");

        Assert.True(TrackListFilter.Matches(plexEntry, "plex", SourceFilter.Plex));
        Assert.False(TrackListFilter.Matches(localEntry, "local", SourceFilter.Plex));
        Assert.True(TrackListFilter.Matches(localEntry, "local", SourceFilter.Local));
        Assert.False(TrackListFilter.Matches(plexEntry, "local", SourceFilter.Local));
    }

    private static QueueTrackViewModel CreateEntry(
        string title,
        string artist,
        string album,
        string source)
    {
        var sourceUri = source.StartsWith("https://", StringComparison.Ordinal)
            ? new Uri(source)
            : new Uri($"file://{source}");
        return new QueueTrackViewModel(new QueueEntry(
            Guid.NewGuid(),
            new Track(title, artist, sourceUri, album)));
    }
}
