namespace Auralita.App;

internal static class TrackListFilter
{
    public static bool Matches(
        QueueTrackViewModel entry,
        string filterText,
        SourceFilter sourceFilter)
    {
        var sourceMatches = sourceFilter switch
        {
            SourceFilter.Plex => entry.Entry.Track.Source?.Scheme is "http" or "https",
            SourceFilter.Local => entry.Entry.Track.Source?.IsFile == true,
            _ => true
        };
        if (!sourceMatches)
        {
            return false;
        }

        return filterText.Length == 0 ||
               entry.Title.Contains(filterText, StringComparison.OrdinalIgnoreCase) ||
               entry.Artist.Contains(filterText, StringComparison.OrdinalIgnoreCase) ||
               entry.Album.Contains(filterText, StringComparison.OrdinalIgnoreCase);
    }
}
