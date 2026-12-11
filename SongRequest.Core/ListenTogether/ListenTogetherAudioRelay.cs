using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace SongRequestDesktopV2Rewrite.ListenTogether;

/// <summary>
/// Host-side relay: taps the post-EQ mixer, encodes one Ogg/Opus stream and
/// uploads it over WebSocket. Local playback stays fully intact; this is a
/// passive capture of exactly what leaves the speakers.
/// </summary>
public sealed class ListenTogetherAudioRelay : IDisposable
{
    private readonly MusicEngine _music;
    private readonly ListenTogetherClient _client;
    private CancellationTokenSource? _cts;
    private Task? _runTask;
    private EventHandler<float[]>? _captureHandler;
    private CapturingSampleProvider? _captureProvider;
    private Action<bool>? _playStateHandler;
    private int _disposed;

    public ListenTogetherAudioRelay(MusicEngine music, ListenTogetherClient client)
    {
        _music = music;
        _client = client;
    }

    public bool IsLive { get; private set; }
    public string? LastError { get; private set; }
    public event Action? StatusChanged;

    public void Start(string lobbyId, int qualityKbps)
    {
        Stop();
        if (string.IsNullOrWhiteSpace(lobbyId)) return;
        ListenTogetherDiagnostics.Record("relay: starting");
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _runTask = Task.Run(async () =>
        {
            int quality = ListenTogetherAudioQuality.Normalize(qualityKbps);
            while (!token.IsCancellationRequested)
            {
                await RunAsync(lobbyId, quality, token).ConfigureAwait(false);
                if (token.IsCancellationRequested) break;
                ListenTogetherDiagnostics.Record("relay: reconnecting");
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(2), token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        });
    }

    private async Task RunAsync(string lobbyId, int qualityKbps, CancellationToken ct)
    {
        ClientWebSocket? socket = null;
        Process? encoder = null;
        var pcm = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(64)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false,
        });
        try
        {
            socket = new ClientWebSocket();
            string token = _client.ConfigAccessor()?.ListenTogetherMachineToken ?? string.Empty;
            await socket.ConnectAsync(
                new Uri(_client.BuildRelayWebSocketUrl(lobbyId, token)), ct).ConfigureAwait(false);
            IsLive = true;
            LastError = null;
            StatusChanged?.Invoke();

            encoder = StartEncoder(qualityKbps, _music.Format.SampleRate,
                _music.Format.Channels);
            var sendLock = new SemaphoreSlim(1, 1);
            var stdoutTask = PumpEncoderAsync(encoder, socket, sendLock, ct);
            var stdinTask = PumpPcmAsync(encoder, pcm.Reader, ct);
            var syncTask = SendSyncAsync(socket, sendLock, ct);

            AttachCapture(pcm.Writer);
            await Task.WhenAny(stdoutTask, stdinTask, syncTask, Task.Delay(Timeout.Infinite, ct))
                .ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            ListenTogetherDiagnostics.Record("relay: " + ex.Message);
        }
        finally
        {
            DetachCapture();
            pcm.Writer.TryComplete();
            try { encoder?.Kill(entireProcessTree: true); } catch { }
            encoder?.Dispose();
            if (socket != null)
            {
                try
                {
                    if (socket.State == WebSocketState.Open)
                        await socket.CloseAsync(WebSocketCloseStatus.NormalClosure,
                            "stopped", CancellationToken.None).ConfigureAwait(false);
                }
                catch { }
                socket.Dispose();
            }
            IsLive = false;
            ListenTogetherDiagnostics.Record("relay: stopped");
            StatusChanged?.Invoke();
        }
    }

    private static Process StartEncoder(int qualityKbps, int sampleRate, int channels)
    {
        string ffmpeg = FFmpegLocator.FindFfmpeg()
            ?? throw new FileNotFoundException("FFmpeg is required for ListenTogether relay.");
        var psi = new ProcessStartInfo
        {
            FileName = ffmpeg,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        void Arg(string value) => psi.ArgumentList.Add(value);
        Arg("-hide_banner");
        Arg("-loglevel"); Arg("error");
        Arg("-f"); Arg("f32le");
        Arg("-ar"); Arg(Math.Max(8000, sampleRate).ToString());
        Arg("-ac"); Arg(Math.Clamp(channels, 1, 2).ToString());
        Arg("-i"); Arg("pipe:0");
        Arg("-c:a"); Arg("libopus");
        Arg("-b:a"); Arg($"{qualityKbps}k");
        Arg("-ar"); Arg("48000");
        Arg("-ac"); Arg("2");
        Arg("-f"); Arg("ogg");
        Arg("pipe:1");

        var process = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start the ListenTogether encoder.");
        process.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrEmpty(e.Data))
                Debug.WriteLine($"[lt-relay] {e.Data}");
        };
        process.BeginErrorReadLine();
        return process;
    }

    private static async Task PumpPcmAsync(Process encoder, ChannelReader<byte[]> reader,
        CancellationToken ct)
    {
        await foreach (var chunk in reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            await encoder.StandardInput.BaseStream.WriteAsync(chunk, ct).ConfigureAwait(false);
            await encoder.StandardInput.BaseStream.FlushAsync(ct).ConfigureAwait(false);
        }
    }

    private static async Task PumpEncoderAsync(Process encoder, ClientWebSocket socket,
        SemaphoreSlim sendLock, CancellationToken ct)
    {
        var buffer = new byte[4096];
        var stdout = encoder.StandardOutput.BaseStream;
        int read;
        while ((read = await stdout.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            await sendLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await socket.SendAsync(new ArraySegment<byte>(buffer, 0, read),
                    WebSocketMessageType.Binary, true, ct).ConfigureAwait(false);
            }
            finally
            {
                sendLock.Release();
            }
        }
    }

    private async Task SendSyncAsync(ClientWebSocket socket, SemaphoreSlim sendLock,
        CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var song = _music.CurrentSong;
            // The relay can outlive the queue row (for example after the host
            // clears the room queue). Never advertise a now-playing track that
            // is no longer part of the authoritative host queue. Match by the
            // shared item id because the engine may play a clone of the row.
            string? itemId = song?.ListenTogetherItemId;
            bool currentInQueue = false;
            if (!string.IsNullOrWhiteSpace(itemId))
            {
                lock (_music.Queue)
                {
                    currentInQueue = _music.Queue.Any(item =>
                        string.Equals(item.ListenTogetherItemId, itemId,
                            StringComparison.Ordinal));
                }
            }
            string? trackId = currentInQueue ? itemId : null;
            var payload = JsonSerializer.Serialize(new
            {
                type = "sync",
                trackId,
                title = trackId == null ? null : song?.Title,
                artist = trackId == null ? null : song?.Artist,
                positionMs = trackId == null
                    ? 0
                    : (long)Math.Max(0, _music.CurrentPosition.TotalMilliseconds),
                playing = trackId != null && _music.IsPlaying,
                utc = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            });
            await sendLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await socket.SendAsync(Encoding.UTF8.GetBytes(payload),
                    WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
            }
            finally
            {
                sendLock.Release();
            }
            await Task.Delay(500, ct).ConfigureAwait(false);
        }
    }

    private void AttachCapture(ChannelWriter<byte[]> writer)
    {
        DetachCapture();
        _captureHandler = (_, samples) =>
        {
            if (samples.Length == 0) return;
            var bytes = new byte[samples.Length * sizeof(float)];
            Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
            writer.TryWrite(bytes);
        };
        _playStateHandler = _ => AttachCapture(writer);
        _music.PlayStateChanged += _playStateHandler;
        _captureProvider = _music.CapturingProvider;
        if (_captureProvider != null)
            _captureProvider.SamplesCaptured += _captureHandler;
    }

    private void DetachCapture()
    {
        if (_captureProvider != null && _captureHandler != null)
            _captureProvider.SamplesCaptured -= _captureHandler;
        if (_playStateHandler != null)
            _music.PlayStateChanged -= _playStateHandler;
        _captureProvider = null;
        _captureHandler = null;
        _playStateHandler = null;
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        try { _cts?.Dispose(); } catch { }
        _cts = null;
        DetachCapture();
        IsLive = false;
        StatusChanged?.Invoke();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Stop();
    }
}
