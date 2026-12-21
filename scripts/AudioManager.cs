using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using static SignalBus;
using static Global;
/// <summary>
/// Handles audio playback and manages the song queue.
/// </summary>
/// <remarks>
/// The queue always holds every song in the current directory, in play order. <see cref="_queueIndex"/> points at the
/// song that is currently playing, so skipping forward/back is just moving the index. Without shuffle the play order is
/// the directory order; with shuffle it is a random order starting at the song that was playing when shuffle was set up.
/// </remarks>
public partial class AudioManager : Node
{
    [Export]
    private Button _playPauseButton;
    [Export]
    private Button _skipBackButton;
    [Export]
    private Button _skipForwardButton;
    [Export]
    private Button _trackRepeatButton;
    [Export]
    private Button _shuffleButton;

    [Export]
    private Texture2D _trackNoRepeatIcon;
    [Export]
    private Texture2D _trackSingleRepeatIcon;
    [Export]
    private Texture2D _trackRepeatIcon;

    [Export]
    private Texture2D _playButtonTexture;
    [Export]
    private Texture2D _pauseButtonTexture;
    [Export]
    private Texture2D _shuffleButtonTexture;
    [Export]
    private Texture2D _noShuffleButtonTexture;

    /// <summary>
    /// Pressing skip back after this many seconds of playback restarts the current song instead of going to the previous one.
    /// </summary>
    private const float RestartThresholdSeconds = 1.0f;

    private AudioStreamPlayer _player;
    private readonly List<MusicResource> _queue = new();
    private int _queueIndex = -1;
    private bool _shuffleToggle;
    private readonly Random _random = new();
    private FileManager _fileManager;
    private enum TrackRepeat
    {
        NoRepeat,
        SingleTrackRepeat,
        PlaylistRepeat
    }
    private TrackRepeat _currentTrackRepeat;

    private MusicResource CurrentSong => _queueIndex >= 0 && _queueIndex < _queue.Count ? _queue[_queueIndex] : null;

    public override void _Ready()
    {
        _player = GetNode<AudioStreamPlayer>("AudioStreamPlayer");
        SigBus.MusicEntrySelected += MusicEntrySelected;
        _currentTrackRepeat = TrackRepeat.NoRepeat;
        _shuffleToggle = false;
        _fileManager = Global.FileManagerInstance;
    }

    /// <summary>
    /// Clear the queue and stop the music when a new directory is selected.
    /// </summary>
    private void NewDirectorySelected()
    {
        _player.Stop();
        _player.Stream = null;
        _queue.Clear();
        _queueIndex = -1;
    }

    /// <summary>
    /// When a music entry is selected from the song list, rebuild the queue around it and start playing it.
    /// </summary>
    private void MusicEntrySelected(MusicResource resource)
    {
        BuildQueue(resource);
        PlayCurrent();
    }

    /// <summary>
    /// Rebuilds the queue from the global music list so that <paramref name="current"/> is the song at <see cref="_queueIndex"/>.
    /// Without shuffle the queue is the directory order; with shuffle it is <paramref name="current"/> followed by every other song in random order.
    /// </summary>
    private void BuildQueue(MusicResource current)
    {
        _queue.Clear();
        if (_shuffleToggle)
        {
            _queue.AddRange(Instance.MusicResources.Where(song => song != current).OrderBy(_ => _random.Next()));
            _queue.Insert(0, current);
            _queueIndex = 0;
        }
        else
        {
            _queue.AddRange(Instance.MusicResources);
            _queueIndex = _queue.IndexOf(current);
        }
    }

    /// <summary>
    /// Reshuffles the whole queue for another pass in Playlist Repeat, making sure the song that just played is not first.
    /// </summary>
    private void Reshuffle()
    {
        var lastSong = CurrentSong;
        var shuffled = _queue.OrderBy(_ => _random.Next()).ToList();
        if (shuffled.Count > 1 && shuffled[0] == lastSong)
            (shuffled[0], shuffled[^1]) = (shuffled[^1], shuffled[0]);
        _queue.Clear();
        _queue.AddRange(shuffled);
    }

    /// <summary>
    /// Moves to the next song in the queue, wrapping around when Playlist Repeat is on.
    /// </summary>
    /// <returns>False if the end of the queue was reached and nothing should play next.</returns>
    private bool AdvanceQueue()
    {
        if (_queue.Count == 0) return false;
        if (_queueIndex + 1 < _queue.Count)
        {
            _queueIndex++;
            return true;
        }
        if (_currentTrackRepeat != TrackRepeat.PlaylistRepeat) return false;
        if (_shuffleToggle)
            Reshuffle();
        _queueIndex = 0;
        return true;
    }

