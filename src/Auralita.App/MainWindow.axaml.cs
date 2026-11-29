using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Auralita.Core.Domain;
using Auralita.Core.Playback;
using Auralita.Core.Plex;

namespace Auralita.App;

public partial class MainWindow : Window
{
    private static readonly string[] AudioPatterns =
    [
        "*.mp3", "*.wav", "*.flac", "*.ogg", "*.wma", "*.ape", "*.m4a",
        "*.aac", "*.mp2", "*.amr", "*.mid", "*.midi", "*.m4r", "*.mmf",
        "*.wv", "*.aif", "*.aiff", "*.au", "*.ra", "*.mka", "*.ac3", "*.caf"
    ];

    private readonly PlaybackQueue _queue = new();
    private readonly MacAudioPlaybackService _audioPlayer = new();
    private readonly ResettableObservableCollection<QueueTrackViewModel> _entries = [];
    private readonly ResettableObservableCollection<QueueTrackViewModel> _visibleEntries = [];
    private readonly Dictionary<Guid, QueueTrackViewModel> _entryViewModels = [];
    private readonly DispatcherTimer _playbackTimer = new();
    private readonly DispatcherTimer _filterTimer = new();
    private readonly PlexSettingsStore _plexSettingsStore = new();
    private readonly IPlexCredentialStore _credentialStore = new MacKeychainCredentialStore();
    private readonly PlexArtworkCache _artworkCache = new();
    private readonly CancellationTokenSource _windowCancellation = new();
    private readonly List<PlexClient> _plexClients = [];
    private PlexServerSettings? _plexSettings;
    private PlexClient? _plexClient;
    private Guid? _activeEntryId;
    private DateTimeOffset _streamStartTime;
    private bool _activeTrackIsRemote;
    private bool _isPlaying;
    private bool _isPaused;
    private bool _hasActiveTrack;
    private bool _isUpdatingTrackList;
    private bool _isModalDialogOpen;
    private DateTimeOffset _lastMediaSessionUpdate;
    private MainWindowViewModel? _viewModel;

    public MainWindow()
    {
        InitializeComponent();
        _viewModel = new MainWindowViewModel();
        DataContext = _viewModel;

        // Wire up ViewModel events
        _viewModel.FilterChanged += OnFilterChanged;
        _viewModel.VolumeChanged += OnVolumeChanged;
        _viewModel.MuteChanged += OnMuteChanged;
        _viewModel.ShuffleChanged += OnShuffleChanged;
        _viewModel.RepeatModeChanged += OnRepeatModeChanged;
        _viewModel.PlaySelectedRequested += OnPlaySelectedRequested;
        _viewModel.PauseRequested += OnPauseRequested;
        _viewModel.StopRequested += OnStopRequested;
        _viewModel.PreviousRequested += OnPreviousRequested;
        _viewModel.NextRequested += OnNextRequested;
        _viewModel.AddFilesRequested += OnAddFilesRequested;
        _viewModel.ConnectPlexRequested += OnConnectPlexRequested;
        _viewModel.MoveUpRequested += OnMoveUpRequested;
        _viewModel.MoveDownRequested += OnMoveDownRequested;
        _viewModel.RemoveRequested += OnRemoveRequested;
        _viewModel.SeekRequested += OnSeekRequested;
        _viewModel.SidebarSectionChanged += OnSidebarSectionChanged;
        _viewModel.SourceFilterChanged += OnSourceFilterChanged;
        _viewModel.SelectionChanged += OnViewModelSelectionChanged;

        MacMediaSession.Enable(HandleMediaCommand, HandleMediaSeek);
        TrackList.ItemsSource = _visibleEntries;
        UpNextList.ItemsSource = _entries;
        _playbackTimer.Interval = TimeSpan.FromMilliseconds(160);
        _playbackTimer.Tick += OnPlaybackTimerTick;
        _filterTimer.Interval = TimeSpan.FromMilliseconds(100);
        _filterTimer.Tick += OnFilterTimerTick;
        Closed += OnWindowClosed;
        Opened += OnWindowOpened;
        UpdateQueueChrome();
        UpdatePlaybackControls();
    }

    private void OnMenuOpenClick(object? sender, EventArgs e) =>
        OnAddTracksClick(sender, new RoutedEventArgs());

    private void OnMenuPlayClick(object? sender, EventArgs e) =>
        OnPlayClick(sender, new RoutedEventArgs());

    private void OnMenuStopClick(object? sender, EventArgs e) =>
        OnStopClick(sender, new RoutedEventArgs());

    private void OnMenuPlexClick(object? sender, EventArgs e) =>
        OnPlexClick(sender, new RoutedEventArgs());

    private void OnClearSearchClick(object? sender, RoutedEventArgs e)
    {
        _viewModel!.FilterText = string.Empty;
        SearchBox.Focus();
    }

    private void OnToggleQueueClick(object? sender, EventArgs e) =>
        _viewModel?.ToggleQueueCommand.Execute(null);

