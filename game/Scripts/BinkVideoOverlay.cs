using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using Godot;

namespace DeepSea.Game;

/// <summary>
/// Fullscreen Bink (.bik) video overlay backed by out-of-process ffmpeg pipes with
/// synchronized audio/delta presentation clock and safe async pipe draining.
/// </summary>
internal sealed partial class BinkVideoOverlay : CanvasLayer
{
    private const int OverlayLayer = 50;
    private const int AudioSampleRate = 44100;
    private const int AudioChannels = 2;
    private const int MaxBufferedVideoFrames = 8;
    private const int MaxBufferedAudioChunks = 64;
    private const int AudioReadBufferBytes = 8192;

    private readonly record struct BikHeaderInfo(
        int Width,
        int Height,
        double Fps,
        int AudioTrackCount);

    private static bool _loggedMissingFfmpeg;

    private ColorRect? _backdrop;
    private TextureRect? _videoRect;
    private AudioStreamPlayer? _audioPlayer;
    private AudioStreamGeneratorPlayback? _audioPlayback;
    private int _audioBufferCapacityFrames;
    private Image? _frameImage;
    private ImageTexture? _frameTexture;

    private Process? _videoProcess;
    private Process? _audioProcess;
    private CancellationTokenSource? _playbackCts;
    private Channel<byte[]>? _videoChannel;
    private Channel<Vector2[]>? _audioChannel;
    private ConcurrentBag<byte[]>? _framePool;
    private Vector2[]? _pendingAudioChunk;
    private int _pendingAudioOffset;

    private int _width;
    private int _height;
    private double _fps = 30.0;
    private double _clockSeconds;
    private double _audioStartupWaitSeconds;
    private long _audioFramesPushed;
    private long _nextReadFrameIndex;
    private long _presentedFrameCount;
    private volatile bool _audioStreamEof;
    private bool _useAudioClock;
    private bool _audioFallbackToDelta;

    public event Action<string>? MovieCompleted;

    public bool IsPlaying { get; private set; }
    public string? ActiveMoviePath { get; private set; }

    public override void _Ready()
    {
        Layer = OverlayLayer;
        Visible = false;
        EnsureVisuals();
    }

    public override void _Process(double delta)
    {
        Advance(delta);
    }

    public override void _ExitTree()
    {
        StopAndCleanup();
    }

