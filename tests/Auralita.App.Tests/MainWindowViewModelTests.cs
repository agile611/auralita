using Auralita.App;
using Xunit;

namespace Auralita.App.Tests;

public sealed class MainWindowViewModelTests
{
    [Fact]
    public void PlexConnectionStateNotifiesOnlyWhenItChanges()
    {
        var viewModel = new MainWindowViewModel();
        var changedProperties = new List<string?>();
        viewModel.PropertyChanged += (_, eventArgs) => changedProperties.Add(eventArgs.PropertyName);

        viewModel.PlexConnected = true;
        viewModel.PlexConnected = true;

        Assert.True(viewModel.PlexConnected);
        Assert.Equal(new[] { nameof(viewModel.PlexConnected) }, changedProperties);
    }

    [Fact]
    public void NavigationCommandsUseQueueProvidedCapabilities()
    {
        var viewModel = new MainWindowViewModel();
        var previousRequests = 0;
        var nextRequests = 0;
        viewModel.PreviousRequested += (_, _) => previousRequests++;
        viewModel.NextRequested += (_, _) => nextRequests++;

        viewModel.SetNavigationCapabilities(canNavigatePrevious: true, canNavigateNext: false);

        Assert.True(viewModel.PreviousCommand.CanExecute(null));
        Assert.False(viewModel.NextCommand.CanExecute(null));
        viewModel.PreviousCommand.Execute(null);

        Assert.Equal(1, previousRequests);
        Assert.Equal(0, nextRequests);
    }

    [Fact]
    public void PlayerPanelCommandsSelectOneVisiblePanel()
    {
        var viewModel = new MainWindowViewModel();

        Assert.True(viewModel.IsNowPlayingVisible);

        viewModel.ShowQueueCommand.Execute(null);
        Assert.True(viewModel.IsQueueVisible);
        Assert.False(viewModel.IsNowPlayingVisible);

        viewModel.ShowLyricsCommand.Execute(null);
        Assert.True(viewModel.IsLyricsVisible);
        Assert.False(viewModel.IsQueueVisible);

        viewModel.ShowNowPlayingCommand.Execute(null);
        Assert.True(viewModel.IsNowPlayingVisible);
        Assert.False(viewModel.IsLyricsVisible);
    }

    [Fact]
    public void SeekFractionIsClamped()
    {
        var viewModel = new MainWindowViewModel
        {
            SeekFraction = 1.5
        };

        Assert.Equal(1, viewModel.SeekFraction);

        viewModel.SeekFraction = -0.5;

        Assert.Equal(0, viewModel.SeekFraction);
    }

    [Fact]
    public void SeekingRequiresAnActiveTrackWithKnownDuration()
    {
        var viewModel = new MainWindowViewModel();

        viewModel.HasActiveTrack = true;
        Assert.False(viewModel.CanSeek);

        viewModel.Duration = TimeSpan.FromMinutes(3);
        Assert.True(viewModel.CanSeek);

        viewModel.HasActiveTrack = false;
        Assert.False(viewModel.CanSeek);
    }
}
