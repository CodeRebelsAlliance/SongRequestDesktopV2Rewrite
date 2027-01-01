using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Controls.Shapes;
using SongRequestDesktopV2Rewrite;

namespace SongRequest.Mobile;

/// <summary>
/// The mobile shell: one <see cref="HybridWebView"/> per UI page, a native tab
/// bar, and the host side of the JSON bridge the web UI already speaks.
///
/// The tabs depend on the <b>operating mode</b> chosen at startup (see
/// <see cref="ConfigureMode"/>): music mode gets Home/Library/Stage, the
/// request and soundboard modes keep the request-oriented pages. The player is
/// a hidden page opened from the mini player, not a bottom-navigation tab.
/// </summary>
public sealed class MainPage : ContentPage
{
    /// <summary>The touch-first music page used by every music tab on mobile.</summary>
    public const string MobileMusicFile = "mobilemusic.html";

    /// <summary>The touch-first song-request/moderation page.</summary>
    public const string MobileRequestsFile = "mobilerequests.html";

    /// <summary>The touch-first soundboard page.</summary>
    public const string MobileSoundboardFile = "mobilesoundboard.html";

    /// <summary>The desktop music page (not used on mobile any more).</summary>
    private const string DesktopMusicFile = "musicplayer.html";

    /// <summary>The mobile stage console (presentation controls + preview).</summary>
    public const string MobileStageFile = "mobilestage.html";

    /// <summary>The shared song metadata editor, shown as a hidden full-screen page.</summary>
    public const string MetadataEditorFile = "metadataeditor.html";

    /// <summary>
    /// How many web views stay alive. All tabs (and the alternate stage pages)
    /// stay resident, so switching never reloads a page and loses its state.
    /// <see cref="TrimResidentViews"/> drops the hidden ones under memory pressure.
    /// </summary>
    private const int MaxResidentViews = 6;

    // Material Design 3 dark-theme tokens for the navigation bar.
    private static readonly Color SurfaceContainer = Color.FromArgb("#211F26");
    private static readonly Color ActiveIndicator = Color.FromArgb("#4A4458");
    private static readonly Color ActiveIcon = Color.FromArgb("#E8DEF8");
    private static readonly Color InactiveIcon = Color.FromArgb("#CAC4D0");
    private static readonly Color ActiveLabel = Color.FromArgb("#E6E1E5");
    private static readonly Color InactiveLabel = Color.FromArgb("#CAC4D0");

    private const double PanelMargin = 8;
    private const double PanelCornerRadius = 20;
    private const double NavBarHeight = 80;

    private readonly Grid _content = new();
    private readonly Grid _tabBar = new();
    private readonly Border _navBar;
    private readonly BoxView _navSeparator;
    private readonly RoundRectangle _navShape;
    private readonly RoundRectangle _miniShape;
    private readonly Border _miniPlayer;
    private readonly Image _miniArt;
    private readonly Label _miniTitle;
    private readonly Label _miniArtist;
    private readonly Button _miniPlay;
    private readonly Button _miniNext;
    private string? _miniThumbnailKey;
    private bool _miniHasSong;
    private bool _immersive;
    private readonly Dictionary<string, TabItem> _tabs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HybridWebView> _views = new(StringComparer.Ordinal);
    private readonly LinkedList<string> _recent = new();
    private readonly Dictionary<string, string> _destinationFile = new(StringComparer.Ordinal);

    private string _mode = "SongRequests";
    private string _activeKey = "requests";
    private string _baseKey = "requests";
    private string _currentFile = MobileRequestsFile;
    private string? _metadataReturnKey;
    private string? _playerReturnKey;
    private bool _suppressNextPlayerOpen;
    private bool _navigationVisible;

    // Animated navigation-bar colours (derived from the current song's artwork).
    private Color _barColor = SurfaceContainer;
    private Color _pillColor = ActiveIndicator;
    private Color _iconColor = ActiveIcon;
    private Color _labelColor = ActiveLabel;
    private Color _separatorColor = Color.FromArgb("#3A3642");
    private bool _navHasMini;
    private bool _navSeparatorShown;
    private bool _nativeMiniVisible;
    private bool _webMiniVisible;
    private bool _webBottomBarVisible;
    private bool _miniFusedAbove;
    private bool _webPlayerExpanded;
    private int _miniVisibilityGeneration;
    private string? _themePrimary;
    private string? _themeSecondary;
    private bool _carMode;
    private readonly Grid _carWaiting;

    /// <summary>Raised for every message a page sends to the host (page file, raw JSON).</summary>
    public event Action<string, string>? HostMessageReceived;

    /// <summary>The native mini player (shown on tabs other than the music page).</summary>
    public event Action? MiniPlayerTapped;

    /// <summary>Play/pause button of the native mini player.</summary>
    public event Action? MiniPlayTapped;

    /// <summary>Next button of the native mini player.</summary>
    public event Action? MiniNextTapped;

    public MainPage()
    {
        BackgroundColor = Color.FromArgb("#121212");
        Title = "SongRequest";

#if IOS
        // Keep the tab bar above the home indicator.
        Microsoft.Maui.Controls.PlatformConfiguration.iOSSpecific.Page
            .SetUseSafeArea(this, true);
#endif

        var root = new Grid
        {
            RowDefinitions =
            {
                new RowDefinition(GridLength.Star),
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Auto),
            },
        };

        // Match the web mini player's compact icon scale, with the play/pause
        // button using the same white circular style as the expanded player.
        _miniPlay = new Button
        {
            Text = "\uf04b",
            FontFamily = "FaSolid",
            FontSize = 14,
            TextColor = Color.FromArgb("#141218"),
            BackgroundColor = Color.FromArgb("#F3EDF7"),
            BorderWidth = 0,
            CornerRadius = 18,
            WidthRequest = 36,
            HeightRequest = 36,
            MinimumWidthRequest = 36,
            MinimumHeightRequest = 36,
            Padding = 0,
            FontAutoScalingEnabled = false,
            TextTransform = TextTransform.None,
        };
        _miniPlay.Clicked += (_, _) => MiniPlayTapped?.Invoke();

        _miniNext = new Button
        {
            Text = "\uf051",
            FontFamily = "FaSolid",
            FontSize = 16,
            TextColor = Color.FromArgb("#ECE7F0"),
            BackgroundColor = Colors.Transparent,
            BorderWidth = 0,
            CornerRadius = 18,
            WidthRequest = 36,
            HeightRequest = 36,
            MinimumWidthRequest = 36,
            MinimumHeightRequest = 36,
            Padding = 0,
            FontAutoScalingEnabled = false,
            TextTransform = TextTransform.None,
        };
        _miniNext.Clicked += (_, _) => MiniNextTapped?.Invoke();

