using System;
using System.Threading;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Media.Control;
using Windows.Storage.Streams;
using Manager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using Status = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace MusicBar
{
    internal sealed class MediaState
    {
        public bool Available, Playing, CanPrevious, CanNext, CanToggle;
        public string Title = String.Empty, Artist = String.Empty, Album = String.Empty;
        public byte[] Cover;
    }

    internal sealed class MediaBridge
    {
        // Never fall back to the global session: that could send a command to a browser.
        private const string SourceId = "ru.yandex.desktop.music";
        private volatile Manager manager;
        private readonly object readLock = new object();
        private Task<MediaState> pendingRead;
        private string coverKey;
        private byte[] cover;
        private DateTime retryAt;

        // A small adapter for the WinRT types in the system's split .winmd files.
        // Bound each operation so that a stalled provider cannot block later polls.
        private static async Task<T> WinAsync<T>(IAsyncOperation<T> operation)
        {
            var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            operation.Completed = (sender, status) =>
            {
                try
                {
                    if (status == AsyncStatus.Canceled) result.TrySetCanceled();
                    else result.TrySetResult(sender.GetResults());
                }
                catch (Exception ex) { result.TrySetException(ex); }
            };
            using (var limit = new CancellationTokenSource(3000))
            using (limit.Token.Register(() =>
            {
                if (!result.TrySetCanceled()) return;
                try { operation.Cancel(); } catch (Exception) { }
            }))
                return await result.Task.ConfigureAwait(false);
        }

        private async Task<Session> FindAsync()
        {
            var current = manager;
            if (current == null)
            {
                current = await WinAsync(Manager.RequestAsync()).ConfigureAwait(false);
                manager = current;
            }
            Session fallback = null;
            foreach (var session in current.GetSessions())
            {
                if (!String.Equals(session.SourceAppUserModelId, SourceId, StringComparison.OrdinalIgnoreCase))
                    continue;
                var info = session.GetPlaybackInfo();
                if (info == null || info.PlaybackStatus == Status.Closed) continue;
                if (info.PlaybackStatus == Status.Playing) return session;
                if (fallback == null || info.PlaybackStatus == Status.Paused) fallback = session;
            }
            return fallback;
        }

        private static async Task<byte[]> LoadCoverAsync(IRandomAccessStreamReference thumbnail)
        {
            using (var stream = await WinAsync(thumbnail.OpenReadAsync()).ConfigureAwait(false))
            {
                ulong size = stream.Size;
                if (size == 0 || size > 8388608) return null;
                using (var reader = new DataReader(stream.GetInputStreamAt(0)))
                {
                    uint length = await WinAsync<uint>(reader.LoadAsync((uint)size)).ConfigureAwait(false);
                    if (length != size) return null;
                    var bytes = new byte[length];
                    reader.ReadBytes(bytes);
                    return bytes;
                }
            }
        }

        internal async Task<MediaState> ReadAsync()
        {
            Task<MediaState> request;
            lock (readLock)
            {
                if (pendingRead == null || pendingRead.IsCompleted)
                    pendingRead = ReadCoreAsync();
                request = pendingRead;
            }
            return await request.ConfigureAwait(false);
        }

        private async Task<MediaState> ReadCoreAsync()
        {
            try
            {
                var session = await FindAsync().ConfigureAwait(false);
                if (session == null)
                {
                    cover = null;
                    coverKey = null;
                    return new MediaState();
                }
                var info = session.GetPlaybackInfo();
                var controls = info.Controls;
                var state = new MediaState();
                state.Available = true;
                state.Playing = info.PlaybackStatus == Status.Playing;
                state.CanNext = controls.IsNextEnabled;
                state.CanPrevious = controls.IsPreviousEnabled;
                state.CanToggle = controls.IsPlayPauseToggleEnabled ||
                    (state.Playing ? controls.IsPauseEnabled : controls.IsPlayEnabled);

                var props = await WinAsync(session.TryGetMediaPropertiesAsync()).ConfigureAwait(false);
                if (props == null) return state;
                state.Title = props.Title ?? String.Empty;
                state.Artist = props.Artist ?? String.Empty;
                state.Album = props.AlbumTitle ?? String.Empty;
                string key = state.Title + "\0" + state.Artist + "\0" + state.Album;
                if (key != coverKey)
                {
                    cover = null;
                    coverKey = key;
                    retryAt = DateTime.MinValue;
                }
                if (cover == null && DateTime.UtcNow >= retryAt)
                {
                    try
                    {
                        var thumbnail = props.Thumbnail;
                        if (thumbnail != null) cover = await LoadCoverAsync(thumbnail).ConfigureAwait(false);
                    }
                    catch (Exception) { retryAt = DateTime.UtcNow.AddSeconds(5); }
                }
                state.Cover = cover;
                return state;
            }
            catch (Exception)
            {
                // Windows may revoke the session between enumeration and reading it.
                manager = null;
                return new MediaState();
            }
        }

        internal async Task<bool> SendAsync(string action)
        {
            try
            {
                var session = await FindAsync().ConfigureAwait(false);
                if (session == null) return false;
                var info = session.GetPlaybackInfo();
                var controls = info.Controls;
                if (action == "next" && controls.IsNextEnabled)
                    return await WinAsync(session.TrySkipNextAsync()).ConfigureAwait(false);
                if (action == "previous" && controls.IsPreviousEnabled)
                    return await WinAsync(session.TrySkipPreviousAsync()).ConfigureAwait(false);
                if (action == "toggle")
                {
                    if (controls.IsPlayPauseToggleEnabled)
                        return await WinAsync(session.TryTogglePlayPauseAsync()).ConfigureAwait(false);
                    if (info.PlaybackStatus == Status.Playing)
                        return controls.IsPauseEnabled && await WinAsync(session.TryPauseAsync()).ConfigureAwait(false);
                    return controls.IsPlayEnabled && await WinAsync(session.TryPlayAsync()).ConfigureAwait(false);
                }
                return false;
            }
            catch (Exception)
            {
                manager = null;
                return false;
            }
        }
    }
}
