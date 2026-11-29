using System.Diagnostics;
using System.Threading.Tasks;
using Avalonia.Animation;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Auralita.Core.Domain;
using Auralita.Core.Plex;

namespace Auralita.App;

internal sealed record PlexConnectionResult(
    PlexServerSettings Settings,
    string Token,
    string ClientIdentifier,
    IReadOnlyList<Track> Tracks);

internal sealed class PlexConnectionDialog : Window
{
    private readonly Func<CancellationToken, Task<string>> _getClientIdentifierAsync;
    private readonly IPlexCredentialStore _credentialStore;
    private readonly PlexServerSettings? _savedSettings;
    private readonly string? _savedToken;
    private readonly ListBox _libraries = new()
    {
        MinHeight = 150,
        Background = Brushes.Transparent,
        BorderThickness = new Thickness(0)
    };
    private readonly TextBlock _status = new()
    {
        TextWrapping = TextWrapping.Wrap,
        MinHeight = 24
    };
    private readonly Button _signInButton = new()
    {
        Content = "Sign in with Plex",
        Classes = { "accent" }
    };
    private readonly Button _loadButton = new()
    {
        Content = "Load selected library",
        IsEnabled = false
    };
    private readonly Button _cancelButton = new()
    {
        Content = "Cancel",
        Classes = { "quiet" }
    };
    private readonly List<PlexLibrarySection> _sections = [];
    private readonly Border _dialogSurface = new()
    {
        Background = new SolidColorBrush(Color.Parse("#17151B")),
        Opacity = 0,
        Transitions = new Transitions
        {
            new DoubleTransition
            {
                Property = Visual.OpacityProperty,
                Duration = TimeSpan.FromMilliseconds(140)
            }
        }
    };
    private PlexClient? _client;
    private CancellationTokenSource? _operationCancellation;
    private string? _clientIdentifier;
    private string? _connectedToken;
    private bool _isBusy;
    private bool _isSigningIn;
    private bool _isClosing;
    private bool _allowClose;

    public PlexConnectionDialog(
        PlexServerSettings? settings,
        string? savedToken,
        Func<CancellationToken, Task<string>> getClientIdentifierAsync,
        IPlexCredentialStore credentialStore)
    {
        _savedSettings = settings;
        _savedToken = savedToken;
        _getClientIdentifierAsync = getClientIdentifierAsync;
        _credentialStore = credentialStore;
        Title = "Connect to Plex";
        Width = 560;
        Height = 600;
        MinWidth = 460;
        MinHeight = 540;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _signInButton.Click += (_, _) => _ = SignInAsync();
        _loadButton.Click += (_, _) => _ = LoadSelectedLibraryAsync();
        _cancelButton.Click += (_, _) => _ = CloseAnimatedAsync(null);
        Opened += OnOpened;
        Closing += OnClosing;
        Closed += (_, _) =>
        {
            _operationCancellation?.Cancel();
            _operationCancellation?.Dispose();
            _client?.Dispose();
        };
        Content = CreateContent();
    }

