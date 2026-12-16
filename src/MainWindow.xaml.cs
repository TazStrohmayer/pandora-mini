using System;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PandoraMini.Pandora;

namespace PandoraMini;

public partial class MainWindow : Window
{
    const double PlayerHeight = 124, LoginHeight = 242, HistoryHeight = 236;
    static readonly Brush LikedBrush = new SolidColorBrush(Color.FromRgb(0x6C, 0xB4, 0xFF));

    readonly PandoraClient client = new();
    readonly PlayerService player;
    readonly AppSettings settings;
    readonly TrayIcon tray;
    readonly DispatcherTimer tick, statusTimer, retryTimer;
    bool quitting, historyOpen, historyAbove;
    string? statusText;

    public MainWindow()
    {
        InitializeComponent();
        settings = AppSettings.Load();

        player = new PlayerService(client, Dispatcher);
        player.TrackChanged += ShowTrack;
        player.StateChanged += ShowState;
        player.Status += m => ShowStatus(m);
        player.HistoryChanged += RefreshHistory;
        player.Volume = settings.Volume;

        Topmost = settings.Topmost;
        UpdatePinGlyph();
        PlaceWindow();

        tray = new TrayIcon(ToggleVisible, () => { player.TogglePlay(); ShowState(); }, () => _ = player.SkipAsync(), Quit);
        tick = new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Background, (_, _) => UpdateProgress(), Dispatcher);
        statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.5) };
        statusTimer.Tick += (_, _) => ClearStatus();
        retryTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        retryTimer.Tick += async (_, _) => { retryTimer.Stop(); await StartAsync(); };

        SourceInitialized += (_, _) =>
        {
            if (!Backdrop.Apply(this)) Background = new SolidColorBrush(Color.FromArgb(0xF2, 0x24, 0x24, 0x28));
        };
        Loaded += async (_, _) => await StartAsync();

        ShowTrack();
        ShowState();
    }

    // ---------- sign in ----------

    async Task StartAsync()
    {
        if (Environment.GetCommandLineArgs().Contains("--preview")) { ShowPreview(); return; }
        var saved = CredentialStore.Read();
        if (saved is null) { ShowLogin(null); return; }
        ShowPlayer();
        await SignInAsync(saved.Value.User, saved.Value.Password, fromForm: false);
    }

    async Task SignInAsync(string user, string pass, bool fromForm)
    {
        if (!fromForm) ShowStatus("Signing in…", sticky: true);
        try
        {
            await client.LoginAsync(user, pass);
            if (fromForm) CredentialStore.Write(user, pass);
            settings.Username = user;
            settings.Save();
            ShowPlayer();
            ShowStatus("Loading stations…", sticky: true);

            var stations = await client.GetStationsAsync();
            player.Stations = stations;
            ClearStatus();
            var station = stations.FirstOrDefault(s => s.Id == settings.LastStationId)
                          ?? stations.FirstOrDefault(s => !s.IsQuickMix)
                          ?? stations.FirstOrDefault();
            if (station == null)
            {
                ShowStatus("No stations yet. Create one in the Pandora app.", sticky: true);
                return;
            }
            await ChangeStationAsync(station, settings.PlayOnStartup || fromForm);
        }
        catch (PandoraException ex) when (ex.IsBadLogin)
        {
            ShowLogin(PandoraClient.Describe(ex));
        }
        catch (Exception ex)
        {
            Log.Write("Sign-in failed: " + ex);
            if (fromForm) ShowLogin(PandoraClient.Describe(ex));
            else
            {
                ShowStatus(PandoraClient.Describe(ex) + " Retrying…", sticky: true);
                retryTimer.Start();
            }
        }
    }

    async void OnSignInClick(object sender, RoutedEventArgs e)
    {
        var email = EmailBox.Text.Trim();
        var pass = PasswordInput.Password;
        if (email.Length == 0 || pass.Length == 0) { LoginMessage.Text = "Enter your email and password."; return; }
        SignInButton.IsEnabled = false;
        LoginMessage.Foreground = Brushes.White;
        LoginMessage.Text = "Signing in…";
        await SignInAsync(email, pass, fromForm: true);
        SignInButton.IsEnabled = true;
    }

    void ShowLogin(string? error)
    {
        ToggleHistory(false);
        PlayerView.Visibility = Visibility.Collapsed;
        LoginView.Visibility = Visibility.Visible;
        SetHeight(LoginHeight);
        EmailBox.Text = settings.Username ?? EmailBox.Text;
        PasswordInput.Password = "";
        LoginMessage.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xB8, 0xB8));
        LoginMessage.Text = error ?? "";
        ShowPlayerWindow();
        if (EmailBox.Text.Length > 0) PasswordInput.Focus(); else EmailBox.Focus();
    }

    void ShowPlayer()
    {
        LoginView.Visibility = Visibility.Collapsed;
        PlayerView.Visibility = Visibility.Visible;
        SetHeight(PlayerHeight);
    }

    void SignOut()
    {
        CredentialStore.Delete();
        player.Stop();
        client.Logout();
        settings.LastStationId = null;
        settings.Save();
        tray.SetText("Pandora Mini");
        ShowLogin(null);
    }

    // ---------- playback UI ----------

    async Task ChangeStationAsync(Station station, bool play)
    {
        settings.LastStationId = station.Id;
        settings.Save();
        ArtBorder.ToolTip = station.Name + " (click for stations)";
        await player.SelectStationAsync(station, play);
    }

    void ShowTrack()
    {
        var t = player.Current;
        TitleText.Text = t?.Title ?? player.Station?.Name ?? "Pandora Mini";
        StationText.Text = player.Station?.Name ?? "";
        ShowSubtitle();
        LikeButton.Foreground = t?.Liked == true ? LikedBrush : Brushes.White;
        LikeButton.ToolTip = t?.Liked == true ? "You liked this song" : "Thumbs up";
        SetArt(t?.ArtUrl ?? player.Station?.ArtUrl);
        tray.SetText(t != null ? $"{t.Title} — {t.Artist}" : "Pandora Mini");
        ShowState();
    }

    void SetArt(string? url)
    {
        if (!string.IsNullOrEmpty(url) && Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = uri;
            bmp.DecodePixelWidth = 176;
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            ArtBorder.Background = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill };
            ArtPlaceholder.Visibility = Visibility.Collapsed;
        }
        else
        {
            ArtBorder.Background = new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
            ArtPlaceholder.Visibility = Visibility.Visible;
        }
    }

    void ShowState()
    {
        PlayPauseButton.Content = player.WantsToPlay ? "" : "";
        PlayPauseButton.ToolTip = player.WantsToPlay ? "Pause" : "Play";
        var hasTrack = player.Current != null;
        LikeButton.IsEnabled = DislikeButton.IsEnabled = ReplayButton.IsEnabled = hasTrack;
        NextButton.IsEnabled = PlayPauseButton.IsEnabled = player.Station != null;
        tray.SetPlaying(player.WantsToPlay);
    }

    void ShowSubtitle()
    {
        var t = player.Current;
        SubtitleText.Text = statusText
            ?? (t == null ? player.Station?.Name ?? "" : t.Album.Length > 0 ? $"{t.Artist} — {t.Album}" : t.Artist);
    }

    void ShowStatus(string message, bool sticky = false)
    {
        statusText = message;
        ShowSubtitle();
        statusTimer.Stop();
        if (!sticky) statusTimer.Start();
    }

    void ClearStatus()
    {
        statusTimer.Stop();
        statusText = null;
        ShowSubtitle();
    }

    void UpdateProgress()
    {
        var dur = player.Duration;
        if (player.Current == null || dur <= TimeSpan.Zero)
        {
            ProgressFill.Width = 0;
            ElapsedText.Text = RemainingText.Text = "";
            return;
        }
        var pos = player.Position;
        var f = Math.Clamp(pos.TotalSeconds / dur.TotalSeconds, 0, 1);
        ProgressFill.Width = ProgressTrack.ActualWidth * f;
        ElapsedText.Text = Format(pos);
        RemainingText.Text = "-" + Format(dur - pos);
    }

    static string Format(TimeSpan t) => t < TimeSpan.Zero ? "0:00" : $"{(int)t.TotalMinutes}:{t.Seconds:00}";

    void ShowPreview()
    {
        TitleText.Text = "Left Unknown";
        StationText.Text = "Electronic for Studying Radio";
        SetArt(PreviewArt(7));
        SubtitleText.Text = "Dapa Deep — Left Unknown";
        ElapsedText.Text = "0:27";
        RemainingText.Text = "-3:13";
        ProgressFill.Width = ProgressTrack.ActualWidth * 0.13;
        PlayPauseButton.Content = "";
        PlayPauseButton.IsEnabled = NextButton.IsEnabled = LikeButton.IsEnabled = DislikeButton.IsEnabled = ReplayButton.IsEnabled = true;
        if (Environment.GetCommandLineArgs().Contains("--history"))
        {
            var n = 0;
            Track Fake(string title, string artist, bool liked = false) => new()
            {
                Title = title, Artist = artist, Album = "", TrackToken = title, StationToken = "",
                ArtUrl = PreviewArt(n++),
                Streams = Array.Empty<AudioStream>(), Liked = liked,
            };
            player.SetPreviewHistory(new[]
            {
                Fake("Welcome to the Black Parade", "My Chemical Romance", true),
                Fake("On the Nature of Daylight", "Max Richter"),
                Fake("Midnight City", "M83", true),
                Fake("Intro", "The xx"),
                Fake("Teardrop", "Massive Attack"),
                Fake("Weightless", "Marconi Union"),
            });
            ToggleHistory(true);
        }
        tick.Stop();
        var args = Environment.GetCommandLineArgs();
        var i = Array.IndexOf(args, "--snapshot");
        if (i >= 0 && i + 1 < args.Length)
        {
            if (args.Contains("--login")) ShowLogin("Example error message.");
            if (args.Contains("--hover")) WindowButtons.Opacity = 1;
            var path = args[i + 1];
            Dispatcher.InvokeAsync(() => { SaveSnapshot(path); Quit(); }, DispatcherPriority.ApplicationIdle);
        }
    }

    /// <summary>Developer aid: writes a gradient placeholder cover to %TEMP% and returns its file URI.</summary>
    static string PreviewArt(int i)
    {
        (Color, Color)[] palette =
        {
            (Color.FromRgb(0xE0, 0x4E, 0x6A), Color.FromRgb(0x5B, 0x2A, 0x86)),
            (Color.FromRgb(0xF2, 0xC1, 0x7A), Color.FromRgb(0xB8, 0x6B, 0x4B)),
            (Color.FromRgb(0x3E, 0xC6, 0xE0), Color.FromRgb(0x2B, 0x3A, 0x9C)),
            (Color.FromRgb(0x8E, 0xE0, 0x9A), Color.FromRgb(0x1F, 0x7A, 0x6B)),
            (Color.FromRgb(0x6B, 0x6E, 0x7A), Color.FromRgb(0x1E, 0x1F, 0x26)),
            (Color.FromRgb(0xC9, 0xB8, 0xF5), Color.FromRgb(0x6A, 0x7F, 0xDB)),
            (Color.FromRgb(0xFF, 0x9A, 0x5A), Color.FromRgb(0xD6, 0x3B, 0x5C)),
            (Color.FromRgb(0x5E, 0xE7, 0xDF), Color.FromRgb(0xB4, 0x90, 0xCA)),
        };
        var (a, b) = palette[i % palette.Length];
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(new LinearGradientBrush(a, b, 45), null, new Rect(0, 0, 200, 200));
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)), null, new Point(140, 70), 46, 46);
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(0x26, 0x00, 0x00, 0x00)), null, new Point(60, 150), 70, 70);
        }
        var rtb = new RenderTargetBitmap(200, 200, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"pandoramini-preview-{i}.png");
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using (var fs = System.IO.File.Create(path)) enc.Save(fs);
        return new Uri(path).AbsoluteUri;
    }

    /// <summary>Developer aid: renders the window over a dark backdrop to a PNG (acrylic is not captured).</summary>
    void SaveSnapshot(string path)
    {
        var root = (FrameworkElement)Content;
        root.UpdateLayout();
        double w = root.ActualWidth, h = root.ActualHeight, scale = 2;
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(0x3A, 0x3B, 0x40)), null, new Rect(0, 0, w, h), 8, 8);
            dc.DrawRectangle(new VisualBrush(root) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, w, h) }, null, new Rect(0, 0, w, h));
        }
        var rtb = new RenderTargetBitmap((int)(w * scale), (int)(h * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = System.IO.File.Create(path);
        enc.Save(fs);
    }

    // ---------- buttons ----------

    void OnPlayPauseClick(object sender, RoutedEventArgs e) { player.TogglePlay(); ShowState(); }
    void OnReplayClick(object sender, RoutedEventArgs e) { player.Restart(); ShowState(); }
    async void OnNextClick(object sender, RoutedEventArgs e) => await player.SkipAsync();
    async void OnLikeClick(object sender, RoutedEventArgs e) => await player.LikeAsync();
    async void OnDislikeClick(object sender, RoutedEventArgs e) => await player.DislikeAsync();
    void OnHideClick(object sender, RoutedEventArgs e) => Hide();
    void OnQuitClick(object sender, RoutedEventArgs e) => Quit();

    void OnPinClick(object sender, RoutedEventArgs e) => SetTopmost(!Topmost);

    void SetTopmost(bool on)
    {
        Topmost = on;
        settings.Topmost = on;
        settings.Save();
        UpdatePinGlyph();
    }

    void UpdatePinGlyph()
    {
        PinButton.Content = Topmost ? "" : "";
        PinButton.ToolTip = Topmost ? "Stop keeping on top" : "Keep on top";
    }

    void OnMoreClick(object sender, RoutedEventArgs e) => OpenMenu(stationsOnly: false, MoreButton);

    void OpenMenu(bool stationsOnly, UIElement target)
    {
        // The menu inherits fonts from the button it opens from, which is the icon font, so set a text font.
        var menu = new ContextMenu
        {
            PlacementTarget = target,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
            FontFamily = FontFamily,
            FontSize = 13,
        };
        ItemsControl stationsParent = stationsOnly ? menu : new MenuItem { Header = "Stations" };
        foreach (var s in player.Stations)
        {
            var item = new MenuItem { Header = Escape(s.Name), IsChecked = s.Id == player.Station?.Id };
            item.Click += async (_, _) => await ChangeStationAsync(s, true);
            stationsParent.Items.Add(item);
        }
        if (player.Stations.Count == 0) stationsParent.Items.Add(new MenuItem { Header = "No stations", IsEnabled = false });

        if (!stationsOnly)
        {
            menu.Items.Add(stationsParent);
            menu.Items.Add(Item("I'm tired of this song", async () => await player.TiredAsync(), player.Current != null));
            menu.Items.Add(new Separator());
            menu.Items.Add(Check("Keep on top", Topmost, SetTopmost));
            menu.Items.Add(Check("Play when the app starts", settings.PlayOnStartup, v => { settings.PlayOnStartup = v; settings.Save(); }));
            menu.Items.Add(Check("Start with Windows", StartupRegistration.IsEnabled, StartupRegistration.Set));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Sign out", SignOut, LoginView.Visibility != Visibility.Visible));
            menu.Items.Add(Item("Quit", Quit));
        }
        menu.IsOpen = true;
    }

    static string Escape(string header) => header.Replace("_", "__");

    static MenuItem Item(string header, Action action, bool enabled = true)
    {
        var item = new MenuItem { Header = Escape(header), IsEnabled = enabled };
        item.Click += (_, _) => action();
        return item;
    }

    static MenuItem Check(string header, bool value, Action<bool> set)
    {
        var item = new MenuItem { Header = header, IsCheckable = true, IsChecked = value };
        item.Click += (_, _) => set(item.IsChecked);
        return item;
    }

    // ---------- window behavior ----------

    void OnWindowMouseDown(object sender, MouseButtonEventArgs e)
    {
        var (left, top) = (Left, Top);
        try { DragMove(); } catch (InvalidOperationException) { return; }
        var moved = Math.Abs(Left - left) > 1 || Math.Abs(Top - top) > 1;
        if (moved) SavePosition();
        else if (IsWithin(e.OriginalSource as DependencyObject, ArtBorder) && player.Stations.Count > 0)
            OpenMenu(stationsOnly: true, ArtBorder);
    }

    static bool IsWithin(DependencyObject? node, DependencyObject target)
    {
        for (; node != null; node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
            if (node == target) return true;
        return false;
    }

    void OnWheel(object sender, MouseWheelEventArgs e)
    {
        if (PlayerView.Visibility != Visibility.Visible) return;
        ChangeVolume(e.Delta > 0 ? 0.05 : -0.05);
    }

    void ChangeVolume(double delta)
    {
        player.Volume += delta;
        settings.Volume = player.Volume;
        settings.Save();
        ShowStatus($"Volume {Math.Round(player.Volume * 100)}%");
    }

    void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (PlayerView.Visibility != Visibility.Visible) return;
        switch (e.Key)
        {
            case Key.Space: player.TogglePlay(); ShowState(); break;
            case Key.Right: _ = player.SkipAsync(); break;
            case Key.Up: ChangeVolume(0.05); break;
            case Key.Down: ChangeVolume(-0.05); break;
            case Key.Escape: Hide(); break;
            default: return;
        }
        e.Handled = true;
    }

    void OnMouseEnterWindow(object sender, MouseEventArgs e) => WindowButtons.Opacity = 1;
    void OnMouseLeaveWindow(object sender, MouseEventArgs e) => WindowButtons.Opacity = 0;

    void PlaceWindow()
    {
        WindowStartupLocation = WindowStartupLocation.Manual;
        if (settings.Left is double l && settings.Top is double t &&
            l >= SystemParameters.VirtualScreenLeft && t >= SystemParameters.VirtualScreenTop &&
            l + 40 <= SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth &&
            t + 40 <= SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight)
        {
            Left = l;
            Top = t;
            return;
        }
        var area = SystemParameters.WorkArea;
        Left = area.Right - Width - 16;
        Top = area.Bottom - Height - 16;
    }

    /// <summary>Changes height while keeping the bottom edge in place.</summary>
    void SetHeight(double h)
    {
        if (Math.Abs(Height - h) < 0.5) return;
        var bottom = Top + Height;
        Height = h;
        Top = Math.Max(SystemParameters.VirtualScreenTop, bottom - h);
    }

    void SavePosition()
    {
        // remember where the small player itself sits
        settings.Left = Left;
        settings.Top = LoginView.Visibility == Visibility.Visible ? Top + Height - PlayerHeight
            : historyOpen && historyAbove ? Top + HistoryHeight
            : Top;
        settings.Save();
    }

    // ---------- recently played ----------

    void OnHistoryClick(object sender, RoutedEventArgs e) => ToggleHistory();

    /// <summary>Opens the list below the player, or above it when there's no room below.</summary>
    void ToggleHistory(bool? open = null)
    {
        var want = open ?? !historyOpen;
        if (want == historyOpen) return;
        if (want)
        {
            RefreshHistory();
            historyAbove = Top + PlayerHeight + HistoryHeight > SystemParameters.WorkArea.Bottom;
            Grid.SetRow(PlayerView, historyAbove ? 1 : 0);
            Grid.SetRow(HistoryPanel, historyAbove ? 0 : 1);
            HistoryPanel.BorderThickness = historyAbove ? new Thickness(0, 0, 0, 1) : new Thickness(0, 1, 0, 0);
            HistoryPanel.Visibility = Visibility.Visible;
            if (historyAbove) Top -= HistoryHeight;
            Height = PlayerHeight + HistoryHeight;
        }
        else
        {
            HistoryPanel.Visibility = Visibility.Collapsed;
            if (historyAbove) Top += HistoryHeight;
            Height = PlayerHeight;
            Grid.SetRow(PlayerView, 0);
            Grid.SetRow(HistoryPanel, 1);
        }
        historyOpen = want;
        HistoryButton.Foreground = want ? LikedBrush : Brushes.White;
    }

    void RefreshHistory()
    {
        HistoryList.ItemsSource = null;
        HistoryList.ItemsSource = player.History.ToList();
        HistoryEmpty.Visibility = player.History.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    Track? HistoryTrackAt(object source) =>
        (ItemsControl.ContainerFromElement(HistoryList, source as DependencyObject) as ListBoxItem)?.DataContext as Track;

    void OnHistoryLeftClick(object sender, MouseButtonEventArgs e)
    {
        if (HistoryTrackAt(e.OriginalSource) is not { } t) return;
        if (t.Streams.Count > 0) player.PlayAgain(t);
        e.Handled = true;
    }

    void OnHistoryRightClick(object sender, MouseButtonEventArgs e)
    {
        if (HistoryTrackAt(e.OriginalSource) is not { } t) return;
        e.Handled = true;
        var menu = new ContextMenu { FontFamily = FontFamily, FontSize = 13 };
        menu.Items.Add(Item("Play again", () => player.PlayAgain(t), t.Streams.Count > 0));
        menu.Items.Add(Item(t.Liked ? "Thumbs up (already liked)" : "Thumbs up", async () => await player.RateAsync(t, true), !t.Liked));
        menu.Items.Add(Item("Thumbs down", async () => await player.RateAsync(t, false)));
        if (!string.IsNullOrEmpty(t.DetailUrl))
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Open on Pandora", () =>
            {
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(t.DetailUrl!) { UseShellExecute = true }); }
                catch (Exception ex) { Log.Write("Open link failed: " + ex.Message); }
            }));
        }
        menu.IsOpen = true;
    }

    void ToggleVisible()
    {
        if (IsVisible) Hide(); else ShowPlayerWindow();
    }

    public void ShowPlayerWindow()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!quitting)
        {
            e.Cancel = true; // the close box hides to the notification area; Quit is in the menus
            Hide();
        }
        base.OnClosing(e);
    }

    public void Quit()
    {
        if (quitting) return;
        quitting = true;
        SavePosition();
        tick.Stop();
        tray.Dispose();
        player.Dispose();
        Application.Current.Shutdown();
    }
}