    public bool StartMovie(string bikPath, bool localizedAudio = false, int audioTrackIndex = 0)
    {
        StopAndCleanup();
        EnsureVisuals();

        if (string.IsNullOrWhiteSpace(bikPath) || !File.Exists(bikPath))
            return false;

        if (!TryReadBikHeader(bikPath, out var header))
        {
            GD.PushWarning($"Could not read Bink header for '{bikPath}'; skipping movie playback.");
            return false;
        }

        string? ffmpegPath = DiscoverFfmpegPath();
        if (ffmpegPath is null)
        {
            if (!_loggedMissingFfmpeg)
            {
                _loggedMissingFfmpeg = true;
                GD.PushWarning("ffmpeg was not found (checked DEEPSEA_FFMPEG_PATH, PATH, and WinGet packages); skipping Bink movie playback.");
            }
            return false;
        }

        int frameByteCount;
        try
        {
            frameByteCount = checked(header.Width * header.Height * 4);
        }
        catch (OverflowException)
        {
            return false;
        }

        _width = header.Width;
        _height = header.Height;
        _fps = header.Fps;
        _clockSeconds = 0.0;
        _audioStartupWaitSeconds = 0.0;
        _audioFramesPushed = 0;
        _nextReadFrameIndex = 0;
        _presentedFrameCount = 0;
        _pendingAudioChunk = null;
        _pendingAudioOffset = 0;

        _framePool = new ConcurrentBag<byte[]>();
        _videoChannel = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(MaxBufferedVideoFrames)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleWriter = true,
            SingleReader = true
        });
        _playbackCts = new CancellationTokenSource();
        CancellationToken ct = _playbackCts.Token;

        var videoPsi = CreateFfmpegStartInfo(ffmpegPath);
        videoPsi.ArgumentList.Add("-nostdin");
        videoPsi.ArgumentList.Add("-hide_banner");
        videoPsi.ArgumentList.Add("-loglevel");
        videoPsi.ArgumentList.Add("error");
        videoPsi.ArgumentList.Add("-i");
        videoPsi.ArgumentList.Add(bikPath);
        videoPsi.ArgumentList.Add("-map");
        videoPsi.ArgumentList.Add("0:v:0");
        videoPsi.ArgumentList.Add("-f");
        videoPsi.ArgumentList.Add("rawvideo");
        videoPsi.ArgumentList.Add("-pix_fmt");
        videoPsi.ArgumentList.Add("rgba");
        videoPsi.ArgumentList.Add("-");

        try
        {
            _videoProcess = Process.Start(videoPsi);
        }
        catch (Exception ex)
        {
            GD.PushWarning($"Failed to launch ffmpeg for '{bikPath}': {ex.Message}");
            StopAndCleanup();
            return false;
        }

        if (_videoProcess is null)
        {
            StopAndCleanup();
            return false;
        }

        _ = ReadVideoStdoutAsync(_videoProcess, _videoChannel, _framePool, frameByteCount, ct);
        _ = DrainStderrAsync(_videoProcess.StandardError, "video", ct);

        bool silentAudio = AudioServer.GetDriverName().Equals("Dummy", StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrEmpty(Engine.GetWriteMoviePath());
        bool wantAudio = !silentAudio && header.AudioTrackCount > 0;
        _useAudioClock = wantAudio;
        _audioFallbackToDelta = !wantAudio;
        _audioStreamEof = !wantAudio;

        if (wantAudio)
            TryStartAudioStream(ffmpegPath, bikPath, header.AudioTrackCount, localizedAudio, audioTrackIndex, ct);

        ActiveMoviePath = bikPath;
        IsPlaying = true;
        Visible = true;
        return true;
    }

    public void Advance(double delta, bool syncFastForward = false)
    {
        if (!IsPlaying)
            return;

        double safeDelta = delta > 0.0 && double.IsFinite(delta) ? delta : 0.0;
        PumpAudioFrames();

        if (!syncFastForward && _useAudioClock && !_audioFallbackToDelta)
        {
            if (_audioFramesPushed > 0 && _audioPlayback is not null)
            {
                int available = _audioPlayback.GetFramesAvailable();
                int buffered = Math.Max(0, _audioBufferCapacityFrames - available);
                long played = Math.Max(0, _audioFramesPushed - buffered);
                double audioPts = played / (double)AudioSampleRate;
                if (audioPts > _clockSeconds)
                    _clockSeconds = audioPts;

                if (_audioStreamEof && buffered == 0)
                    _audioFallbackToDelta = true;
            }
            else
            {
                _audioStartupWaitSeconds += safeDelta;
                if (_audioStreamEof || _audioStartupWaitSeconds >= 0.5)
                {
                    _audioFallbackToDelta = true;
                    _clockSeconds += safeDelta;
                }
            }
        }
        else
        {
            _clockSeconds += safeDelta;
        }

        PresentDueVideoFrames(syncFastForward);
        CheckForCompletion(safeDelta, syncFastForward);
    }

    public void StopAndCleanup()
    {
        IsPlaying = false;
        ActiveMoviePath = null;
        Visible = false;

        var cts = _playbackCts;
        _playbackCts = null;
        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
        }

        _videoChannel?.Writer.TryComplete();
        _audioChannel?.Writer.TryComplete();

        TerminateProcess(ref _videoProcess);
        TerminateProcess(ref _audioProcess);

        cts?.Dispose();

        _videoChannel = null;
        _audioChannel = null;
        _pendingAudioChunk = null;
        _pendingAudioOffset = 0;

        if (_audioPlayer is not null && GodotObject.IsInstanceValid(_audioPlayer))
        {
            _audioPlayer.Stop();
            _audioPlayer.Stream = null;
        }
        _audioPlayback = null;
        _audioBufferCapacityFrames = 0;

        if (_videoRect is not null && GodotObject.IsInstanceValid(_videoRect))
            _videoRect.Texture = null;

        _frameTexture?.Dispose();
        _frameTexture = null;
        _frameImage?.Dispose();
        _frameImage = null;

        if (_framePool is not null)
        {
            while (_framePool.TryTake(out _)) { }
            _framePool = null;
        }
    }

    private void EnsureVisuals()
    {
        Layer = OverlayLayer;

        if (_backdrop is null || !GodotObject.IsInstanceValid(_backdrop))
        {
            _backdrop = new ColorRect
            {
                Name = "BinkBackdrop",
                Color = Colors.Black,
                AnchorLeft = 0f,
                AnchorTop = 0f,
                AnchorRight = 1f,
                AnchorBottom = 1f,
                MouseFilter = Control.MouseFilterEnum.Ignore
            };
            AddChild(_backdrop);
        }

        if (_videoRect is null || !GodotObject.IsInstanceValid(_videoRect))
        {
            _videoRect = new TextureRect
            {
                Name = "BinkVideoRect",
                AnchorLeft = 0f,
                AnchorTop = 0f,
                AnchorRight = 1f,
                AnchorBottom = 1f,
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                MouseFilter = Control.MouseFilterEnum.Ignore
            };
            AddChild(_videoRect);
        }

        if (_audioPlayer is null || !GodotObject.IsInstanceValid(_audioPlayer))
        {
            _audioPlayer = new AudioStreamPlayer
            {
                Name = "BinkAudioPlayer"
            };
            AddChild(_audioPlayer);
        }
    }

    private void TryStartAudioStream(
        string ffmpegPath,
        string bikPath,
        int audioTrackCount,
        bool localizedAudio,
        int audioTrackIndex,
        CancellationToken ct)
    {
        if (_audioPlayer is null)
        {
            _useAudioClock = false;
            _audioFallbackToDelta = true;
            _audioStreamEof = true;
            return;
        }

        var generator = new AudioStreamGenerator
        {
            MixRate = AudioSampleRate,
            BufferLength = 0.5f
        };
        _audioPlayer.Stream = generator;
        _audioPlayer.Play();
        _audioPlayback = _audioPlayer.GetStreamPlayback() as AudioStreamGeneratorPlayback;
        _audioBufferCapacityFrames = _audioPlayback?.GetFramesAvailable() ?? 0;

        if (_audioPlayback is null || _audioBufferCapacityFrames <= 0)
        {
            _audioPlayer.Stop();
            _audioPlayer.Stream = null;
            _audioPlayback = null;
            _useAudioClock = false;
            _audioFallbackToDelta = true;
            _audioStreamEof = true;
            return;
        }

        int track = audioTrackIndex > 0 ? Math.Clamp(audioTrackIndex, 0, audioTrackCount - 1) : 0;
        _ = localizedAudio;

        _audioChannel = Channel.CreateBounded<Vector2[]>(new BoundedChannelOptions(MaxBufferedAudioChunks)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleWriter = true,
            SingleReader = true
        });

        var audioPsi = CreateFfmpegStartInfo(ffmpegPath);
        audioPsi.ArgumentList.Add("-nostdin");
        audioPsi.ArgumentList.Add("-hide_banner");
        audioPsi.ArgumentList.Add("-loglevel");
        audioPsi.ArgumentList.Add("error");
        audioPsi.ArgumentList.Add("-i");
        audioPsi.ArgumentList.Add(bikPath);
        audioPsi.ArgumentList.Add("-map");
        audioPsi.ArgumentList.Add($"0:a:{track}?");
        audioPsi.ArgumentList.Add("-vn");
        audioPsi.ArgumentList.Add("-f");
        audioPsi.ArgumentList.Add("f32le");
        audioPsi.ArgumentList.Add("-ac");
        audioPsi.ArgumentList.Add("2");
        audioPsi.ArgumentList.Add("-ar");
        audioPsi.ArgumentList.Add(AudioSampleRate.ToString(System.Globalization.CultureInfo.InvariantCulture));
        audioPsi.ArgumentList.Add("-");

        try
        {
            _audioProcess = Process.Start(audioPsi);
        }
        catch (Exception ex)
        {
            GD.PushWarning($"Failed to launch ffmpeg audio for '{bikPath}': {ex.Message}");
            _audioProcess = null;
        }

        if (_audioProcess is null)
        {
            _audioPlayer.Stop();
            _audioPlayer.Stream = null;
            _audioPlayback = null;
            _audioChannel = null;
            _useAudioClock = false;
            _audioFallbackToDelta = true;
            _audioStreamEof = true;
            return;
        }

        _ = ReadAudioStdoutAsync(_audioProcess, _audioChannel, () => _audioStreamEof = true, ct);
        _ = DrainStderrAsync(_audioProcess.StandardError, "audio", ct);
    }

    private void PumpAudioFrames()
    {
        if (_audioPlayback is null || _audioChannel is null)
            return;

        int available = _audioPlayback.GetFramesAvailable();
        while (available > 0)
        {
            if (_pendingAudioChunk is null || _pendingAudioOffset >= _pendingAudioChunk.Length)
            {
                if (!_audioChannel.Reader.TryRead(out var nextChunk))
                    break;
                _pendingAudioChunk = nextChunk;
                _pendingAudioOffset = 0;
            }

            int remaining = _pendingAudioChunk.Length - _pendingAudioOffset;
            int toPush = Math.Min(available, remaining);
            if (toPush == _pendingAudioChunk.Length && _pendingAudioOffset == 0)
            {
                _audioPlayback.PushBuffer(_pendingAudioChunk);
                _pendingAudioOffset = _pendingAudioChunk.Length;
            }
            else
            {
                for (int i = 0; i < toPush; i++)
                    _audioPlayback.PushFrame(_pendingAudioChunk[_pendingAudioOffset + i]);
                _pendingAudioOffset += toPush;
            }

            _audioFramesPushed += toPush;
            available -= toPush;
        }
    }

    private void PresentDueVideoFrames(bool syncFastForward)
    {
        if (_videoChannel is null || _videoRect is null)
            return;

        long targetFrameIndex = (long)Math.Floor(_clockSeconds * _fps);
        byte[]? latestFrame = null;

        while (_nextReadFrameIndex <= targetFrameIndex)
        {
            if (_videoChannel.Reader.TryRead(out byte[]? frame))
            {
                if (latestFrame is not null)
                    _framePool?.Add(latestFrame);
                latestFrame = frame;
                _nextReadFrameIndex++;
                continue;
            }

            if (!syncFastForward || _videoChannel.Reader.Completion.IsCompleted)
                break;

            try
            {
                CancellationToken ct = _playbackCts?.Token ?? CancellationToken.None;
                if (!_videoChannel.Reader.WaitToReadAsync(ct).AsTask().Wait(TimeSpan.FromMilliseconds(2000)))
                    break;
            }
            catch
            {
                break;
            }
        }

        if (latestFrame is null)
            return;

        if (_frameImage is null || _frameTexture is null)
        {
            _frameImage = Image.CreateFromData(_width, _height, false, Image.Format.Rgba8, latestFrame);
            _frameTexture = ImageTexture.CreateFromImage(_frameImage);
            _videoRect.Texture = _frameTexture;
        }
        else
        {
            _frameImage.SetData(_width, _height, false, Image.Format.Rgba8, latestFrame);
            _frameTexture.Update(_frameImage);
        }

        _presentedFrameCount = _nextReadFrameIndex;
        _framePool?.Add(latestFrame);
    }

    private void CheckForCompletion(double safeDelta, bool syncFastForward)
    {
        if (_videoChannel is null)
            return;

        if (!_videoChannel.Reader.Completion.IsCompleted || _videoChannel.Reader.TryPeek(out _))
            return;

        double expectedEndSeconds = _presentedFrameCount > 0 ? _presentedFrameCount / _fps : 0.0;
        if (_presentedFrameCount == 0 || _clockSeconds >= expectedEndSeconds || safeDelta <= 0.0 ||
            (syncFastForward && IsProcessExited(_videoProcess)))
        {
            string? completedPath = ActiveMoviePath;
            StopAndCleanup();
            if (!string.IsNullOrEmpty(completedPath))
                MovieCompleted?.Invoke(completedPath);
        }
    }

    private static bool IsProcessExited(Process? process)
    {
        if (process is null)
            return true;
        try
        {
            return process.HasExited;
        }
        catch
        {
            return true;
        }
    }

    private static async Task ReadVideoStdoutAsync(
        Process process,
        Channel<byte[]> channel,
        ConcurrentBag<byte[]> pool,
        int frameByteCount,
        CancellationToken ct)
    {
        try
        {
            Stream stdout = process.StandardOutput.BaseStream;
            while (!ct.IsCancellationRequested)
            {
                if (!pool.TryTake(out byte[]? frame) || frame.Length != frameByteCount)
                    frame = new byte[frameByteCount];

                int read = await ReadExactAsync(stdout, frame, frameByteCount, ct).ConfigureAwait(false);
                if (read < frameByteCount)
                {
                    pool.Add(frame);
                    break;
                }

                await channel.Writer.WriteAsync(frame, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            GD.PushWarning($"Bink video stream reader stopped: {ex.Message}");
        }
        finally
        {
            channel.Writer.TryComplete();
        }
    }

    private static async Task ReadAudioStdoutAsync(
        Process process,
        Channel<Vector2[]> channel,
        Action markEof,
        CancellationToken ct)
    {
        const int bytesPerStereoFrame = AudioChannels * sizeof(float);
        byte[] buffer = new byte[AudioReadBufferBytes];
        int carryBytes = 0;

        try
        {
            Stream stdout = process.StandardOutput.BaseStream;
            while (!ct.IsCancellationRequested)
            {
                int read = await stdout.ReadAsync(buffer.AsMemory(carryBytes, buffer.Length - carryBytes), ct)
                    .ConfigureAwait(false);
                if (read <= 0)
                    break;

                int totalBytes = carryBytes + read;
                int completeFrames = totalBytes / bytesPerStereoFrame;
                int consumedBytes = completeFrames * bytesPerStereoFrame;

                if (completeFrames > 0)
                {
                    var samples = new Vector2[completeFrames];
                    for (int i = 0; i < completeFrames; i++)
                    {
                        int offset = i * bytesPerStereoFrame;
                        float left = BinaryPrimitives.ReadSingleLittleEndian(buffer.AsSpan(offset, 4));
                        float right = BinaryPrimitives.ReadSingleLittleEndian(buffer.AsSpan(offset + 4, 4));
                        samples[i] = new Vector2(left, right);
                    }
                    await channel.Writer.WriteAsync(samples, ct).ConfigureAwait(false);
                }

                carryBytes = totalBytes - consumedBytes;
                if (carryBytes > 0)
                    Buffer.BlockCopy(buffer, consumedBytes, buffer, 0, carryBytes);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            GD.PushWarning($"Bink audio stream reader stopped: {ex.Message}");
        }
        finally
        {
            markEof();
            channel.Writer.TryComplete();
        }
    }

    private static async Task DrainStderrAsync(StreamReader stderr, string streamLabel, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                string? line = await stderr.ReadLineAsync(ct).ConfigureAwait(false);
                if (line is null)
                    break;
                if (!string.IsNullOrWhiteSpace(line))
                    GD.PushWarning($"ffmpeg ({streamLabel}): {line}");
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
        }
    }

    private static async Task<int> ReadExactAsync(Stream stream, byte[] buffer, int count, CancellationToken ct)
    {
        int totalRead = 0;
        while (totalRead < count)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(totalRead, count - totalRead), ct).ConfigureAwait(false);
            if (read <= 0)
                break;
            totalRead += read;
        }
        return totalRead;
    }

    private static ProcessStartInfo CreateFfmpegStartInfo(string ffmpegPath) => new()
    {
        FileName = ffmpegPath,
        UseShellExecute = false,
        CreateNoWindow = true,
        RedirectStandardOutput = true,
        RedirectStandardError = true
    };

    private static void TerminateProcess(ref Process? process)
    {
        var proc = process;
        process = null;
        if (proc is null)
            return;

        try
        {
            if (!proc.HasExited)
                proc.Kill(entireProcessTree: true);
        }
        catch
        {
        }
        finally
        {
            proc.Dispose();
        }
    }

    private static bool TryReadBikHeader(string bikPath, out BikHeaderInfo header)
    {
        header = default;
        try
        {
            Span<byte> buf = stackalloc byte[44];
            using var fs = new FileStream(bikPath, FileMode.Open, System.IO.FileAccess.Read, FileShare.Read);
            int read = fs.Read(buf);
            if (read < 44)
                return false;

            bool isBik1 = buf[0] == (byte)'B' && buf[1] == (byte)'I' && buf[2] == (byte)'K';
            bool isKb2 = buf[0] == (byte)'K' && buf[1] == (byte)'B' && buf[2] == (byte)'2';
            if (!isBik1 && !isKb2)
                return false;

            bool bigEndian = buf[3] == (byte)'b';
            uint width = ReadU32(buf.Slice(20, 4), bigEndian);
            uint height = ReadU32(buf.Slice(24, 4), bigEndian);
            uint fpsNum = ReadU32(buf.Slice(28, 4), bigEndian);
            uint fpsDen = ReadU32(buf.Slice(32, 4), bigEndian);
            uint audioTracks = ReadU32(buf.Slice(40, 4), bigEndian);

            if (width == 0 || width > 16384 || height == 0 || height > 16384)
                return false;

            double fps = (fpsNum > 0 && fpsDen > 0) ? (double)fpsNum / fpsDen : 30.0;
            if (!double.IsFinite(fps) || fps <= 0.0)
                fps = 30.0;
            fps = Math.Clamp(fps, 1.0, 240.0);

            header = new BikHeaderInfo((int)width, (int)height, fps, (int)Math.Min(audioTracks, 64u));
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static uint ReadU32(ReadOnlySpan<byte> span, bool bigEndian) =>
        bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(span) : BinaryPrimitives.ReadUInt32LittleEndian(span);

    internal static string? DiscoverFfmpegPath()
    {
        string exeName = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";

        string? envOverride = System.Environment.GetEnvironmentVariable("DEEPSEA_FFMPEG_PATH");
        if (!string.IsNullOrWhiteSpace(envOverride))
        {
            string trimmed = envOverride.Trim().Trim('"');
            if (File.Exists(trimmed))
                return trimmed;
            if (Directory.Exists(trimmed))
            {
                string candidate = Path.Combine(trimmed, exeName);
                if (File.Exists(candidate))
                    return candidate;
            }
        }

        string? pathEnv = System.Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (string rawDir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                string dir = rawDir.Trim().Trim('"');
                if (dir.Length == 0)
                    continue;
                string candidate = Path.Combine(dir, exeName);
                if (File.Exists(candidate))
                    return candidate;
            }
        }

        if (OperatingSystem.IsWindows())
        {
            string localAppData = System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(localAppData))
            {
                string winGetLink = Path.Combine(localAppData, "Microsoft", "WinGet", "Links", exeName);
                if (File.Exists(winGetLink))
                    return winGetLink;

                string packagesRoot = Path.Combine(localAppData, "Microsoft", "WinGet", "Packages");
                if (Directory.Exists(packagesRoot))
                {
                    try
                    {
                        foreach (string pkgDir in Directory.EnumerateDirectories(packagesRoot, "Gyan.FFmpeg*"))
                        {
                            foreach (string found in Directory.EnumerateFiles(pkgDir, exeName, SearchOption.AllDirectories))
                                return found;
                        }
                    }
                    catch
                    {
                    }
                }
            }

            string programFiles = System.Environment.GetFolderPath(System.Environment.SpecialFolder.ProgramFiles);
            if (!string.IsNullOrWhiteSpace(programFiles))
            {
                string pfCandidate = Path.Combine(programFiles, "ffmpeg", "bin", exeName);
                if (File.Exists(pfCandidate))
                    return pfCandidate;
            }
        }

        return null;
    }
}
