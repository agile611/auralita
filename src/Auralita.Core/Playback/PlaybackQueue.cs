using Auralita.Core.Domain;

namespace Auralita.Core.Playback;

public sealed class PlaybackQueue
{
    private readonly object _gate = new();
    private readonly List<QueueEntry> _entries = [];
    private readonly List<Guid> _shuffleHistory = [];
    private readonly List<Guid> _shuffleUpcoming = [];
    private Guid? _currentEntryId;
    private bool _isShuffle;
    private RepeatMode _repeatMode;

    public QueueSnapshot Snapshot
    {
        get
        {
            lock (_gate)
            {
                return new QueueSnapshot(
                    Array.AsReadOnly(_entries.ToArray()),
                    _currentEntryId);
            }
        }
    }

    public bool IsShuffle
    {
        get
        {
            lock (_gate)
            {
                return _isShuffle;
            }
        }
    }

    public RepeatMode RepeatMode
    {
        get
        {
            lock (_gate)
            {
                return _repeatMode;
            }
        }
    }

    public bool CanSelectNext
    {
        get
        {
            lock (_gate)
            {
                if (_currentEntryId is null)
                {
                    return _entries.Count > 0;
                }

                if (_isShuffle)
                {
                    return _shuffleUpcoming.Count > 0 ||
                           _repeatMode == RepeatMode.All && _entries.Count > 0;
                }

                var currentIndex = FindCurrentIndex();
                return currentIndex >= 0 &&
                       (currentIndex + 1 < _entries.Count ||
                        _repeatMode == RepeatMode.All && _entries.Count > 0);
            }
        }
    }

    public bool CanSelectPrevious
    {
        get
        {
            lock (_gate)
            {
                if (_isShuffle)
                {
                    return _shuffleHistory.Count > 0;
                }

                var currentIndex = FindCurrentIndex();
                return currentIndex > 0 ||
                       currentIndex == 0 &&
                       _repeatMode == RepeatMode.All &&
                       _entries.Count > 1;
            }
        }
    }

    public void SetShuffle(bool isShuffle)
    {
        lock (_gate)
        {
            if (_isShuffle == isShuffle)
            {
                return;
            }

            _isShuffle = isShuffle;
            ResetShuffleState();
        }
    }

    public void SetRepeatMode(RepeatMode repeatMode)
    {
        lock (_gate)
        {
            _repeatMode = repeatMode;
        }
    }

    public QueueEntry Enqueue(Track track)
    {
        ArgumentNullException.ThrowIfNull(track);

        lock (_gate)
        {
            var entry = new QueueEntry(Guid.NewGuid(), track);
            _entries.Add(entry);
            if (_currentEntryId is null)
            {
                _currentEntryId = entry.Id;
            }
            else if (_isShuffle)
            {
                _shuffleUpcoming.Insert(
                    Random.Shared.Next(_shuffleUpcoming.Count + 1),
                    entry.Id);
            }

            return entry;
        }
    }

    public void EnqueueRange(IEnumerable<Track> tracks)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        var newEntries = tracks.Select(track =>
        {
            ArgumentNullException.ThrowIfNull(track);
            return new QueueEntry(Guid.NewGuid(), track);
        }).ToArray();
        if (newEntries.Length == 0)
        {
            return;
        }

