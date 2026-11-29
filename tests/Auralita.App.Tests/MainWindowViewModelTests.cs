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
}
