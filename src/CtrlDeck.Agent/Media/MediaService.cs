using CtrlDeck.Agent.Actions;
using CtrlDeck.Agent.Input;
using CtrlDeck.Agent.Util;
using CtrlDeck.Protocol;
using Windows.Media.Control;
using GsmtcManager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;
using GsmtcSession = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;

namespace CtrlDeck.Agent.Media;

/// <summary>
/// Now playing via WinRT GlobalSystemMediaTransportControlsSessionManager (current session) and
/// media commands with a media-key fallback when no session takes them.
/// </summary>
internal sealed class MediaService : IMediaExecutor, IDisposable
{
    private readonly Action<StatePatch> _publish;
    private readonly IInputExecutor _input;
    private readonly SemaphoreSlim _updateGate = new(1, 1);
    private GsmtcManager? _manager;
    private GsmtcSession? _session;
    private string? _artTrackKey;
    private string? _art;
    private int _updateQueued;

    public MediaService(Action<StatePatch> publish, IInputExecutor input)
    {
        _publish = publish;
        _input = input;
    }

    public async Task StartAsync()
    {
        try
        {
            _manager = await GsmtcManager.RequestAsync();
            _manager.CurrentSessionChanged += (_, _) => Attach();
            _manager.SessionsChanged += (_, _) => Attach();
            Attach();
            await UpdateAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Warn("media session manager unavailable", ex);
            _publish(new StatePatch { Media = new MediaState(false, false) });
        }
    }

    private void Attach()
    {
        var current = _manager?.GetCurrentSession();
        var old = Interlocked.Exchange(ref _session, current);
        if (!ReferenceEquals(old, current))
        {
            if (old is not null)
            {
                old.MediaPropertiesChanged -= OnChanged;
                old.PlaybackInfoChanged -= OnChanged;
            }
            if (current is not null)
            {
                current.MediaPropertiesChanged += OnChanged;
                current.PlaybackInfoChanged += OnChanged;
            }
        }
        QueueUpdate();
    }

    private void OnChanged(GsmtcSession sender, object args) => QueueUpdate();

    private void QueueUpdate()
    {
        // collapse bursts: at most one update waiting behind the running one
        if (Interlocked.Exchange(ref _updateQueued, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            try
            {
                await UpdateAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.Warn("media update failed", ex);
            }
        });
    }

    /// <summary>Reads the current session and publishes media state.</summary>
    public async Task UpdateAsync()
    {
        await _updateGate.WaitAsync().ConfigureAwait(false);
        try
        {
            Interlocked.Exchange(ref _updateQueued, 0);
            var session = _session;
            if (session is null)
            {
                _publish(new StatePatch { Media = new MediaState(false, false) });
                return;
            }
            var info = session.GetPlaybackInfo();
            GlobalSystemMediaTransportControlsSessionMediaProperties? props = null;
            try
            {
                props = await session.TryGetMediaPropertiesAsync();
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
            {
                // the app closed between the event and the read
            }
            var state = new MediaState(
                Available: true,
                Playing: info?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
                App: session.SourceAppUserModelId,
                Title: NullIfEmpty(props?.Title),
                Artist: NullIfEmpty(props?.Artist),
                Album: NullIfEmpty(props?.AlbumTitle),
                CanNext: info?.Controls?.IsNextEnabled ?? false,
                CanPrevious: info?.Controls?.IsPreviousEnabled ?? false);

            var key = State.StateAggregator.TrackKey(state);
            if (key != _artTrackKey)
            {
                _artTrackKey = key;
                _art = null;
            }
            if (_art is null && props?.Thumbnail is { } thumb)
                _art = await ReadThumbnailAsync(thumb).ConfigureAwait(false);
            _publish(new StatePatch { Media = state with { ArtDataUrl = _art } });
        }
        finally
        {
            _updateGate.Release();
        }
    }

    private static async Task<string?> ReadThumbnailAsync(Windows.Storage.Streams.IRandomAccessStreamReference reference)
    {
        try
        {
            using var stream = await reference.OpenReadAsync();
            using var input = stream.AsStreamForRead();
            using var buffer = new MemoryStream();
            await input.CopyToAsync(buffer).ConfigureAwait(false);
            return ImageData.ToJpegDataUrl(buffer.ToArray(), 256);
        }
        catch (Exception ex)
        {
            Log.Warn("thumbnail read failed", ex);
            return null;
        }
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    public async Task<ActionOutcome> MediaAsync(MediaCommand command, CancellationToken ct)
    {
        var session = _manager?.GetCurrentSession();
        if (session is not null)
        {
            try
            {
                var done = command switch
                {
                    MediaCommand.PlayPause => await session.TryTogglePlayPauseAsync(),
                    MediaCommand.Next => await session.TrySkipNextAsync(),
                    MediaCommand.Previous => await session.TrySkipPreviousAsync(),
                    MediaCommand.Stop => await session.TryStopAsync(),
                    _ => false,
                };
                if (done) return ActionOutcome.Success;
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
            {
                Log.Warn($"media {command} via session failed; using media key", ex);
            }
        }
        var key = command switch
        {
            MediaCommand.Next => "MediaNext",
            MediaCommand.Previous => "MediaPrevious",
            MediaCommand.Stop => "MediaStop",
            _ => "MediaPlayPause",
        };
        return _input.SendChords(HotkeyParser.Parse(key));
    }

    public void Dispose()
    {
        var s = Interlocked.Exchange(ref _session, null);
        if (s is not null)
        {
            s.MediaPropertiesChanged -= OnChanged;
            s.PlaybackInfoChanged -= OnChanged;
        }
        _updateGate.Dispose();
    }
}