        _miniArt = new Image
        {
            Aspect = Aspect.AspectFill,
            WidthRequest = 42,
            HeightRequest = 42,
            BackgroundColor = Color.FromArgb("#1A181D"),
        };
        var miniArtFrame = new Border
        {
            WidthRequest = 42,
            HeightRequest = 42,
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 8 },
            BackgroundColor = Color.FromArgb("#1A181D"),
            Content = _miniArt,
        };

        _miniTitle = new Label
        {
            FontSize = 14,
            FontAttributes = FontAttributes.Bold,
            TextColor = Color.FromArgb("#ECE7F0"),
            LineBreakMode = LineBreakMode.TailTruncation,
        };
        _miniArtist = new Label
        {
            FontSize = 12,
            TextColor = Color.FromArgb("#A9A4B3"),
            LineBreakMode = LineBreakMode.TailTruncation,
        };

        var miniGrid = new Grid
        {
            ColumnSpacing = 8,
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Auto),
            },
        };
        miniGrid.Add(miniArtFrame, 0, 0);
        miniGrid.Add(new VerticalStackLayout
        {
            Spacing = 1,
            VerticalOptions = LayoutOptions.Center,
            Children = { _miniTitle, _miniArtist },
        }, 1, 0);
        miniGrid.Add(_miniPlay, 2, 0);
        miniGrid.Add(_miniNext, 3, 0);

        _miniShape = new RoundRectangle
        {
            CornerRadius = new CornerRadius(PanelCornerRadius, PanelCornerRadius, 0, 0)
        };
        _miniPlayer = new Border
        {
            IsVisible = false,
            HeightRequest = 60,
            Margin = new Thickness(PanelMargin, PanelMargin, PanelMargin, 0),
            Padding = new Thickness(8, 0, 6, 0),
            StrokeThickness = 0,
            Stroke = Colors.Transparent,
            // Rounded top corners, sharp bottom corners: the mini player fuses
            // into the navigation bar below it. When a web page supplies its own
            // bottom bar above it, the top corners become sharp to join that bar.
            StrokeShape = _miniShape,
            BackgroundColor = SurfaceContainer,
            Content = miniGrid,
        };
        var miniTap = new TapGestureRecognizer();
        miniTap.Tapped += (_, _) => MiniPlayerTapped?.Invoke();
        _miniPlayer.GestureRecognizers.Add(miniTap);

        root.Add(_content, 0, 0);
        root.Add(_miniPlayer, 0, 1);

        _tabBar.ColumnSpacing = 0;
        _tabBar.Padding = new Thickness(0, 10, 0, 10);
        _tabBar.BackgroundColor = Colors.Transparent;
        _tabBar.HeightRequest = NavBarHeight;

        _navShape = new RoundRectangle
        {
            CornerRadius = new CornerRadius(PanelCornerRadius)
        };
        _navSeparator = new BoxView
        {
            HeightRequest = 1,
            Color = _separatorColor,
            Opacity = 0,
            IsVisible = false,
        };
        var navGrid = new Grid
        {
            RowDefinitions =
            {
                new RowDefinition(new GridLength(1, GridUnitType.Absolute)),
                new RowDefinition(GridLength.Star),
            },
        };
        navGrid.Add(_navSeparator, 0, 0);
        navGrid.Add(_tabBar, 0, 1);

        _navBar = new Border
        {
            IsVisible = false,
            Margin = new Thickness(PanelMargin, PanelMargin, PanelMargin, PanelMargin),
            Padding = new Thickness(0),
            StrokeThickness = 0,
            Stroke = Colors.Transparent,
            StrokeShape = _navShape,
            BackgroundColor = SurfaceContainer,
            HeightRequest = NavBarHeight + 1,
            Content = navGrid,
        };
        root.Add(_navBar, 0, 2);
        Content = root;

        _carWaiting = new Grid
        {
            BackgroundColor = Color.FromArgb("#121212"),
            IsVisible = false,
            Children =
            {
                new VerticalStackLayout
                {
                    Spacing = 14,
                    HorizontalOptions = LayoutOptions.Center,
                    VerticalOptions = LayoutOptions.Center,
                    Children =
                    {
                        new ActivityIndicator
                        {
                            IsRunning = true,
                            Color = Color.FromArgb("#D0BCFF"),
                            WidthRequest = 42,
                            HeightRequest = 42,
                        },
                        new Label
                        {
                            Text = "Waiting for SongRequest on your phone…",
                            TextColor = Color.FromArgb("#ECE7F0"),
                            FontSize = 20,
                            HorizontalTextAlignment = TextAlignment.Center,
                        },
                        new Label
                        {
                            Text = "The music player will appear here when loading is complete.",
                            TextColor = Color.FromArgb("#A9A4B3"),
                            FontSize = 14,
                            HorizontalTextAlignment = TextAlignment.Center,
                        }
                    }
                }
            }
        };
        _carWaiting.SetValue(Grid.RowSpanProperty, 3);
        root.Add(_carWaiting, 0, 0);

        // The tabs are rebuilt from the operating mode; this shows the default
        // (request) shell until the startup flow reports the chosen mode.
        ConfigureMode(StartupMode.SongRequests);

        // Autopilot exposes the Requests tab inside the music-mode navigation.
        try
        {
            ConfigService.Instance.Current.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(Config.AutoEnqueue))
                    SyncAutopilotTab();
            };
        }
        catch { }

        // The onboarding splash/launch/auth flow owns the whole screen. The native
        // navigation appears only after completeSetup (see SetNavigationVisible).
        SetNavigationVisible(false);
    }

    /// <summary>The page file currently shown (used by the shell to route messages).</summary>
    public string CurrentFile => _currentFile;

    /// <summary>The selected tab key (the music page uses it for its initial view).</summary>
    public string CurrentTabKey => _activeKey;

    /// <summary>The current operating mode (StartupMode name).</summary>
    public string Mode => _mode;

    /// <summary>
    /// Rebuilds the navigation for an operating mode. Music mode gets the
    /// touch-first pages (Home, Library, Stage); the other modes keep the
    /// request workflow.
    /// </summary>
    public void ConfigureMode(StartupMode mode)
    {
        ConfigureMode(mode, force: false);
    }

    public void ConfigureMode(StartupMode mode, bool force)
    {
        if (!MainThread.IsMainThread)
        {
            MainThread.BeginInvokeOnMainThread(() => ConfigureMode(mode, force));
            return;
        }

        if (_carMode) mode = StartupMode.MusicPlayer;
        var name = mode.ToString();
        if (!force && string.Equals(name, _mode, StringComparison.Ordinal) && _tabs.Count > 0) return;

        _mode = name;
        var defs = TabsFor(mode);
        RebuildTabBar(defs);

        // Music starts at home; the startup flow's "show the player" request must
        // not pull the user out of it (see ConsumeInitialPlayerOpen).
        _suppressNextPlayerOpen = mode is StartupMode.MusicPlayer or StartupMode.MusicShare;

        _baseKey = defs[0].Key;
        Select(defs[0].Key);

        // Once the first screen is up, quietly create the other tab pages one at
        // a time. Without this, the first switch to Stage/Board/Requests built a
        // fresh HybridWebView on the UI thread and could stall for seconds.
        if (_navigationVisible) ScheduleWarmTabViews();
    }

    private int _warmGeneration;

    private void ScheduleWarmTabViews()
    {
        if (!_navigationVisible) return;
        var generation = ++_warmGeneration;
        // Let the visible page finish its first layout/paint first.
        Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(900), () =>
        {
            if (generation == _warmGeneration) WarmNextTabView();
        });
    }

    /// <summary>
    /// Creates one missing tab page at a time, hidden. Each dispatch returns to
    /// the message loop so warming never becomes a startup freeze.
    /// </summary>
    private void WarmNextTabView()
    {
        if (!_navigationVisible) return;

        string? next = null;
        foreach (var file in _destinationFile.Values)
        {
            if (!_views.ContainsKey(file)) { next = file; break; }
        }
        if (next == null) return;

        try
        {
            var view = EnsureView(next);
            view.IsVisible = false;
        }
        catch { }

        var generation = _warmGeneration;
        Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(260), () =>
        {
            if (generation == _warmGeneration) WarmNextTabView();
        });
    }

    /// <summary>
    /// Switches the shell into the car-optimized music-only layout: Playlists,
    /// Library, Player and Queue, no Stage/Presentation tabs.
    ///
    /// During startup the phone keeps its loading flow visible and running; only
    /// a native car head unit (UiMode car) shows the native waiting overlay. An
    /// Android Auto connection is represented by the media browser's waiting
    /// item instead, and the layout switches once startup completes.
    /// </summary>
    public void EnableCarMode()
    {
        if (!MainThread.IsMainThread)
        {
            MainThread.BeginInvokeOnMainThread(EnableCarMode);
            return;
        }

        _carMode = true;
        var startupComplete = _navigationVisible;
        var nativeCar = CarModeState.IsUiModeCar;

        if (startupComplete)
        {
            _carWaiting.IsVisible = false;
            ConfigureMode(StartupMode.MusicPlayer, force: true);
            SetNavigationVisible(true);
        }
        else
        {
            _carWaiting.IsVisible = nativeCar;
            if (nativeCar) SetNavigationVisible(false);
            // The phone-side startup page stays in front so its loading/auth flow
            // can finish; ConfigureMode would hide it and pause its JavaScript.
        }

        BroadcastCarMode(true);
    }

    /// <summary>Leaves car mode and rebuilds the normal mobile navigation.</summary>
    public void DisableCarMode(string? previousMode = null)
    {
        if (!MainThread.IsMainThread)
        {
            MainThread.BeginInvokeOnMainThread(() => DisableCarMode(previousMode));
            return;
        }

        _carMode = false;
        _carWaiting.IsVisible = false;

        // If startup is still running, leave its page and hidden navigation alone;
        // completeSetup will apply the normal mode when it finishes.
        if (_navigationVisible)
        {
            SetNavigationVisible(true);
            var mode = Enum.TryParse<StartupMode>(previousMode, out var parsed)
                ? parsed
                : StartupMode.SongRequests;
            ConfigureMode(mode, force: true);
        }

        BroadcastCarMode(false);
    }

    /// <summary>Called when the startup flow completes: the car may show the player.</summary>
    public void EndCarWaiting()
    {
        if (!MainThread.IsMainThread)
        {
            MainThread.BeginInvokeOnMainThread(EndCarWaiting);
            return;
        }

        if (!_carMode) return;

        _carWaiting.IsVisible = false;

        // Ensure the completed startup actually landed on the car layout; this
        // also covers callers that finish setup without a mode switch.
        if (!string.Equals(_mode, StartupMode.MusicPlayer.ToString(), StringComparison.Ordinal))
            ConfigureMode(StartupMode.MusicPlayer, force: true);

        SetNavigationVisible(true);
    }

    public bool IsCarMode => _carMode;

    private void BroadcastCarMode(bool enabled)
    {
        try
        {
            var json = "{\"type\":\"event\",\"eventName\":\"carMode\",\"data\":{\"enabled\":" +
                       (enabled ? "true" : "false") + "}}";
            foreach (var view in _views.Values)
            {
                try { view.SendRawMessage(json); } catch { }
            }
        }
        catch { }
    }

    /// <summary>True once for the startup flow: the mode was just applied and its first tab
    /// is already the right screen.
    /// </summary>
    public bool ConsumeInitialPlayerOpen()
    {
        if (!_suppressNextPlayerOpen) return false;
        _suppressNextPlayerOpen = false;
        return true;
    }

    /// <summary>Selects a tab by key ("home", "library", "player", "queue", …).</summary>
    public void Select(string key)
    {
        if (!MainThread.IsMainThread)
        {
            // Reached from the interop (ShowMusicPlayerWindow etc.), which runs on
            // worker threads: creating a web view there has no Looper.
            MainThread.BeginInvokeOnMainThread(() => Select(key));
            return;
        }

        if (!_destinationFile.ContainsKey(key)) key = _tabs.Keys.FirstOrDefault() ?? "requests";

        if (string.Equals(key, "search", StringComparison.Ordinal))
        {
            Select("home");
            FocusHomeSearch();
            return;
        }

        if (key == "queue")
        {
            // The queue is a sidebar: tapping its tab again closes it and returns
            // to the screen the user came from.
            if (_activeKey == "queue")
            {
                Select(_baseKey);
                return;
            }

            _baseKey = _activeKey;
        }
        else if (key == "player")
        {
            // Hidden destination: remember the tab the mini player was tapped on.
            if (_activeKey != "player")
                _playerReturnKey = _activeKey == "queue" ? _baseKey : _activeKey;
            _activeKey = key;
            ShowFile(_destinationFile[key]);
            UpdateTabBar();
            UpdateChromeVisibility();
            return;
        }
        else
        {
            _baseKey = key;
            if (_activeKey != key) _webPlayerExpanded = false;
        }

        _activeKey = key;
        ShowFile(_destinationFile[key]);
        UpdateTabBar();
        UpdateChromeVisibility();
    }

    /// <summary>Closes the queue sidebar by returning to the underlying tab.</summary>
    public void RestoreBaseTab()
    {
        if (!MainThread.IsMainThread)
        {
            MainThread.BeginInvokeOnMainThread(RestoreBaseTab);
            return;
        }

        if (_activeKey != "queue") return;
        Select(_baseKey);
    }

    /// <summary>
    /// Returns from the full-screen player to the tab the mini player was opened
    /// from (the web player calls this when swiped down).
    /// </summary>
    public void ClosePlayer()
    {
        if (!MainThread.IsMainThread)
        {
            MainThread.BeginInvokeOnMainThread(ClosePlayer);
            return;
        }

        if (_activeKey != "player") return;

        var key = _playerReturnKey;
        if (string.IsNullOrEmpty(key) ||
            !_tabs.ContainsKey(key))
            key = _tabs.Keys.FirstOrDefault() ?? "home";

        _playerReturnKey = null;
        _activeKey = key;
        _baseKey = key;
        _webPlayerExpanded = false;
        ShowFile(_destinationFile[key]);
        UpdateTabBar();
        UpdateChromeVisibility();
    }

    /// <summary>Shows a page file, mapping it onto a tab (used for the stage views).</summary>
    public void ShowFileInTab(string file, string tabKey)
    {
        if (!MainThread.IsMainThread)
        {
            MainThread.BeginInvokeOnMainThread(() => ShowFileInTab(file, tabKey));
            return;
        }

        if (!_destinationFile.ContainsKey(tabKey)) return;
        _destinationFile[tabKey] = file;
        UpdateStageTabPresentation();
        Select(tabKey);
    }

    /// <summary>
    /// Opens the metadata editor as a hidden full-screen page (it has no native
    /// navigation tab, so the tab bar is hidden while it is open).
    /// </summary>
    public void ShowMetadataEditorPage()
    {
        if (!MainThread.IsMainThread)
        {
            MainThread.BeginInvokeOnMainThread(ShowMetadataEditorPage);
            return;
        }

        if (!string.Equals(_activeKey, "metadata", StringComparison.Ordinal))
            _metadataReturnKey = _activeKey;

        _destinationFile["metadata"] = MetadataEditorFile;
        Select("metadata");
        SetImmersive(true);
    }

    /// <summary>Returns from the hidden metadata editor to the tab that opened it.</summary>
    public void CloseMetadataEditorPage()
    {
        if (!MainThread.IsMainThread)
        {
            MainThread.BeginInvokeOnMainThread(CloseMetadataEditorPage);
            return;
        }

        _destinationFile.Remove("metadata");
        SetImmersive(false);
        var key = _metadataReturnKey;
        _metadataReturnKey = null;
        if (string.IsNullOrEmpty(key) || !_destinationFile.ContainsKey(key) || !_tabs.ContainsKey(key))
            key = _tabs.Keys.FirstOrDefault() ?? _baseKey;
        Select(key);
    }

    /// <summary>Sends a JSON message to the page with this file name, if it is resident.</summary>
    public bool SendTo(string file, string json)
    {
        if (!MainThread.IsMainThread)
        {
            // The interop answers on its own worker threads; the web view may only
            // be touched from the UI thread.
            MainThread.BeginInvokeOnMainThread(() => SendTo(file, json));
            return true;
        }

        if (!_views.TryGetValue(file, out var view)) return false;
        try { view.SendRawMessage(json); return true; }
        catch { return false; }
    }

    /// <summary>
    /// Sends to whichever music page this mode uses (the touch UI, or the desktop
    /// page in Music Share mode).
    /// </summary>
    public bool SendToMusic(string json)
    {
        if (_currentFile is MobileMusicFile or DesktopMusicFile)
            return SendTo(_currentFile, json);

        return SendTo(MobileMusicFile, json) || SendTo(DesktopMusicFile, json);
    }

    /// <summary>Sends a JSON message to the currently visible page.</summary>
    public bool SendToCurrent(string json) => SendTo(_currentFile, json);

    /// <summary>Hides or shows the native navigation bar (hidden during startup).</summary>
    public void SetNavigationVisible(bool visible)
    {
        if (!MainThread.IsMainThread)
        {
            MainThread.BeginInvokeOnMainThread(() => SetNavigationVisible(visible));
            return;
        }

        _navigationVisible = visible;
        UpdateChromeVisibility();
        if (visible) ScheduleWarmTabViews();
        else _warmGeneration++;
    }

    /// <summary>
    /// Updates the native mini player shown on tabs that have no web mini player
    /// (requests, soundboard, stage). The music page keeps its in-page mini player.
    /// </summary>
    public void UpdateMiniPlayer(string? title, string? artist, bool playing, string? thumbnailDataUrl)
    {
        if (!MainThread.IsMainThread)
        {
            MainThread.BeginInvokeOnMainThread(() => UpdateMiniPlayer(title, artist, playing, thumbnailDataUrl));
            return;
        }

        _miniHasSong = !string.IsNullOrWhiteSpace(title);
        if (!_miniHasSong)
        {
            _miniThumbnailKey = null;
            _miniArt.Source = null;
            UpdateMiniPlayerVisibility();
            return;
        }

        if (_miniTitle.Text != title) _miniTitle.Text = title;
        var artistText = string.IsNullOrWhiteSpace(artist) ? "—" : artist;
        if (_miniArtist.Text != artistText) _miniArtist.Text = artistText;
        var glyph = playing ? "\uf04c" : "\uf04b";
        if (_miniPlay.Text != glyph)
        {
            _miniPlay.Text = glyph;
            SemanticProperties.SetDescription(_miniPlay, playing ? "Pause" : "Play");
        }
        if (!string.Equals(_miniThumbnailKey, thumbnailDataUrl, StringComparison.Ordinal))
        {
            _miniThumbnailKey = thumbnailDataUrl;
            _miniArt.Source = string.IsNullOrEmpty(thumbnailDataUrl)
                ? null
                : ImageSource.FromStream(() => DecodeDataUrl(thumbnailDataUrl));
        }

        UpdateMiniPlayerVisibility();
    }

    private bool IsPlayerExpanded
        => string.Equals(_activeKey, "player", StringComparison.Ordinal) || _webPlayerExpanded;

    // Animations require the page's handler/MauiContext (IAnimationManager).
    // MainPage configures its initial mode in the constructor, before the
    // handler exists, so every animation path must fall back to the final state.
    private bool CanAnimate => Handler?.MauiContext != null;

    private void UpdateChromeVisibility()
    {
        var showNavigation = _navigationVisible && !_immersive && !IsPlayerExpanded;
        if (_navBar.IsVisible != showNavigation) _navBar.IsVisible = showNavigation;
        if (_tabBar.IsVisible != showNavigation) _tabBar.IsVisible = showNavigation;
        UpdateMiniPlayerVisibility();
    }

    private void UpdateMiniPlayerVisibility()
    {
        var showChrome = _navigationVisible && !_immersive && !IsPlayerExpanded;
        var onMusicPage = string.Equals(_currentFile, MobileMusicFile, StringComparison.Ordinal);
        var onRequestsPage = string.Equals(_currentFile, MobileRequestsFile, StringComparison.Ordinal);
        var showWebBottomBar = showChrome && onRequestsPage && _webBottomBarVisible;
        var showNativeMini = showChrome && _miniHasSong && !onMusicPage;
        UpdateNativeMiniFusion(showNativeMini, showWebBottomBar);
        SetNativeMiniVisible(showNativeMini);

        // The web music page draws its own mini player at the bottom of the
        // web view, directly above the native navigation bar. The requests page
        // draws a fused bottom bar there too. Both variants join the native dock
        // and share one continuous outer shape.
        var showWebMini = showChrome && onMusicPage && _webMiniVisible;
        UpdatePanelFusion(showNativeMini || showWebMini || showWebBottomBar, showNativeMini);
    }

    private void UpdateNativeMiniFusion(bool visible, bool fusedAbove)
    {
        if (!visible && !_nativeMiniVisible) return;
        if (_miniFusedAbove == fusedAbove) return;
        _miniFusedAbove = fusedAbove;
        var topRadius = fusedAbove ? 0 : PanelCornerRadius;
        var topMargin = fusedAbove ? 0 : PanelMargin;
        _miniShape.CornerRadius = new CornerRadius(topRadius, topRadius, 0, 0);
        _miniPlayer.Margin = new Thickness(PanelMargin, topMargin, PanelMargin, 0);
    }

    private void SetNativeMiniVisible(bool visible)
    {
        if (_nativeMiniVisible == visible) return;
        _nativeMiniVisible = visible;
        var generation = ++_miniVisibilityGeneration;
        if (!CanAnimate)
        {
            _miniPlayer.IsVisible = visible;
            _miniPlayer.Opacity = visible ? 1 : 0;
            _miniPlayer.TranslationY = visible ? 0 : 10;
            return;
        }

        try { _miniPlayer.CancelAnimations(); } catch { }

        if (visible)
        {
            if (!_miniPlayer.IsVisible)
            {
                _miniPlayer.IsVisible = true;
                _miniPlayer.Opacity = 0;
                _miniPlayer.TranslationY = 10;
            }
            _ = AnimateMiniInAsync(generation);
        }
        else if (_miniPlayer.IsVisible)
        {
            _ = AnimateMiniOutAsync(generation);
        }
    }

    private async Task AnimateMiniInAsync(int generation)
    {
        try
        {
            await Task.WhenAll(
                _miniPlayer.FadeToAsync(1, 200, Easing.CubicOut),
                _miniPlayer.TranslateToAsync(0, 0, 200, Easing.CubicOut));
        }
        catch { }

        if (generation == _miniVisibilityGeneration && !_nativeMiniVisible)
            _miniPlayer.IsVisible = false;
    }

    private async Task AnimateMiniOutAsync(int generation)
    {
        try
        {
            await Task.WhenAll(
                _miniPlayer.FadeToAsync(0, 180, Easing.CubicIn),
                _miniPlayer.TranslateToAsync(0, 10, 180, Easing.CubicIn));
        }
        catch { }

        if (generation == _miniVisibilityGeneration && !_nativeMiniVisible)
            _miniPlayer.IsVisible = false;
    }

    private void UpdatePanelFusion(bool hasMini, bool showNativeSeparator)
    {
        var separatorVisible = showNativeSeparator && hasMini;
        if (_navHasMini == hasMini && _navSeparatorShown == separatorVisible)
            return;

        var fromHasMini = _navHasMini;
        _navHasMini = hasMini;
        _navSeparatorShown = separatorVisible;

        var fromTop = fromHasMini ? 0 : PanelCornerRadius;
        var toTop = hasMini ? 0 : PanelCornerRadius;
        var toBottom = PanelCornerRadius;
        var toTopMargin = hasMini ? 0 : PanelMargin;

        // Margin changes are layout changes: apply once, never per animation
        // frame, so the WebView is not remeasured while a tab/player transition
        // is running. Only the corner shape/separator are animated.
        _navBar.Margin = new Thickness(PanelMargin, toTopMargin, PanelMargin, PanelMargin);

        if (!CanAnimate)
        {
            _navShape.CornerRadius = new CornerRadius(toTop, toTop, toBottom, toBottom);
            _navSeparator.IsVisible = separatorVisible;
            _navSeparator.Opacity = separatorVisible ? 1 : 0;
            return;
        }

        this.AbortAnimation("navshape");
        if (Math.Abs(fromTop - toTop) < 0.01)
        {
            _navShape.CornerRadius = new CornerRadius(toTop, toTop, toBottom, toBottom);
        }
        else
        {
            new Animation(t =>
            {
                var top = fromTop + (toTop - fromTop) * t;
                _navShape.CornerRadius = new CornerRadius(top, top, toBottom, toBottom);
            }, 0, 1).Commit(this, "navshape", 16, 260, Easing.CubicInOut);
        }

        this.AbortAnimation("navseparator");
        if (separatorVisible)
        {
            if (!_navSeparator.IsVisible)
            {
                _navSeparator.IsVisible = true;
                _navSeparator.Opacity = 0;
            }
            var from = _navSeparator.Opacity;
            new Animation(t => _navSeparator.Opacity = from + (1 - from) * t, 0, 1)
                .Commit(this, "navseparator", 16, 220, Easing.CubicOut);
        }
        else
        {
            var from = _navSeparator.Opacity;
            new Animation(t => _navSeparator.Opacity = from * (1 - t), 0, 1)
                .Commit(this, "navseparator", 16, 180, Easing.CubicIn, finished: (_, _) =>
                {
                    if (!(_navHasMini && _nativeMiniVisible))
                    {
                        _navSeparator.IsVisible = false;
                        _navSeparator.Opacity = 0;
                    }
                });
        }
    }

    private static Stream? DecodeDataUrl(string? dataUrl)
    {
        if (string.IsNullOrWhiteSpace(dataUrl)) return null;
        try
        {
            int comma = dataUrl.IndexOf(',');
            var payload = comma >= 0 ? dataUrl[(comma + 1)..] : dataUrl;
            return new MemoryStream(Convert.FromBase64String(payload), writable: false);
        }
        catch { return null; }
    }

    /// <summary>Hides the native tab bar for fullscreen sub-windows (stage/visualization).</summary>
    public void SetImmersive(bool immersive)
    {
        if (!MainThread.IsMainThread)
        {
            MainThread.BeginInvokeOnMainThread(() => SetImmersive(immersive));
            return;
        }

        _immersive = immersive;
        UpdateChromeVisibility();
    }

    /// <summary>
    /// Tints the navigation bar with the two colours extracted from the song's
    /// artwork. Null/empty restores the Material defaults.
    /// </summary>
    public void SetNavColors(string? primary, string? secondary)
    {
        if (!MainThread.IsMainThread)
        {
            MainThread.BeginInvokeOnMainThread(() => SetNavColors(primary, secondary));
            return;
        }

        var first = ParseColor(primary);
        var second = ParseColor(secondary) ?? first;
        var normalizedPrimary = first != null ? primary : null;
        var normalizedSecondary = second != null ? (secondary ?? primary) : null;
        if (string.Equals(_themePrimary, normalizedPrimary, StringComparison.Ordinal) &&
            string.Equals(_themeSecondary, normalizedSecondary, StringComparison.Ordinal))
        {
            return;
        }
        _themePrimary = normalizedPrimary;
        _themeSecondary = normalizedSecondary;

        Color targetBar, targetPill, targetIcon, targetLabel, targetSeparator;
        if (first == null)
        {
            targetBar = SurfaceContainer;
            targetPill = ActiveIndicator;
            targetIcon = ActiveIcon;
            targetLabel = ActiveLabel;
            targetSeparator = Color.FromArgb("#3A3642");
        }
        else
        {
            targetPill = EnsureContrast(first, 0.28, 0.72);
            targetBar = Mix(SurfaceContainer, second ?? first, 0.22);
            targetIcon = Luminance(targetPill) > 0.55 ? Color.FromArgb("#141218") : Colors.White;
            targetLabel = Mix(ActiveLabel, first, 0.30);
            targetSeparator = Mix(targetBar, ActiveLabel, 0.18);
        }

        var fromBar = _barColor;
        var fromPill = _pillColor;
        var fromIcon = _iconColor;
        var fromLabel = _labelColor;
        var fromSeparator = _separatorColor;
        var highlightedKey = _activeKey == "player" ? (_playerReturnKey ?? _baseKey) : _activeKey;

        // Both the navigation bar and the mini player share the song-derived
        // panel colour and animate to it together, so the fused dock never
        // flashes two different surfaces while a track changes.
        void ApplyTheme(double t)
        {
            _barColor = Mix(fromBar, targetBar, t);
            _pillColor = Mix(fromPill, targetPill, t);
            _iconColor = Mix(fromIcon, targetIcon, t);
            _labelColor = Mix(fromLabel, targetLabel, t);
            _separatorColor = Mix(fromSeparator, targetSeparator, t);

            _navBar.BackgroundColor = _barColor;
            _miniPlayer.BackgroundColor = _barColor;
            _navSeparator.Color = _separatorColor;
            foreach (var (key, tab) in _tabs)
            {
                var active = key == highlightedKey;
                tab.Indicator.BackgroundColor = active ? _pillColor : Colors.Transparent;
                tab.Icon.Color = active ? _iconColor : InactiveIcon;
                tab.Label.TextColor = active ? _labelColor : InactiveLabel;
            }
        }

        if (!CanAnimate)
        {
            ApplyTheme(1);
        }
        else
        {
            this.AbortAnimation("navcolors");
            new Animation(ApplyTheme, 0, 1).Commit(this, "navcolors", 33, 450, Easing.CubicInOut);
        }

        BroadcastThemeColors(_themePrimary, _themeSecondary);
    }

    /// <summary>
    /// Tells the shell whether the web music page's in-page mini player is
    /// visible, so the native bar can round its top corners only when needed.
    /// </summary>
    public void SetWebMiniVisible(bool visible)
    {
        if (!MainThread.IsMainThread)
        {
            MainThread.BeginInvokeOnMainThread(() => SetWebMiniVisible(visible));
            return;
        }

        if (_webMiniVisible == visible) return;
        _webMiniVisible = visible;
        UpdateMiniPlayerVisibility();
    }

    /// <summary>
    /// Tells the shell that the current web page draws a fused bottom bar (the
    /// requests status bar), so the native mini player/navbar joins onto it.
    /// </summary>
    public void SetWebBottomBarVisible(bool visible)
    {
        if (!MainThread.IsMainThread)
        {
            MainThread.BeginInvokeOnMainThread(() => SetWebBottomBarVisible(visible));
            return;
        }

        if (_webBottomBarVisible == visible) return;
        _webBottomBarVisible = visible;
        UpdateMiniPlayerVisibility();
    }

    /// <summary>
    /// Hides the native chrome while the in-page player is expanded from the web
    /// mini player, so the full-screen panel is edge to edge without margins.
    /// </summary>
    public void SetWebPlayerExpanded(bool expanded)
    {
        if (!MainThread.IsMainThread)
        {
            MainThread.BeginInvokeOnMainThread(() => SetWebPlayerExpanded(expanded));
            return;
        }

        if (_webPlayerExpanded == expanded) return;
        _webPlayerExpanded = expanded;
        UpdateChromeVisibility();
    }

    private void FocusHomeSearch()
    {
        Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(80), () =>
        {
            if (!string.Equals(_currentFile, MobileMusicFile, StringComparison.Ordinal)) return;
            try
            {
                SendTo(MobileMusicFile,
                    "{\"type\":\"event\",\"eventName\":\"mobileFocusSearch\"}");
            }
            catch { }
        });
    }

    /// <summary>
    /// Sends the artwork palette to every resident page so their Material accents
    /// follow the current song, not just the native navigation bar.
    /// </summary>
    public void BroadcastThemeColors(string? primary, string? secondary)
    {
        if (!MainThread.IsMainThread)
        {
            MainThread.BeginInvokeOnMainThread(() => BroadcastThemeColors(primary, secondary));
            return;
        }

        try
        {
            var first = ParseColor(primary);
            var second = ParseColor(secondary) ?? first;
            string? panel = null;
            string? separator = null;
            if (first != null)
            {
                var panelColor = Mix(SurfaceContainer, second ?? first, 0.22);
                panel = ToHex(panelColor);
                separator = ToHex(Mix(panelColor, ActiveLabel, 0.18));
            }

            var json = Newtonsoft.Json.JsonConvert.SerializeObject(new
            {
                type = "event",
                eventName = "mobileThemeColors",
                data = new { primary, secondary, panel, separator }
            });

            foreach (var view in _views.Values)
            {
                try { view.SendRawMessage(json); } catch { }
            }
        }
        catch { }
    }

    // ── Tab bar ─────────────────────────────────────────────────────────────

    private IReadOnlyList<TabDef> TabsFor(StartupMode mode)
    {
        if (_carMode)
        {
            // Car screens get the music-only layout: Playlists, the searchable
            // library and the queue. The player itself opens from the now-playing
            // mini player.
            return new[]
            {
                new TabDef("playlists", "Playlists", MobileMusicFile, "\uf03a"), // fa-list
                new TabDef("library", "Library", MobileMusicFile, "\uf51f"),     // fa-compact-disc
                new TabDef("queue", "Queue", MobileMusicFile, "\uf0ca"),         // fa-list-ul
            };
        }

        return TabsForMode(mode);
    }

    private IReadOnlyList<TabDef> TabsForMode(StartupMode mode) => mode switch
    {
        StartupMode.MusicPlayer => BuildMusicPlayerTabs(),
        StartupMode.MusicShare => new[]
        {
            new TabDef("share", "Share", MobileMusicFile, "\uf519"),     // fa-tower-broadcast
            new TabDef("stage", "Stage", MobileStageFile, "\uf26c"),     // fa-tv
        },
        StartupMode.Soundboard => new[]
        {
            new TabDef("board", "Board", MobileSoundboardFile, "\uf569"),          // fa-drum
            new TabDef("stage", "Stage", MobileStageFile, "\uf26c"),              // fa-tv
        },
        _ => new[]
        {
            new TabDef("requests", "Requests", MobileRequestsFile, "\uf0ca"),     // fa-list-ul
            new TabDef("board", "Board", MobileSoundboardFile, "\uf569"),          // fa-drum
            new TabDef("stage", "Stage", MobileStageFile, "\uf26c"),              // fa-tv
        },
    };

    private IReadOnlyList<TabDef> BuildMusicPlayerTabs()
    {
        var tabs = new List<TabDef>
        {
            new TabDef("home", "Home", MobileMusicFile, "\uf015"),       // fa-house
            new TabDef("library", "Library", MobileMusicFile, "\uf51f"), // fa-compact-disc
            new TabDef("search", "Search", MobileMusicFile, "\uf002"),   // fa-magnifying-glass
        };
        if (ConfigService.Instance.Current?.AutoEnqueue == true)
        {
            tabs.Add(new TabDef("requests", "Requests", MobileRequestsFile, "\uf0ca")); // fa-list-ul
        }
        tabs.Add(new TabDef("stage", "Stage", MobileStageFile, "\uf26c")); // fa-tv
        return tabs;
    }

    private void RebuildTabBar(IReadOnlyList<TabDef> defs)
    {
        _destinationFile.Clear();
        foreach (var def in defs)
            _destinationFile[def.Key] = def.File;

        // The player is no longer a bottom-navigation tab: it opens from the mini
        // player and returns when the view is swiped down. It still needs a
        // destination so the shell can show it without a native tab.
        _destinationFile["player"] = MobileMusicFile;

        _tabs.Clear();
        _tabBar.Children.Clear();
        _tabBar.ColumnDefinitions.Clear();

        for (int i = 0; i < defs.Count; i++)
            _tabBar.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));

        for (int i = 0; i < defs.Count; i++)
            AddTab(defs[i], i);

        UpdateStageTabPresentation();
    }

    private void SyncAutopilotTab()
    {
        if (!MainThread.IsMainThread)
        {
            MainThread.BeginInvokeOnMainThread(SyncAutopilotTab);
            return;
        }

        if (_carMode || !string.Equals(_mode, StartupMode.MusicPlayer.ToString(), StringComparison.Ordinal))
            return;

        var defs = TabsForMode(StartupMode.MusicPlayer);
        if (defs.Count == _tabs.Count && defs.All(def => _tabs.ContainsKey(def.Key)))
            return;

        var active = _activeKey;
        var baseKey = _baseKey;
        var returnKey = _playerReturnKey;
        RebuildTabBar(defs);

        if (!_tabs.ContainsKey(baseKey))
            baseKey = defs[0].Key;
        _baseKey = baseKey;

        if (active == "player")
        {
            _playerReturnKey = returnKey != null && _tabs.ContainsKey(returnKey) ? returnKey : baseKey;
            UpdateTabBar();
            return;
        }

        if (!_tabs.ContainsKey(active))
            active = baseKey;

        _activeKey = active;
        if (string.Equals(_currentFile, _destinationFile[active], StringComparison.Ordinal))
        {
            UpdateTabBar();
        }
        else
        {
            Select(active);
        }
    }

    private void UpdateStageTabPresentation()
    {
        if (!_tabs.TryGetValue("stage", out var tab)) return;
        var visualization = _destinationFile.TryGetValue("stage", out var file) &&
                            string.Equals(file, "visualization.html", StringComparison.Ordinal);
        var title = visualization ? "Visualization" : "Stage";
        var glyph = visualization ? "\uf83e" : "\uf26c"; // fa-wave-square / fa-tv
        if (tab.Label.Text != title) tab.Label.Text = title;
        if (tab.Icon.Glyph != glyph) tab.Icon.Glyph = glyph;
        if (tab.Item != null) SemanticProperties.SetDescription(tab.Item, title + " tab");
    }

    private void AddTab(TabDef def, int column)
    {
        var icon = new FontImageSource
        {
            FontFamily = "FaSolid",
            Glyph = def.Glyph,
            Size = 24,
            Color = InactiveIcon,
        };

        var indicator = new Border
        {
            WidthRequest = 64,
            HeightRequest = 32,
            Padding = 0,
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 16 },
            BackgroundColor = Colors.Transparent,
            HorizontalOptions = LayoutOptions.Center,
            Content = new Image
            {
                Source = icon,
                WidthRequest = 24,
                HeightRequest = 24,
                Aspect = Aspect.AspectFit,
                HorizontalOptions = LayoutOptions.Center,
                VerticalOptions = LayoutOptions.Center,
            },
        };

        var label = new Label
        {
            Text = def.Title,
            FontSize = 12,
            TextColor = InactiveLabel,
            HorizontalTextAlignment = TextAlignment.Center,
            HorizontalOptions = LayoutOptions.Center,
            LineBreakMode = LineBreakMode.NoWrap,
        };

        var item = new Grid
        {
            BackgroundColor = Colors.Transparent,
            Children =
            {
                new VerticalStackLayout
                {
                    Spacing = 4,
                    HorizontalOptions = LayoutOptions.Center,
                    VerticalOptions = LayoutOptions.Center,
                    Children = { indicator, label },
                },
            },
        };

        SemanticProperties.SetDescription(item, def.Title + " tab");
        AutomationProperties.SetIsInAccessibleTree(item, true);

        var captured = def.Key;
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) =>
        {
            Select(captured);

            // M3 has a state-layer ripple; a short press-in animation is the
            // closest cross-platform equivalent without a native handler.
            try
            {
                await item.ScaleToAsync(0.94, 60, Easing.CubicOut);
                await item.ScaleToAsync(1.0, 90, Easing.CubicIn);
            }
            catch { }
        };
        item.GestureRecognizers.Add(tap);

        _tabs[def.Key] = new TabItem { Indicator = indicator, Icon = icon, Label = label, Item = item };
        _tabBar.Add(item, column, 0);
    }

    private void UpdateTabBar()
    {
        var highlighted = _activeKey == "player" ? (_playerReturnKey ?? _baseKey) : _activeKey;
        foreach (var (key, tab) in _tabs)
        {
            var active = key == highlighted;
            tab.Indicator.BackgroundColor = active ? _pillColor : Colors.Transparent;
            tab.Icon.Color = active ? _iconColor : InactiveIcon;
            tab.Label.TextColor = active ? _labelColor : InactiveLabel;
        }
    }

    // ── Pages ───────────────────────────────────────────────────────────────

    private void ShowFile(string file)
    {
        // Music tabs (Home/Library/Stage) share one web view. Telling that
        // page to "refresh" on every tab switch made it re-request the full player
        // state (queue, lyrics, artwork) even though it was never paused; that
        // interop round-trip was the multi-second hang on slower phones.
        var sameFile = string.Equals(file, _currentFile, StringComparison.Ordinal);
        var view = EnsureView(file);

        foreach (var (key, other) in _views)
            other.IsVisible = string.Equals(key, file, StringComparison.Ordinal);

        view.IsVisible = true;
        _currentFile = file;
        UpdateMiniPlayerVisibility();

        // The music page has several views in one file; tell it which one this tab
        // shows. (On its first load the page asks with mobileTabReady.)
        if (string.Equals(file, MobileMusicFile, StringComparison.Ordinal))
        {
            var tab = _activeKey is "home" or "playlists" or "library" or "player" or "queue" or "share" ? _activeKey : "player";
            try
            {
                view.SendRawMessage(
                    "{\"type\":\"event\",\"eventName\":\"mobileTab\",\"data\":{\"tab\":\"" + tab +
                    "\",\"mode\":\"" + _mode + "\"}}");
            }
            catch { }
        }

        // Android pauses JavaScript in a hidden web view, so a page can miss host
        // events while another tab is in front (its promise may even time out).
        // Nudge it only when the *file* really changed; switching between music
        // tabs keeps the same live page and must stay instant.
        if (!sameFile)
        {
            try { view.SendRawMessage("{\"type\":\"event\",\"eventName\":\"refresh\"}"); }
            catch { }
        }

        if (_carMode)
        {
            try
            {
                view.SendRawMessage("{\"type\":\"event\",\"eventName\":\"carMode\",\"data\":{\"enabled\":true}}");
            }
            catch { }
        }

        // A page created after the last song started still needs the current palette.
        if (_themePrimary != null)
            BroadcastThemeColors(_themePrimary, _themeSecondary);
    }

    private HybridWebView EnsureView(string file)
    {
        if (_views.TryGetValue(file, out var existing))
        {
            Touch(file);
            return existing;
        }

        var view = new HybridWebView
        {
            DefaultFile = file,
            HybridRoot = "wwwroot",
            // New pages start hidden; ShowFile reveals the requested one. This
            // prevents a background-warmed page from flashing over the current tab.
            IsVisible = false,
        };
        view.RawMessageReceived += (_, e) => HostMessageReceived?.Invoke(file, e.Message ?? string.Empty);

#if ANDROID
        // The stage console embeds the presentation served over http:// from this
        // device. The HybridWebView page itself is https://, so Android would block
        // the frame as mixed content without this.
        view.HandlerChanged += (_, _) =>
        {
            try
            {
                if (view.Handler?.PlatformView is Android.Webkit.WebView web)
                {
                    web.Settings.MixedContentMode = Android.Webkit.MixedContentHandling.AlwaysAllow;
                    // HybridWebView is a full-screen HTML canvas; the hardware layer
                    // avoids WebView's software compositing path (much smoother
                    // scrolling and animations, especially on cheaper phones).
                    web.SetLayerType(Android.Views.LayerType.Hardware, null);
                }
            }
            catch { }
        };
#endif

        _views[file] = view;
        _content.Add(view, 0, 0);
        Touch(file);
        EvictViews(keep: file);

        return view;
    }

    private void Touch(string file)
    {
        _recent.Remove(file);
        _recent.AddFirst(file);
    }

    /// <summary>
    /// Disposes views beyond the residency budget, preferring an alternate stage
    /// page over a tab destination: switching to Visualization/Announcement must
    /// not cost the Requests/Player/Board view (and with it their state).
    /// </summary>
    private void EvictViews(string keep)
    {
        while (_views.Count > MaxResidentViews)
        {
            var candidates = _recent
                .Where(file => file != keep && file != _currentFile)
                .ToList();                      // newest first

            var victim = candidates.FirstOrDefault(file => !IsTabDestination(file));
            if (victim == null) break;      // never evict a tab destination

            _recent.Remove(victim);
            DisposeView(victim);
        }
    }

    private bool IsTabDestination(string file)
        => _destinationFile.Values.Contains(file, StringComparer.Ordinal);

    /// <summary>
    /// Drops hidden web views under memory pressure. Tab destinations are kept:
    /// recreating the Requests page in particular used to restart the onboarding
    /// flow when the user came back to the tab. Alternate stage pages (visualize/
    /// announce) are the safe things to drop and reload.
    /// </summary>
    public void TrimResidentViews()
    {
        if (!MainThread.IsMainThread)
        {
            MainThread.BeginInvokeOnMainThread(TrimResidentViews);
            return;
        }

        foreach (var key in _views.Keys.ToList())
        {
            if (string.Equals(key, _currentFile, StringComparison.Ordinal)) continue;
            if (IsTabDestination(key)) continue;
            DisposeView(key);
        }
    }

    private void DisposeView(string key)
    {
        if (!_views.Remove(key, out var view)) return;

        _recent.Remove(key);
        try { _content.Remove(view); } catch { }
        try { view.Handler?.DisconnectHandler(); } catch { }
    }

    // ── Colour helpers ──────────────────────────────────────────────────────

    private static Color? ParseColor(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var text = value.Trim();

        try
        {
            if (text.StartsWith('#')) return Color.FromArgb(text);

            if (text.StartsWith("rgb", StringComparison.OrdinalIgnoreCase))
            {
                var open = text.IndexOf('(');
                var close = text.IndexOf(')');
                if (open < 0 || close <= open) return null;

                var parts = text[(open + 1)..close].Split(',');
                if (parts.Length < 3) return null;

                byte Channel(string part)
                {
                    var value = double.Parse(part.Trim(), System.Globalization.CultureInfo.InvariantCulture);
                    return (byte)Math.Clamp(Math.Round(value), 0, 255);
                }

                return Color.FromRgb(Channel(parts[0]), Channel(parts[1]), Channel(parts[2]));
            }
        }
        catch
        {
            // Unparsable colour: keep the current scheme.
        }

        return null;
    }

    private static string ToHex(Color color)
    {
        static int Channel(float value) => Math.Clamp((int)Math.Round(value * 255f), 0, 255);
        return $"#{Channel(color.Red):X2}{Channel(color.Green):X2}{Channel(color.Blue):X2}";
    }

    private static Color Mix(Color from, Color to, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return new Color(
            (float)(from.Red + (to.Red - from.Red) * t),
            (float)(from.Green + (to.Green - from.Green) * t),
            (float)(from.Blue + (to.Blue - from.Blue) * t),
            1f);
    }

    private static double Luminance(Color color)
        => 0.299 * color.Red + 0.587 * color.Green + 0.114 * color.Blue;

    /// <summary>Keeps a song colour readable on the small indicator pill.</summary>
    private static Color EnsureContrast(Color color, double min, double max)
    {
        var luminance = Luminance(color);

        if (luminance < min && luminance > 0.001)
        {
            var factor = min / luminance;
            return new Color(
                (float)Math.Min(1, color.Red * factor),
                (float)Math.Min(1, color.Green * factor),
                (float)Math.Min(1, color.Blue * factor),
                1f);
        }

        if (luminance > max)
        {
            var factor = max / luminance;
            return new Color(
                (float)(color.Red * factor),
                (float)(color.Green * factor),
                (float)(color.Blue * factor),
                1f);
        }

        return color;
    }

    private sealed record TabDef(string Key, string Title, string File, string Glyph);

    private sealed class TabItem
    {
        public Border Indicator { get; init; } = null!;
        public FontImageSource Icon { get; init; } = null!;
        public Label Label { get; init; } = null!;
        public Grid? Item { get; init; }
    }
}