    private Control CreateContent()
    {
        var panel = new StackPanel
        {
            Margin = new Thickness(26),
            Spacing = 14
        };
        panel.Children.Add(new TextBlock
        {
            Text = "Connect to Plex",
            FontSize = 24,
            FontWeight = FontWeight.Bold
        });
        panel.Children.Add(new TextBlock
        {
            Text = "Sign in securely with your Plex account. A browser window will open to approve access.",
            Classes = { "muted" },
            TextWrapping = TextWrapping.Wrap
        });
        panel.Children.Add(_signInButton);
        panel.Children.Add(new TextBlock
        {
            Text = "Music library",
            Classes = { "eyebrow" }
        });
        panel.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.Parse("#17151B")),
            BorderBrush = new SolidColorBrush(Color.Parse("#403A48")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(4),
            Child = _libraries
        });
        panel.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Children = { _cancelButton, _loadButton }
        });
        panel.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.Parse("#2B2731")),
            BorderBrush = new SolidColorBrush(Color.Parse("#403A48")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 10),
            Child = _status
        });

        _dialogSurface.Child = panel;
        return _dialogSurface;
    }

    private async void OnOpened(object? sender, EventArgs e)
    {
        _dialogSurface.Opacity = 1;
        
        if (!string.IsNullOrWhiteSpace(_savedToken))
        {
            // Auto-connect with saved token
            _ = Task.Run(async () =>
            {
                try
                {
                    _operationCancellation?.Dispose();
                    _operationCancellation = new CancellationTokenSource();
                    var cancellationToken = _operationCancellation.Token;
                    await Dispatcher.UIThread.InvokeAsync(() => SetBusy(true, "Preparing Plex connection…"));
                    await GetClientIdentifierAsync(cancellationToken);
                    await FindLibrariesWithTokenAsync(_savedToken, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    await Dispatcher.UIThread.InvokeAsync(() => _status.Text = "Plex discovery was cancelled.");
                }
                catch (Exception exception) when (
                    exception is IOException or
                    UnauthorizedAccessException or
                    InvalidOperationException)
                {
                    await Dispatcher.UIThread.InvokeAsync(() => _status.Text = $"Could not prepare Plex connection: {exception.Message}");
                }
                catch (Exception ex)
                {
                    await Dispatcher.UIThread.InvokeAsync(() => _status.Text = $"Unexpected error: {ex.Message}");
                }
            });
        }
        else
        {
            // No saved token - auto-start sign-in flow for better UX
            _ = Task.Run(async () =>
            {
                try
                {
                    await Dispatcher.UIThread.InvokeAsync(() => SetBusy(true, "Requesting a secure Plex sign-in code…"));
                    await SignInAsync();
                }
                catch (Exception ex)
                {
                    await Dispatcher.UIThread.InvokeAsync(() => _status.Text = $"Unexpected error: {ex.Message}");
                }
            });
        }
    }

    private async Task SignInAsync()
    {
        if (_isSigningIn)
        {
            return;
        }

        _operationCancellation?.Cancel();
        _operationCancellation = new CancellationTokenSource();
        var cancellationToken = _operationCancellation.Token;
        _isSigningIn = true;
        await Dispatcher.UIThread.InvokeAsync(() => SetBusy(true, "Requesting a secure Plex sign-in code…"));
        
        try
        {
            var clientIdentifier = await GetClientIdentifierAsync(cancellationToken);
            using var authenticationClient = new PlexAuthenticationClient(clientIdentifier);
            var pin = await authenticationClient.RequestPinAsync(cancellationToken);
            var authorizationUri = authenticationClient.CreateAuthorizationUri(pin);
            var processStartInfo = new ProcessStartInfo(authorizationUri.AbsoluteUri)
            {
                UseShellExecute = true
            };
            var browser = Process.Start(processStartInfo) ?? throw new InvalidOperationException("Could not open the Plex sign-in page.");
            // Don't dispose the browser process immediately - let it run independently
            
            await Dispatcher.UIThread.InvokeAsync(() => SetBusy(true, "Approve Auralita in the Plex browser window…"));
            var token = await authenticationClient.PollForAuthenticationTokenAsync(
                pin,
                cancellationToken: cancellationToken);
            await Task.Run(() => _credentialStore.SetPlexToken(token), cancellationToken);
            
            _isSigningIn = false;
            await Dispatcher.UIThread.InvokeAsync(() => SetBusy(false));
            await FindLibrariesWithTokenAsync(token, cancellationToken);
        }
        catch (PlexAuthenticationException exception)
        {
            _connectedToken = null;
            var message = await ClearSavedTokenAsync(exception);
            await Dispatcher.UIThread.InvokeAsync(() => _status.Text = message);
        }
        catch (PlexConnectionException exception)
        {
            await Dispatcher.UIThread.InvokeAsync(() => _status.Text = exception.Message);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await Dispatcher.UIThread.InvokeAsync(() => _status.Text = "Plex sign-in was cancelled.");
        }
        catch (Exception exception) when (exception is InvalidOperationException or
                                           System.ComponentModel.Win32Exception or
                                           IOException or
                                           UnauthorizedAccessException)
        {
            await Dispatcher.UIThread.InvokeAsync(() => _status.Text = $"Could not complete Plex sign-in: {exception.Message}");
        }
        finally
        {
            _isSigningIn = false;
            await Dispatcher.UIThread.InvokeAsync(() => SetBusy(false));
        }
    }

    private async Task FindLibrariesWithTokenAsync(
        string token,
        CancellationToken cancellationToken = default)
    {
        if (!cancellationToken.CanBeCanceled)
        {
            _operationCancellation?.Dispose();
            _operationCancellation = new CancellationTokenSource();
        }
        else if (_operationCancellation is null)
        {
            _operationCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        }

        cancellationToken = _operationCancellation.Token;
        await Dispatcher.UIThread.InvokeAsync(() => SetBusy(true, "Finding Plex servers and music libraries…"));
        
        try
        {
            _client?.Dispose();
            var initialSettings = _savedSettings is null
                ? new PlexServerSettings(new Uri("https://app.plex.tv"), string.Empty)
                : _savedSettings with { LibrarySectionKey = string.Empty };
            var clientIdentifier = await GetClientIdentifierAsync(cancellationToken);
            var client = new PlexClient(initialSettings, token, clientIdentifier);
            var sections = await client.GetMusicLibrariesAsync(cancellationToken);
            
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _client = client;
                _connectedToken = token;
                _sections.Clear();
                _sections.AddRange(sections);
                _libraries.ItemsSource = _sections.Select(section => $"{section.Title}  [{section.Key}]").ToArray();
                _libraries.SelectedIndex = _sections.Count == 1 ? 0 : -1;
                _loadButton.IsEnabled = _sections.Count > 0;
                _status.Text = _sections.Count == 0
                    ? "Connected, but no music libraries were found on the available Plex servers."
                    : _sections.Count == 1
                        ? "Music library found. Load it to browse tracks."
                        : $"Found {_sections.Count} music libraries. Select one to continue.";
            });
        }
        catch (PlexAuthenticationException exception)
        {
            _connectedToken = null;
            var message = await ClearSavedTokenAsync(exception);
            await Dispatcher.UIThread.InvokeAsync(() => _status.Text = message);
        }
        catch (PlexConnectionException exception)
        {
            await Dispatcher.UIThread.InvokeAsync(() => _status.Text = exception.Message);
        }
        catch (OperationCanceledException)
        {
            await Dispatcher.UIThread.InvokeAsync(() => _status.Text = "Plex discovery was cancelled.");
        }
        finally
        {
            await Dispatcher.UIThread.InvokeAsync(() => SetBusy(false));
        }
    }

    private async Task LoadSelectedLibraryAsync()
    {
        if (_isBusy || _client is null ||
            _libraries.SelectedIndex < 0 ||
            _libraries.SelectedIndex >= _sections.Count ||
            string.IsNullOrWhiteSpace(_connectedToken))
        {
            await Dispatcher.UIThread.InvokeAsync(() => _status.Text = "Sign in to Plex and select a music library first.");
            return;
        }

        await Dispatcher.UIThread.InvokeAsync(() => SetBusy(true, "Loading tracks…"));
        var cancellationToken = _operationCancellation?.Token ?? CancellationToken.None;
        var section = _sections[_libraries.SelectedIndex];
        
        try
        {
            var tracks = await _client.GetTracksAsync(section.Key, cancellationToken);
            var serverUrl = _client.ResolvedServerUri
                ?? throw new PlexConnectionException("Plex did not resolve an accessible server.");
            var settings = new PlexServerSettings(serverUrl, section.Key);
            var result = new PlexConnectionResult(settings, _connectedToken!, _clientIdentifier!, tracks);
            
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _status.Text = tracks.Count == 0
                    ? "The selected music library is empty."
                    : $"Loaded {tracks.Count} track(s) from {section.Title}.";
            });
            await CloseAnimatedAsync(result);
        }
        catch (PlexAuthenticationException exception)
        {
            _connectedToken = null;
            var message = await ClearSavedTokenAsync(exception);
            await Dispatcher.UIThread.InvokeAsync(() => _status.Text = message);
        }
        catch (PlexConnectionException exception)
        {
            await Dispatcher.UIThread.InvokeAsync(() => _status.Text = exception.Message);
        }
        catch (OperationCanceledException)
        {
            await Dispatcher.UIThread.InvokeAsync(() => _status.Text = "Loading the Plex library was cancelled.");
        }
        finally
        {
            await Dispatcher.UIThread.InvokeAsync(() => SetBusy(false));
        }
    }

    private void SetBusy(bool busy, string? status = null)
    {
        _isBusy = busy || _isSigningIn;
        _signInButton.IsEnabled = !_isSigningIn;
        _loadButton.IsEnabled =
            !_isBusy &&
            _sections.Count > 0 &&
            !string.IsNullOrWhiteSpace(_connectedToken);
        _cancelButton.IsEnabled = true;
        if (status is not null)
        {
            _status.Text = status;
        }
    }

    private async Task<string> GetClientIdentifierAsync(CancellationToken cancellationToken)
    {
        if (_clientIdentifier is not null)
        {
            return _clientIdentifier;
        }

        _clientIdentifier = await _getClientIdentifierAsync(cancellationToken);
        return _clientIdentifier;
    }

    private async Task<string> ClearSavedTokenAsync(PlexAuthenticationException exception)
    {
        try
        {
            await Task.Run(_credentialStore.DeletePlexToken);
            return $"{exception.Message} Sign in with Plex again.";
        }
        catch (InvalidOperationException deletionException)
        {
            return $"{exception.Message} Could not clear the saved Plex sign-in: {deletionException.Message}";
        }
    }

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_allowClose)
        {
            return;
        }

        e.Cancel = true;
        await CloseAnimatedAsync(null);
    }

    private async Task CloseAnimatedAsync(PlexConnectionResult? result)
    {
        if (_isClosing)
        {
            return;
        }

        _isClosing = true;
        _dialogSurface.Opacity = 0;
        await Task.Delay(140);
        _allowClose = true;
        if (result is null)
        {
            Close();
        }
        else
        {
            Close(result);
        }
    }
}