        lock (_gate)
        {
            var hadCurrentEntry = _currentEntryId is not null;
            _entries.AddRange(newEntries);
            _currentEntryId ??= newEntries[0].Id;
            if (_isShuffle)
            {
                _shuffleUpcoming.AddRange(
                    newEntries
                        .Skip(hadCurrentEntry ? 0 : 1)
                        .Select(entry => entry.Id));
                ShuffleUpcoming();
            }
        }
    }

    public bool TrySelect(Guid entryId)
    {
        lock (_gate)
        {
            if (_entries.All(entry => entry.Id != entryId))
            {
                return false;
            }

            if (_currentEntryId != entryId)
            {
                _currentEntryId = entryId;
                ResetShuffleState();
            }

            return true;
        }
    }

    public bool TrySelectNext(bool naturalEnd = false)
    {
        lock (_gate)
        {
            if (_entries.Count == 0)
            {
                return false;
            }

            if (_currentEntryId is null)
            {
                _currentEntryId = _entries[0].Id;
                return true;
            }

            if (naturalEnd && _repeatMode == RepeatMode.One)
            {
                return true;
            }

            if (_isShuffle)
            {
                if (_shuffleUpcoming.Count == 0)
                {
                    if (_repeatMode != RepeatMode.All)
                    {
                        return false;
                    }

                    RebuildShuffleUpcoming();
                    if (_shuffleUpcoming.Count == 0)
                    {
                        return true;
                    }
                }

                _shuffleHistory.Add(_currentEntryId.Value);
                _currentEntryId = _shuffleUpcoming[0];
                _shuffleUpcoming.RemoveAt(0);
                return true;
            }

            var currentIndex = FindCurrentIndex();
            if (currentIndex < 0)
            {
                return false;
            }

            if (currentIndex + 1 < _entries.Count)
            {
                _currentEntryId = _entries[currentIndex + 1].Id;
                return true;
            }

            if (_repeatMode == RepeatMode.All)
            {
                _currentEntryId = _entries[0].Id;
                return true;
            }

            return false;
        }
    }

    public bool TrySelectPrevious()
    {
        lock (_gate)
        {
            if (_isShuffle)
            {
                if (_shuffleHistory.Count == 0)
                {
                    return false;
                }

                var currentEntryId = _currentEntryId;
                var previousEntryId = _shuffleHistory[^1];
                _shuffleHistory.RemoveAt(_shuffleHistory.Count - 1);
                if (currentEntryId is { } current)
                {
                    _shuffleUpcoming.Insert(0, current);
                }

                _currentEntryId = previousEntryId;
                return true;
            }

            var currentIndex = FindCurrentIndex();
            if (currentIndex < 0)
            {
                return false;
            }

            if (currentIndex > 0)
            {
                _currentEntryId = _entries[currentIndex - 1].Id;
                return true;
            }

            if (_repeatMode == RepeatMode.All && _entries.Count > 1)
            {
                _currentEntryId = _entries[^1].Id;
                return true;
            }

            return false;
        }
    }

    public bool TryMove(Guid entryId, int destinationIndex)
    {
        lock (_gate)
        {
            if (destinationIndex < 0 || destinationIndex >= _entries.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(destinationIndex));
            }

            var sourceIndex = _entries.FindIndex(entry => entry.Id == entryId);
            if (sourceIndex < 0)
            {
                return false;
            }

            var entry = _entries[sourceIndex];
            _entries.RemoveAt(sourceIndex);
            _entries.Insert(destinationIndex, entry);
            return true;
        }
    }

    public bool TryRemove(Guid entryId)
    {
        lock (_gate)
        {
            var index = _entries.FindIndex(entry => entry.Id == entryId);
            if (index < 0)
            {
                return false;
            }

            var wasCurrent = _currentEntryId == entryId;
            _entries.RemoveAt(index);
            _shuffleHistory.RemoveAll(id => id == entryId);
            _shuffleUpcoming.RemoveAll(id => id == entryId);

            if (wasCurrent)
            {
                _currentEntryId = _entries.Count == 0
                    ? null
                    : _entries[Math.Min(index, _entries.Count - 1)].Id;
                ResetShuffleState();
            }

            return true;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
            _currentEntryId = null;
            ResetShuffleState();
        }
    }

    private void ResetShuffleState()
    {
        _shuffleHistory.Clear();
        _shuffleUpcoming.Clear();
        if (_isShuffle)
        {
            RebuildShuffleUpcoming();
        }
    }

    private void RebuildShuffleUpcoming()
    {
        _shuffleUpcoming.Clear();
        _shuffleUpcoming.AddRange(
            _entries
                .Where(entry => entry.Id != _currentEntryId)
                .Select(entry => entry.Id));
        ShuffleUpcoming();
    }

    private void ShuffleUpcoming()
    {
        var shuffled = _shuffleUpcoming.ToArray();
        Random.Shared.Shuffle(shuffled.AsSpan());
        _shuffleUpcoming.Clear();
        _shuffleUpcoming.AddRange(shuffled);
    }

    private int FindCurrentIndex() =>
        _currentEntryId is Guid currentEntryId
            ? _entries.FindIndex(entry => entry.Id == currentEntryId)
            : -1;
}
