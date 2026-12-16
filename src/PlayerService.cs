using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Threading;
using PandoraMini.Pandora;
using Windows.Media;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage.Streams;

namespace PandoraMini;

/// <summary>
/// Plays a station's queue with Windows' own media player, which also gives us the
/// Windows media overlay, lock screen controls and keyboard media keys.
/// </summary>
public sealed class PlayerService : IDisposable
{
    readonly PandoraClient client;
    readonly Dispatcher ui;
    readonly MediaPlayer mp;
    readonly SystemMediaTransportControls smtc;
    readonly Queue<Track> queue = new();
    readonly List<Track> history = new();
    Track? replaying;
    DateTime queueFetchedAt;
    int streamIndex, failures;
    bool wantPlay, busy, currentFailed;

    public IReadOnlyList<Station> Stations { get; set; } = Array.Empty<Station>();
    public Station? Station { get; private set; }
    public Track? Current { get; private set; }
    public bool WantsToPlay => wantPlay;
    public TimeSpan Position => mp.PlaybackSession.Position;
    public TimeSpan Duration => mp.PlaybackSession.NaturalDuration;
    public double Volume { get => mp.Volume; set => mp.Volume = Math.Clamp(value, 0, 1); }

    public event Action? TrackChanged;
    public event Action? StateChanged;
    public event Action<string>? Status;
    public event Action? HistoryChanged;

    /// <summary>Songs played before the current one, newest first.</summary>
    public IReadOnlyList<Track> History => history;

    public PlayerService(PandoraClient client, Dispatcher ui)
    {
        this.client = client;
        this.ui = ui;
        mp = new MediaPlayer { AudioCategory = MediaPlayerAudioCategory.Media, AutoPlay = false };
        mp.CommandManager.IsEnabled = false; // we drive the Windows media controls ourselves
        smtc = mp.SystemMediaTransportControls;
        smtc.IsEnabled = true;
        smtc.IsPlayEnabled = true;
        smtc.IsPauseEnabled = true;
        smtc.IsNextEnabled = true;
        smtc.IsPreviousEnabled = false;
        smtc.ButtonPressed += (sender, e) => ui.InvokeAsync(() =>
        {
            switch (e.Button)
            {
                case SystemMediaTransportControlsButton.Play: Play(); break;
                case SystemMediaTransportControlsButton.Pause: Pause(); break;
                case SystemMediaTransportControlsButton.Next: _ = SkipAsync(); break;
            }
        });
        mp.MediaEnded += (_, _) => ui.InvokeAsync(() => { _ = AdvanceAsync(true); });
        mp.MediaFailed += (_, e) => ui.InvokeAsync(() => OnFailed(e.ErrorMessage));
        mp.MediaOpened += (_, _) => ui.InvokeAsync(() => failures = 0);
        mp.PlaybackSession.PlaybackStateChanged += (_, _) => ui.InvokeAsync(OnStateChanged);
    }

    public Task SelectStationAsync(Station station, bool play)
    {
        Station = station;
        queue.Clear();
        return AdvanceAsync(play);
    }

    public void Play()
    {
        if (Current == null || currentFailed)
        {
            if (Station != null) _ = AdvanceAsync(true);
            return;
        }
        wantPlay = true;
        mp.Play();
        StateChanged?.Invoke();
    }

    public void Pause()
    {
        wantPlay = false;
        mp.Pause();
        StateChanged?.Invoke();
    }

    public void TogglePlay()
    {
        if (wantPlay) Pause(); else Play();
    }

    public Task SkipAsync() => AdvanceAsync(true);

    public async Task LikeAsync()
    {
        var t = Current;
        if (t == null || t.Liked) return;
        try
        {
            await client.AddFeedbackAsync(t, true);
            t.Liked = true;
            TrackChanged?.Invoke();
        }
        catch (Exception ex) { Status?.Invoke(PandoraClient.Describe(ex)); }
    }

    public async Task DislikeAsync()
    {
        var t = Current;
        if (t == null) return;
        try { await client.AddFeedbackAsync(t, false); }
        catch (Exception ex) { Status?.Invoke(PandoraClient.Describe(ex)); return; }
        await AdvanceAsync(true);
    }

    public async Task TiredAsync()
    {
        var t = Current;
        if (t == null) return;
        try { await client.SleepSongAsync(t); }
        catch (Exception ex) { Status?.Invoke(PandoraClient.Describe(ex)); return; }
        await AdvanceAsync(true);
        Status?.Invoke("Okay, that song is shelved for a month.");
    }

    /// <summary>Starts the current song over (Pandora's "replay").</summary>
    public void Restart()
    {
        if (Current == null || currentFailed) return;
        mp.PlaybackSession.Position = TimeSpan.Zero;
        if (!wantPlay) Play();
    }

    /// <summary>Plays a song from the history again, using its saved link (Pandora's links expire after a while).</summary>
    public void PlayAgain(Track track)
    {
        if (Station == null) return;
        var previous = currentFailed ? null : Current;
        history.Remove(track);
        Current = track;
        replaying = track;
        streamIndex = 0;
        Load(true);
        UpdateSmtc();
        TrackChanged?.Invoke();
        if (previous != null && previous != track) PushHistory(previous); else HistoryChanged?.Invoke();
    }