    /// <summary>
    /// Moves to the previous song in the queue, wrapping around when Playlist Repeat is on.
    /// </summary>
    /// <returns>False if already at the start of the queue.</returns>
    private bool RewindQueue()
    {
        if (_queue.Count == 0) return false;
        if (_queueIndex > 0)
        {
            _queueIndex--;
            return true;
        }
        if (_currentTrackRepeat != TrackRepeat.PlaylistRepeat) return false;
        _queueIndex = _queue.Count - 1;
        return true;
    }

    /// <summary>
    /// Loads the song at <see cref="_queueIndex"/> into the AudioStreamPlayer, starts it from the beginning, and emits the SongChanged signal.
    /// </summary>
    private void PlayCurrent()
    {
        var song = CurrentSong;
        if (song == null) return;
        _player.Stop();
        var stream = _fileManager.LoadMusicResource(song.Path);
        if (stream == null)
        {
            _player.Stream = null;
            SetPlayButtonState(false);
            SigBus.EmitSignal(nameof(SigBus.SendNotification), 1, $"Could not play {song.Name}", 2.0f);
            return;
        }
        _player.Stream = stream;
        _fileManager.LoadAlbumArt(song);
        _player.Play(0.0f);
        SetPlayButtonState(true);
        SigBus.EmitSignal(nameof(SigBus.SongChanged), song);
    }

    /// <summary>
    /// Connected to the AudioStreamPlayer's <c>finished</c> signal: repeats the song, plays the next one, or stops at the end of the queue.
    /// </summary>
    private void OnSongFinished()
    {
        if (CurrentSong == null) return;
        if (_currentTrackRepeat == TrackRepeat.SingleTrackRepeat || AdvanceQueue())
        {
            PlayCurrent();
        }
        else
        {
            SetPlayButtonState(false);
        }
    }

    /// <summary>
    /// Toggles playback. If the queue has finished, the current song starts again from the beginning.
    /// </summary>
    public void TogglePlayPause()
    {
        if (_player.Stream == null) return;
        if (_player.Playing)
        {
            _player.StreamPaused = true;
            SetPlayButtonState(false);
        }
        else if (_player.StreamPaused)
        {
            _player.StreamPaused = false;
            SetPlayButtonState(true);
        }
        else
        {
            _player.Play(0.0f);
            SetPlayButtonState(true);
        }
    }

    private void SetPlayButtonState(bool playing)
    {
        _playPauseButton.Icon = playing ? _pauseButtonTexture : _playButtonTexture;
        _playPauseButton.TooltipText = playing ? "Pause" : "Play";
    }

    private void _playPauseButtonPressed()
    {
        TogglePlayPause();
    }

    private void _skipBackButtonPressed()
    {
        if (_player.Stream == null) return;
        if (_player.GetPlaybackPosition() > RestartThresholdSeconds || !RewindQueue())
        {
            if (_player.Playing)
                _player.Seek(0.0f);
            else
                PlayCurrent();
            return;
        }
        PlayCurrent();
    }

    /// <summary>
    /// Skips to the next song. Single Track Repeat only applies when a song finishes on its own, so skipping still moves on.
    /// </summary>
    private void _skipForwardButtonPressed()
    {
        if (_player.Stream == null) return;
        if (AdvanceQueue())
            PlayCurrent();
    }

    private void _trackRepeatButtonPressed()
    {
        switch (_currentTrackRepeat)
        {
            case TrackRepeat.NoRepeat:
                _currentTrackRepeat = TrackRepeat.SingleTrackRepeat;
                _trackRepeatButton.Icon = _trackSingleRepeatIcon;
                break;
            case TrackRepeat.SingleTrackRepeat:
                _currentTrackRepeat = TrackRepeat.PlaylistRepeat;
                _trackRepeatButton.Icon = _trackRepeatIcon;
                break;
            case TrackRepeat.PlaylistRepeat:
                _currentTrackRepeat = TrackRepeat.NoRepeat;
                _trackRepeatButton.Icon = _trackNoRepeatIcon;
                break;
        }
    }

    private void _shuffleButtonPressed()
    {
        _shuffleToggle = !_shuffleToggle;
        _shuffleButton.Icon = _shuffleToggle ? _shuffleButtonTexture : _noShuffleButtonTexture;
        if (CurrentSong != null)
            BuildQueue(CurrentSong);
    }
}