    private void OnToggleLyricsClick(object? sender, EventArgs e) =>
        _viewModel?.ToggleLyricsCommand.Execute(null);

    private void OnCloseClick(object? sender, RoutedEventArgs e)
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.Shutdown();
        }
    }

    private void OnMinimizeClick(object? sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void OnZoomClick(object? sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void HandleMediaCommand(int command)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var args = new RoutedEventArgs();
            switch (command)
            {
                case 0:
                    OnPlayClick(this, args);
                    break;
                case 1:
                    OnPauseClick(this, args);
                    break;
                case 2:
                    if (_isPlaying)
                    {
                        OnPauseClick(this, args);
                    }
                    else
                    {
                        OnPlayClick(this, args);
                    }
                    break;
                case 3:
                    NavigateNext();
                    break;
                case 4:
                    NavigatePrevious();
                    break;
            }
        });
    }

    private void HandleMediaSeek(double seconds)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!_hasActiveTrack)
            {
                return;
            }

            try
            {
                _audioPlayer.Seek(TimeSpan.FromSeconds(seconds));
                UpdatePlaybackProgress();
                UpdateMediaSession(_isPlaying ? 1 : 2);
            }
            catch (InvalidOperationException exception)
            {
                _viewModel!.StatusText = $"Could not seek in this track: {exception.Message}";
            }
        });
    }

    private async void OnWindowOpened(object? sender, EventArgs e)
    {
        try
        {
            _plexSettings = await _plexSettingsStore.LoadAsync(_windowCancellation.Token);
            _viewModel!.StatusText = _plexSettings is null
                ? "Open audio files or connect to Plex to add music."
                : "Open audio files or connect to Plex to refresh your music library.";
        }
        catch (Exception exception) when (
            exception is IOException or
            UnauthorizedAccessException or
            InvalidOperationException)
        {
            _viewModel!.StatusText = $"Saved Plex settings unavailable: {exception.Message}";
        }
        catch (OperationCanceledException) when (_windowCancellation.IsCancellationRequested)
        {
        }
    }

    private void OnMenuQuitClick(object? sender, EventArgs e)
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.Shutdown();
        }
    }

    private async void OnPlexClick(object? sender, RoutedEventArgs e)
    {
        if (_isModalDialogOpen)
        {
            return;
        }

        _isModalDialogOpen = true;
        try
        {
            var dialog = new PlexConnectionDialog(
                _plexSettings,
                null,
                _plexSettingsStore.GetOrCreateClientIdentifierAsync,
                _credentialStore);
            var result = await dialog.ShowDialog<PlexConnectionResult?>(this);
            if (result is null)
            {
                return;
            }

            await _plexSettingsStore.SaveAsync(result.Settings, _windowCancellation.Token);
            _plexSettings = result.Settings;
            _ = CreatePlexClient(result.Settings, result.Token, result.ClientIdentifier);
            AddPlexTracks(result.Tracks);
            RefreshQueue();
            _viewModel!.PlexConnected = true;
            _viewModel!.StatusText = result.Tracks.Count == 0
                ? "Connected Plex library is empty."
                : $"Added {result.Tracks.Count} Plex track(s) to the queue.";
        }
        catch (PlexAuthenticationException exception)
        {
            _viewModel!.StatusText = ClearPlexCredentials(exception);
        }
        catch (Exception exception) when (
            exception is IOException or
            UnauthorizedAccessException or
            InvalidOperationException or
            PlexConnectionException or
            DllNotFoundException or
            EntryPointNotFoundException)
        {
            _viewModel!.StatusText = $"Could not connect to Plex: {exception.Message}";
        }
        catch (OperationCanceledException) when (_windowCancellation.IsCancellationRequested)
        {
        }
        finally
        {
            _isModalDialogOpen = false;
        }
    }

    private async void OnAddTracksClick(object? sender, RoutedEventArgs e)
    {
        if (_isModalDialogOpen)
        {
            return;
        }

        _isModalDialogOpen = true;
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(
                new FilePickerOpenOptions
                {
                    Title = "Add audio files",
                    AllowMultiple = true,
                    FileTypeFilter =
                    [
                        new FilePickerFileType("Audio files")
                        {
                            Patterns = AudioPatterns
                        }
                    ]
                });

            // Collect existing source URIs for deduplication
            var existingSources = new HashSet<string>();
            foreach (var entry in _queue.Snapshot.Entries)
            {
                if (entry.Track.Source is { } src)
                {
                    existingSources.Add(src.AbsoluteUri);
                }
            }

            var addedCount = 0;
            foreach (var file in files)
            {
                var path = file.TryGetLocalPath();
                if (path is null)
                {
                    _viewModel!.StatusText = "A selected item is not available as a local file.";
                    continue;
                }

                var fullPath = Path.GetFullPath(path);
                var fileUri = new Uri(fullPath);
                
                // Skip if already in queue
                if (existingSources.Contains(fileUri.AbsoluteUri))
                {
                    continue;
                }

                var title = Path.GetFileNameWithoutExtension(fullPath);
                var track = new Track(title, "Unknown artist", fileUri);
                _queue.Enqueue(track);
                existingSources.Add(fileUri.AbsoluteUri);
                addedCount++;
            }

            RefreshQueue();
            _viewModel!.StatusText = addedCount == 0
                ? "No local audio files were added (duplicates skipped)."
                : $"Added {addedCount} file(s). Select a track and press Play.";
        }
        catch (Exception exception) when (
            exception is IOException or
            UnauthorizedAccessException or
            InvalidOperationException or
            NotSupportedException)
        {
            _viewModel!.StatusText = $"Could not add audio files: {exception.Message}";
        }
        finally
        {
            _isModalDialogOpen = false;
        }
    }

    private void OnMoveUpClick(object? sender, RoutedEventArgs e) =>
        MoveSelected(-1);

    private void OnMoveDownClick(object? sender, RoutedEventArgs e) =>
        MoveSelected(1);

    private void OnPlayClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel?.SelectedTrack is not QueueTrackViewModel selected)
        {
            _viewModel!.StatusText = "Select a track to play.";
            return;
        }

        PlayTrack(selected.Entry);
    }

    private void OnPauseClick(object? sender, RoutedEventArgs e)
    {
        if (!_isPlaying)
        {
            return;
        }

        _audioPlayer.Pause();
        _playbackTimer.Stop();
        _isPlaying = false;
        _isPaused = true;
        _viewModel!.IsPlaying = false;
        _viewModel.IsPaused = true;
        if (_activeEntryId is { } pausedEntryId)
        {
            ReportPlexTimeline(pausedEntryId, "paused");
        }

        UpdateMediaSession(2);
        _viewModel!.StatusText = "Playback paused.";
        UpdatePlaybackControls();
    }

    private void OnStopClick(object? sender, RoutedEventArgs e)
    {
        if (_activeEntryId is { } stoppedEntryId)
        {
            ReportPlexTimeline(stoppedEntryId, "stopped");
        }

        UpdateMediaSession(0);
        MacMediaSession.ClearArtwork();
        _audioPlayer.Stop();
        _playbackTimer.Stop();
        _isPlaying = false;
        _isPaused = false;
        _hasActiveTrack = false;
        _activeEntryId = null;
        _activeTrackIsRemote = false;
        _viewModel!.IsSeeking = false;
        _viewModel.SeekFraction = 0;
        _viewModel.ElapsedTime = TimeSpan.Zero;
        _viewModel.Duration = TimeSpan.Zero;
        _viewModel!.ActiveTrack = null;
        _viewModel!.IsPlaying = false;
        _viewModel!.IsPaused = false;
        _viewModel!.HasActiveTrack = false;
        _viewModel!.StatusText = "Playback stopped.";
        UpdatePlaybackControls();
    }

    private void OnProgressPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!_hasActiveTrack || _audioPlayer.Duration <= TimeSpan.Zero)
        {
            return;
        }

        _viewModel!.IsSeeking = true;
    }

    private void OnProgressPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        CommitSeek();
    }

    private void OnProgressPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (_viewModel!.IsSeeking)
        {
            _viewModel.IsSeeking = false;
            UpdatePlaybackProgress();
        }
    }

    private void OnProgressKeyDown(object? sender, KeyEventArgs e)
    {
        if (_hasActiveTrack &&
            e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown)
        {
            _viewModel!.IsSeeking = true;
        }
    }

    private void OnProgressKeyUp(object? sender, KeyEventArgs e)
    {
        if (_viewModel!.IsSeeking)
        {
            CommitSeek();
        }
    }

    private void CommitSeek()
    {
        if (!_viewModel!.IsSeeking)
        {
            return;
        }

        _viewModel.IsSeeking = false;
        _viewModel.SeekCommand.Execute(_viewModel.SeekFraction);
    }

    private void OnRemoveClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel?.SelectedTrack is not QueueTrackViewModel selected ||
            !_queue.TryRemove(selected.Entry.Id))
        {
            return;
        }

        if (_activeEntryId == selected.Entry.Id)
        {
            OnStopClick(sender, e);
        }

        RefreshQueue();
        _viewModel!.StatusText = $"{_entries.Count} file(s) in queue.";
    }

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingTrackList)
        {
            return;
        }

        _viewModel!.SelectedTrack = TrackList.SelectedItem as QueueTrackViewModel;
        if (_viewModel.SelectedTrack is { } selected)
        {
            LoadArtwork(selected);
        }

        UpdatePlaybackControls();
    }

    private void OnTrackListDoubleTapped(object? sender, RoutedEventArgs e)
    {
        if (_viewModel!.SelectedTrack is { } selected)
        {
            PlayTrack(selected.Entry);
        }
    }

    private void MoveSelected(int offset)
    {
        if (_viewModel?.SelectedTrack is not QueueTrackViewModel selected)
        {
            return;
        }

        var snapshot = _queue.Snapshot;
        var currentIndex = -1;
        for (var index = 0; index < snapshot.Entries.Count; index++)
        {
            if (snapshot.Entries[index].Id == selected.Entry.Id)
            {
                currentIndex = index;
                break;
            }
        }

        var destinationIndex = currentIndex + offset;
        if (currentIndex < 0 ||
            destinationIndex < 0 ||
            destinationIndex >= snapshot.Entries.Count ||
            !_queue.TryMove(selected.Entry.Id, destinationIndex))
        {
            return;
        }

        RefreshQueue();
    }

    private void RefreshQueue()
    {
        var snapshot = _queue.Snapshot;
        var desiredEntries = new List<QueueTrackViewModel>(snapshot.Entries.Count);
        var activeEntryIds = new HashSet<Guid>();
        foreach (var entry in snapshot.Entries)
        {
            if (!_entryViewModels.TryGetValue(entry.Id, out var viewModel))
            {
                viewModel = new QueueTrackViewModel(entry);
                _entryViewModels.Add(entry.Id, viewModel);
            }

            activeEntryIds.Add(entry.Id);
            desiredEntries.Add(viewModel);
        }

        foreach (var entryId in _entryViewModels.Keys
                     .Where(entryId => !activeEntryIds.Contains(entryId))
                     .ToArray())
        {
            _entryViewModels.Remove(entryId);
        }

        _isUpdatingTrackList = true;
        try
        {
            ObservableCollectionReconciler.Reconcile(_entries, desiredEntries);
            _viewModel!.SelectedTrack = desiredEntries
                .FirstOrDefault(entry => entry.Entry.Id == snapshot.CurrentEntryId);
            UpdateVisibleEntriesCore();
        }
        finally
        {
            _isUpdatingTrackList = false;
        }

        if (_viewModel!.SelectedTrack is { } selectedViewModel)
        {
            LoadArtwork(selectedViewModel);
        }

        UpdateQueueChrome();
        UpdatePlaybackControls();
    }

    private void SelectQueueEntry(Guid entryId)
    {
        _queue.TrySelect(entryId);
        _isUpdatingTrackList = true;
        try
        {
            _viewModel!.SelectedTrack = _entryViewModels.GetValueOrDefault(entryId);
            var selectedTrack = _viewModel.SelectedTrack;
            TrackList.SelectedItem = selectedTrack is not null && _visibleEntries.Contains(selectedTrack)
                ? selectedTrack
                : null;
        }
        finally
        {
            _isUpdatingTrackList = false;
        }

        if (_viewModel!.SelectedTrack is { } selectedViewModel)
        {
            LoadArtwork(selectedViewModel);
        }

        UpdateQueueChrome();
        UpdatePlaybackControls();
    }

    private void PlayTrack(QueueEntry entry, bool startPaused = false)
    {
        try
        {
            if (_isPaused && _activeEntryId == entry.Id && !startPaused)
            {
                _audioPlayer.Resume();
                _streamStartTime = DateTimeOffset.UtcNow;
            }
            else
            {
                if (_hasActiveTrack &&
                    _activeEntryId is { } previousEntryId &&
                    previousEntryId != entry.Id)
                {
                    ReportPlexTimeline(previousEntryId, "stopped");
                }

                _audioPlayer.Play(entry.Track);
                if (startPaused)
                {
                    _audioPlayer.Pause();
                }

                _queue.TrySelect(entry.Id);
                _activeEntryId = entry.Id;
                _activeTrackIsRemote = entry.Track.Source?.Scheme is "http" or "https";
                _streamStartTime = DateTimeOffset.UtcNow;
            }

            _isPlaying = !startPaused;
            _isPaused = startPaused;
            _hasActiveTrack = true;
            ReportPlexTimeline(entry.Id, startPaused ? "paused" : "playing");
            _viewModel!.ActiveTrack = _entryViewModels.GetValueOrDefault(entry.Id);
            _viewModel!.IsPlaying = !startPaused;
            _viewModel!.IsPaused = startPaused;
            _viewModel!.HasActiveTrack = true;
            if (_entryViewModels.TryGetValue(entry.Id, out var activeViewModel))
            {
                LoadArtwork(activeViewModel);
            }

            _viewModel!.StatusText = startPaused
                ? $"Paused {entry.Track.Title}."
                : $"Playing {entry.Track.Title}.";
            UpdateMediaSession(startPaused ? 2 : 1);
            UpdateMediaSessionArtwork();
            if (startPaused)
            {
                _playbackTimer.Stop();
            }
            else
            {
                _playbackTimer.Start();
            }

            UpdatePlaybackProgress();
            UpdatePlaybackControls();
        }
        catch (Exception exception) when (
            exception is IOException or
            UnauthorizedAccessException or
            InvalidOperationException or
            NotSupportedException or
            DllNotFoundException or
            EntryPointNotFoundException)
        {
            _viewModel!.StatusText = $"Could not play {entry.Track.Title}: {exception.Message}";
            UpdatePlaybackControls();
        }
    }

    private void OnPlaybackTimerTick(object? sender, EventArgs e)
    {
        try
        {
            if (_audioPlayer.IsPlaying)
            {
                if (_activeTrackIsRemote &&
                    _audioPlayer.Duration <= TimeSpan.Zero &&
                    DateTimeOffset.UtcNow - _streamStartTime > TimeSpan.FromSeconds(30))
                {
                    throw new InvalidOperationException("The Plex stream timed out while loading.");
                }

                UpdatePlaybackProgress();
                if (DateTimeOffset.UtcNow - _lastMediaSessionUpdate >= TimeSpan.FromSeconds(1))
                {
                    UpdateMediaSession(1);
                    _lastMediaSessionUpdate = DateTimeOffset.UtcNow;
                }

                return;
            }
        }
        catch (InvalidOperationException exception)
        {
            _playbackTimer.Stop();
            _audioPlayer.Stop();
            _isPlaying = false;
            _isPaused = false;
            _hasActiveTrack = false;
            _activeEntryId = null;
            _activeTrackIsRemote = false;
            _viewModel!.ActiveTrack = null;
            _viewModel.IsPlaying = false;
            _viewModel.IsPaused = false;
            _viewModel.HasActiveTrack = false;
            _viewModel.IsSeeking = false;
            _viewModel.SeekFraction = 0;
            _viewModel.ElapsedTime = TimeSpan.Zero;
            _viewModel.Duration = TimeSpan.Zero;
            _viewModel!.StatusText = $"Playback failed: {exception.Message}";
            UpdatePlaybackControls();
            return;
        }

        if (_queue.TrySelectNext(naturalEnd: true))
        {
            var nextEntryId = _queue.Snapshot.CurrentEntryId;
            if (nextEntryId is { } entryId)
            {
                SelectQueueEntry(entryId);

                if (_entryViewModels.TryGetValue(entryId, out var nextTrack))
                {
                    PlayTrack(nextTrack.Entry);
                    return;
                }
            }
        }

        _playbackTimer.Stop();
        _isPlaying = false;
        _isPaused = false;
        _hasActiveTrack = false;
        _activeEntryId = null;
        _activeTrackIsRemote = false;
        _viewModel!.IsSeeking = false;
        _viewModel.SeekFraction = 0;
        _viewModel.ElapsedTime = TimeSpan.Zero;
        _viewModel.Duration = TimeSpan.Zero;
        _viewModel!.ActiveTrack = null;
        _viewModel.IsPlaying = false;
        _viewModel.IsPaused = false;
        _viewModel.HasActiveTrack = false;
        _viewModel!.StatusText = "Playback finished.";
        UpdatePlaybackProgress();
        UpdatePlaybackControls();
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _playbackTimer.Stop();
        _filterTimer.Stop();
        _windowCancellation.Cancel();
        _audioPlayer.Dispose();
        _artworkCache.Dispose();
        foreach (var client in _plexClients)
        {
            client.Dispose();
        }

        _windowCancellation.Dispose();
    }

    // ViewModel Event Handlers
    private void OnFilterChanged(object? sender, EventArgs e)
    {
        _filterTimer.Stop();
        _filterTimer.Start();
    }

    private void OnFilterTimerTick(object? sender, EventArgs e)
    {
        _filterTimer.Stop();
        UpdateVisibleEntries();
    }

    private void OnVolumeChanged(object? sender, double volume)
    {
        // Volume control would be implemented in audio player
    }

    private void OnMuteChanged(object? sender, bool isMuted)
    {
        // Mute control would be implemented in audio player
    }

    private void OnShuffleChanged(object? sender, bool isShuffle)
    {
        _queue.SetShuffle(isShuffle);
        UpdatePlaybackControls();
    }

    private void OnRepeatModeChanged(object? sender, RepeatMode repeatMode)
    {
        _queue.SetRepeatMode(repeatMode);
        UpdatePlaybackControls();
    }

    private void OnPlaySelectedRequested(object? sender, EventArgs e)
    {
        if (_viewModel?.SelectedTrack is QueueTrackViewModel selected)
        {
            PlayTrack(selected.Entry);
        }
    }

    private void OnPauseRequested(object? sender, EventArgs e)
    {
        OnPauseClick(this, new RoutedEventArgs());
    }

    private void OnStopRequested(object? sender, EventArgs e)
    {
        OnStopClick(this, new RoutedEventArgs());
    }

    private void OnPreviousRequested(object? sender, EventArgs e)
    {
        NavigatePrevious();
    }

    private void OnNextRequested(object? sender, EventArgs e)
    {
        NavigateNext();
    }

    private void OnAddFilesRequested(object? sender, EventArgs e)
    {
        OnAddTracksClick(this, new RoutedEventArgs());
    }

    private void OnConnectPlexRequested(object? sender, EventArgs e)
    {
        OnPlexClick(this, new RoutedEventArgs());
    }

    private void OnMoveUpRequested(object? sender, EventArgs e)
    {
        MoveSelected(-1);
    }

    private void OnMoveDownRequested(object? sender, EventArgs e)
    {
        MoveSelected(1);
    }

    private void OnRemoveRequested(object? sender, EventArgs e)
    {
        OnRemoveClick(this, new RoutedEventArgs());
    }

    private void OnSeekRequested(object? sender, double fraction)
    {
        if (!_hasActiveTrack || _audioPlayer.Duration <= TimeSpan.Zero)
        {
            return;
        }

        try
        {
            var safeFraction = Math.Clamp(fraction, 0, 1);
            _audioPlayer.Seek(TimeSpan.FromTicks((long)(_audioPlayer.Duration.Ticks * safeFraction)));
            UpdatePlaybackProgress();
            UpdateMediaSession(_isPlaying ? 1 : 2);
        }
        catch (InvalidOperationException exception)
        {
            _viewModel!.StatusText = $"Could not seek in this track: {exception.Message}";
        }
    }

    private void OnSidebarSectionChanged(object? sender, SidebarSection section)
    {
        // Update section title
        if (this.FindControl<TextBlock>("SectionTitle") is { } sectionTitle)
        {
            sectionTitle.Text = section switch
            {
                SidebarSection.Queue => "Queue",
                SidebarSection.Tracks => "Tracks",
                SidebarSection.Albums => "Albums",
                SidebarSection.Artists => "Artists",
                _ => "Queue"
            };
        }
    }

    private void OnSourceFilterChanged(object? sender, SourceFilter filter)
    {
        _filterTimer.Stop();
        UpdateVisibleEntries();
    }

    private void OnViewModelSelectionChanged(object? sender, EventArgs e)
    {
        UpdatePlaybackControls();
    }

    private void UpdatePlaybackControls()
    {
        _viewModel!.UpdateQueueCount(_entries.Count);
        var selectedQueueIndex = _viewModel.SelectedTrack is { } selectedTrack
            ? _entries.IndexOf(selectedTrack)
            : -1;
        _viewModel.UpdateSelectedTrackCapabilities(selectedQueueIndex);
        _viewModel.SetNavigationCapabilities(
            _hasActiveTrack || _queue.CanSelectPrevious,
            _queue.CanSelectNext);

        // Update command states
        ((RelayCommand)_viewModel.PlaySelectedCommand).RaiseCanExecuteChanged();
        ((RelayCommand)_viewModel.PauseCommand).RaiseCanExecuteChanged();
        ((RelayCommand)_viewModel.StopCommand).RaiseCanExecuteChanged();
        ((RelayCommand)_viewModel.PreviousCommand).RaiseCanExecuteChanged();
        ((RelayCommand)_viewModel.NextCommand).RaiseCanExecuteChanged();
        ((RelayCommand)_viewModel.MoveUpCommand).RaiseCanExecuteChanged();
        ((RelayCommand)_viewModel.MoveDownCommand).RaiseCanExecuteChanged();
        ((RelayCommand)_viewModel.RemoveCommand).RaiseCanExecuteChanged();
        ((RelayCommand)_viewModel.ShuffleCommand).RaiseCanExecuteChanged();
        ((RelayCommand)_viewModel.RepeatCommand).RaiseCanExecuteChanged();
        ((RelayCommand)_viewModel.ToggleQueueCommand).RaiseCanExecuteChanged();
    }

    private void UpdatePlaybackProgress()
    {
        var duration = _audioPlayer.Duration;
        if (duration <= TimeSpan.Zero)
        {
            // Batch updates to avoid multiple PropertyChanged notifications
            _viewModel!.UpdatePlaybackProgressBatch(TimeSpan.Zero, TimeSpan.Zero, 0, false);
            return;
        }

        var position = _audioPlayer.CurrentTime;
        var seekFraction = _viewModel!.IsSeeking ? _viewModel.SeekFraction : Math.Clamp(position.TotalSeconds / duration.TotalSeconds, 0, 1);
        _viewModel.UpdatePlaybackProgressBatch(position, duration, seekFraction, true);
    }

    private void NavigatePrevious()
    {
        // If we're more than 3 seconds into the track, seek to start
        if (_hasActiveTrack && _audioPlayer.CurrentTime > TimeSpan.FromSeconds(3))
        {
            OnSeekRequested(this, 0);
            return;
        }

        // Otherwise, try to go to previous track
        var hadActiveTrack = _hasActiveTrack;
        var wasPaused = _isPaused;
        if (!_queue.TrySelectPrevious() ||
            _queue.Snapshot.CurrentEntryId is not { } previousEntryId)
        {
            // No previous track available
            // If repeat all is on and we have tracks, try to go to last track
            if (_hasActiveTrack && _queue.RepeatMode == RepeatMode.All && _queue.Snapshot.Entries.Count > 0)
            {
                var lastEntryId = _queue.Snapshot.Entries[^1].Id;
                if (_queue.TrySelect(lastEntryId))
                {
                    SelectQueueEntry(lastEntryId);
                    if (_entryViewModels.TryGetValue(lastEntryId, out var lastEntry))
                    {
                        PlayTrack(lastEntry.Entry, wasPaused);
                    }
                    return;
                }
            }
            // If we have an active track but no previous, seek to start
            if (_hasActiveTrack)
            {
                OnSeekRequested(this, 0);
            }
            else
            {
                _viewModel!.StatusText = "No previous track available.";
            }
            return;
        }

        SelectQueueEntry(previousEntryId);
        if (hadActiveTrack && _entryViewModels.TryGetValue(previousEntryId, out var previousEntry))
        {
            PlayTrack(previousEntry.Entry, wasPaused);
        }
    }

    private void NavigateNext()
    {
        var hadActiveTrack = _hasActiveTrack;
        var wasPaused = _isPaused;
        if (!_queue.TrySelectNext() ||
            _queue.Snapshot.CurrentEntryId is not { } nextEntryId)
        {
            // No next track available - if repeat all is on and we have tracks, TrySelectNext should have looped
            // If we're here, either queue is empty or repeat is off at end of queue
            if (_hasActiveTrack && _queue.RepeatMode == RepeatMode.All && _queue.Snapshot.Entries.Count > 0)
            {
                // Try to select first track explicitly
                var firstEntryId = _queue.Snapshot.Entries[0].Id;
                if (_queue.TrySelect(firstEntryId))
                {
                    SelectQueueEntry(firstEntryId);
                    if (_entryViewModels.TryGetValue(firstEntryId, out var firstEntry))
                    {
                        PlayTrack(firstEntry.Entry, wasPaused);
                    }
                    return;
                }
            }
            _viewModel!.StatusText = "No next track available.";
            return;
        }

        SelectQueueEntry(nextEntryId);
        if (hadActiveTrack && _entryViewModels.TryGetValue(nextEntryId, out var nextEntry))
        {
            PlayTrack(nextEntry.Entry, wasPaused);
        }
    }

    private void UpdateQueueChrome()
    {
        if (this.FindControl<StackPanel>("EmptyStatePanel") is { } emptyPanel)
        {
            emptyPanel.IsVisible = _entries.Count == 0;
        }
        if (this.FindControl<StackPanel>("NoMatchesPanel") is { } noMatchesPanel)
        {
            noMatchesPanel.IsVisible = _entries.Count > 0 && _visibleEntries.Count == 0;
        }

        TrackList.IsVisible = _visibleEntries.Count > 0;
    }

    private void UpdateVisibleEntries()
    {
        _isUpdatingTrackList = true;
        try
        {
            UpdateVisibleEntriesCore();
        }
        finally
        {
            _isUpdatingTrackList = false;
        }

        UpdateQueueChrome();
    }

    private void UpdateVisibleEntriesCore()
    {
        var filterText = _viewModel!.FilterText.Trim();
        var sourceFilter = _viewModel.ActiveSourceFilter;
        
        // Build filtered list without ToArray allocation
        var filteredEntries = new List<QueueTrackViewModel>();
        foreach (var entry in _entries)
        {
            if (TrackListFilter.Matches(entry, filterText, sourceFilter))
            {
                filteredEntries.Add(entry);
            }
        }

        // Incremental update: only replace if actually different
        if (_visibleEntries.Count != filteredEntries.Count)
        {
            _visibleEntries.ReplaceAll(filteredEntries);
        }
        else
        {
            var different = false;
            for (int i = 0; i < _visibleEntries.Count; i++)
            {
                if (_visibleEntries[i] != filteredEntries[i])
                {
                    different = true;
                    break;
                }
            }
            if (different)
            {
                _visibleEntries.ReplaceAll(filteredEntries);
            }
        }
        
        var selectedTrack = _viewModel.SelectedTrack;
        TrackList.SelectedItem = selectedTrack is not null &&
                                 filteredEntries.Contains(selectedTrack)
            ? selectedTrack
            : null;
    }

    private PlexClient CreatePlexClient(
        PlexServerSettings settings,
        string token,
        string clientIdentifier)
    {
        var client = new PlexClient(settings, token, clientIdentifier);
        _plexClients.Add(client);
        _plexClient = client;
        return client;
    }

    private void AddPlexTracks(IReadOnlyList<Track> tracks)
    {
        // Deduplicate by PlexRatingKey (for Plex tracks) or Source URI (for local tracks)
        var existingRatingKeys = new HashSet<string>();
        var existingSources = new HashSet<string>();
        
        foreach (var entry in _queue.Snapshot.Entries)
        {
            if (entry.Track.PlexRatingKey is { } rk)
            {
                existingRatingKeys.Add(rk);
            }
            if (entry.Track.Source is { } src)
            {
                existingSources.Add(src.AbsoluteUri);
            }
        }

        var newTracks = new List<Track>();
        foreach (var track in tracks)
        {
            bool isDuplicate = false;
            if (track.PlexRatingKey is { } rk && existingRatingKeys.Contains(rk))
            {
                isDuplicate = true;
            }
            else if (track.Source is { } src && existingSources.Contains(src.AbsoluteUri))
            {
                isDuplicate = true;
            }

            if (!isDuplicate)
            {
                newTracks.Add(track);
                if (track.PlexRatingKey is { } rk2)
                {
                    existingRatingKeys.Add(rk2);
                }
                if (track.Source is { } src2)
                {
                    existingSources.Add(src2.AbsoluteUri);
                }
            }
        }

        if (newTracks.Count > 0)
        {
            _queue.EnqueueRange(newTracks);
        }
    }

    private void LoadArtwork(QueueTrackViewModel viewModel)
    {
        if (viewModel.Entry.Track.ArtworkUri is not { } artworkUri ||
            _plexClient is null ||
            viewModel.Artwork is not null)
        {
            return;
        }

        _ = LoadArtworkAsync(viewModel, _plexClient, artworkUri);
    }

    private async Task LoadArtworkAsync(
        QueueTrackViewModel viewModel,
        PlexClient client,
        Uri artworkUri)
    {
        try
        {
            var artwork = await _artworkCache.GetAsync(
                client,
                artworkUri,
                _windowCancellation.Token);
            if (artwork is null || _windowCancellation.IsCancellationRequested)
            {
                return;
            }

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                viewModel.Artwork = artwork;
                if (_activeEntryId == viewModel.Entry.Id)
                {
                    UpdateMediaSessionArtwork();
                }
            });
        }
        catch (OperationCanceledException) when (_windowCancellation.IsCancellationRequested)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (PlexAuthenticationException exception)
        {
            var message = ClearPlexCredentials(exception);
            await Dispatcher.UIThread.InvokeAsync(() => _viewModel!.StatusText = message);
        }
        catch (PlexConnectionException exception)
        {
            await Dispatcher.UIThread.InvokeAsync(
                () => _viewModel!.StatusText = $"Could not load Plex artwork: {exception.Message}");
        }
    }

    private void UpdateMediaSessionArtwork()
    {
        if (_activeEntryId is null ||
            !_entryViewModels.TryGetValue(_activeEntryId.Value, out var viewModel) ||
            viewModel.Artwork is not { } artwork)
        {
            MacMediaSession.ClearArtwork();
            return;
        }

        using var stream = new MemoryStream();
        artwork.Save(stream, PngBitmapEncoderOptions.Default);
        MacMediaSession.SetArtwork(stream.ToArray());
    }

    private void UpdateMediaSession(int state)
    {
        if (_activeEntryId is null ||
            !_entryViewModels.TryGetValue(_activeEntryId.Value, out var viewModel))
        {
            return;
        }

        var track = viewModel.Entry.Track;
        var duration = (track.Duration ?? _audioPlayer.Duration).TotalSeconds;
        MacMediaSession.UpdateNowPlaying(
            track.Title,
            track.Artist,
            track.Album,
            duration,
            _audioPlayer.CurrentTime.TotalSeconds,
            state);
    }

    private void ReportPlexTimeline(Guid entryId, string state)
    {
        if (_plexClient is null ||
            !_entryViewModels.TryGetValue(entryId, out var viewModel) ||
            string.IsNullOrWhiteSpace(viewModel.Entry.Track.PlexRatingKey))
        {
            return;
        }

        var duration = viewModel.Entry.Track.Duration ?? _audioPlayer.Duration;
        _ = ReportPlexTimelineAsync(
            _plexClient,
            viewModel.Entry.Track.PlexRatingKey,
            state,
            _audioPlayer.CurrentTime,
            duration);
    }

    private async Task ReportPlexTimelineAsync(
        PlexClient client,
        string ratingKey,
        string state,
        TimeSpan position,
        TimeSpan duration)
    {
        try
        {
            await client.ReportTimelineAsync(
                ratingKey,
                state,
                position,
                duration,
                _windowCancellation.Token);
        }
        catch (PlexAuthenticationException exception)
        {
            var message = ClearPlexCredentials(exception);
            await Dispatcher.UIThread.InvokeAsync(() => _viewModel!.StatusText = message);
        }
        catch (PlexConnectionException)
        {
        }
        catch (OperationCanceledException) when (_windowCancellation.IsCancellationRequested)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private string ClearPlexCredentials(PlexAuthenticationException exception)
    {
        _viewModel!.PlexConnected = false;
        try
        {
            _credentialStore.DeletePlexToken();
            return $"{exception.Message} Sign in to Plex again.";
        }
        catch (InvalidOperationException deletionException)
        {
            return $"{exception.Message} Could not clear the saved Plex sign-in: {deletionException.Message}";
        }
    }
}