    public async Task RateAsync(Track track, bool positive)
    {
        try
        {
            await client.AddFeedbackAsync(track, positive);
            track.Liked = positive;
            if (!positive) Status?.Invoke("Thumbs down saved.");
            TrackChanged?.Invoke();
            HistoryChanged?.Invoke();
        }
        catch (Exception ex) { Status?.Invoke(PandoraClient.Describe(ex)); }
    }

    void PushHistory(Track? track)
    {
        if (track == null) return;
        history.RemoveAll(h => h.TrackToken == track.TrackToken);
        history.Insert(0, track);
        if (history.Count > 20) history.RemoveRange(20, history.Count - 20);
        HistoryChanged?.Invoke();
    }

    /// <summary>Developer aid for layout snapshots.</summary>
    public void SetPreviewHistory(IEnumerable<Track> tracks)
    {
        history.Clear();
        history.AddRange(tracks);
        HistoryChanged?.Invoke();
    }

    public void Stop()
    {
        wantPlay = false;
        mp.Pause();
        mp.Source = null;
        queue.Clear();
        history.Clear();
        HistoryChanged?.Invoke();
        Current = null;
        Station = null;
        Stations = Array.Empty<Station>();
        smtc.DisplayUpdater.ClearAll();
        smtc.DisplayUpdater.Update();
        smtc.PlaybackStatus = MediaPlaybackStatus.Closed;
        TrackChanged?.Invoke();
        StateChanged?.Invoke();
    }

    async Task AdvanceAsync(bool play)
    {
        if (busy || Station == null) return;
        busy = true;
        var previous = currentFailed ? null : Current;
        try
        {
            // Pandora's audio links expire, so don't play from an old queue
            if (queue.Count > 0 && DateTime.UtcNow - queueFetchedAt > TimeSpan.FromMinutes(45)) queue.Clear();
            if (queue.Count == 0)
            {
                foreach (var t in await client.GetPlaylistAsync(Station)) queue.Enqueue(t);
                queueFetchedAt = DateTime.UtcNow;
            }
            if (queue.Count == 0)
            {
                Status?.Invoke("Pandora didn't send any songs for this station.");
                return;
            }
            Current = queue.Dequeue();
            replaying = null;
            streamIndex = 0;
            Load(play);
            PushHistory(previous);
            UpdateSmtc();
            TrackChanged?.Invoke();
        }
        catch (Exception ex)
        {
            Status?.Invoke(PandoraClient.Describe(ex));
        }
        finally
        {
            busy = false;
        }
    }

    void Load(bool play)
    {
        wantPlay = play;
        currentFailed = false;
        mp.Source = MediaSource.CreateFromUri(new Uri(Current!.Streams[streamIndex].Url));
        if (play) mp.Play();
        StateChanged?.Invoke();
    }

    void OnFailed(string message)
    {
        Log.Write($"Playback failed (stream {streamIndex}): {message}");
        if (Current != null && streamIndex + 1 < Current.Streams.Count)
        {
            streamIndex++;
            Load(wantPlay);
            return;
        }
        if (Current != null && Current == replaying)
        {
            replaying = null;
            currentFailed = true; // keep the dead link out of the history
            _ = AdvanceAsync(true);
            Status?.Invoke("That song's Pandora link has expired, so it can't be replayed.");
            return;
        }
        queue.Clear();
        if (++failures >= 4)
        {
            failures = 0;
            currentFailed = true;
            wantPlay = false;
            StateChanged?.Invoke();
            Status?.Invoke("Couldn't play songs from Pandora. Press play to try again.");
            return;
        }
        _ = AdvanceAsync(wantPlay);
    }

    void OnStateChanged()
    {
        smtc.PlaybackStatus = mp.PlaybackSession.PlaybackState switch
        {
            MediaPlaybackState.Playing => MediaPlaybackStatus.Playing,
            MediaPlaybackState.Paused => MediaPlaybackStatus.Paused,
            MediaPlaybackState.Opening or MediaPlaybackState.Buffering => MediaPlaybackStatus.Changing,
            _ => MediaPlaybackStatus.Stopped,
        };
        StateChanged?.Invoke();
    }

    void UpdateSmtc()
    {
        var t = Current;
        if (t == null) return;
        var d = smtc.DisplayUpdater;
        d.ClearAll();
        d.Type = MediaPlaybackType.Music;
        d.MusicProperties.Title = t.Title;
        d.MusicProperties.Artist = t.Artist;
        d.MusicProperties.AlbumTitle = t.Album;
        if (!string.IsNullOrEmpty(t.ArtUrl) && Uri.TryCreate(t.ArtUrl, UriKind.Absolute, out var art))
            d.Thumbnail = RandomAccessStreamReference.CreateFromUri(art);
        d.Update();
    }

    public void Dispose() => mp.Dispose();
}
