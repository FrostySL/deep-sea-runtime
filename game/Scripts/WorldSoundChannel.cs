using DeepSea.Core;
using Godot;

namespace DeepSea.Game;

/// <summary>One reusable voice with either listener-relative or world-space playback.</summary>
internal sealed class WorldSoundChannel
{
    private readonly AudioStreamPlayer _flat;
    private readonly AudioStreamPlayer3D _spatial;
    private SoundEffectRequest? _request;
    private Func<Vector3?>? _followSource;
    private bool _positioned;
    private float _gain;
    private float _currentOcclusion;
    private long _generation;

    private long _reservedId;
    private EffectPlaybackStart? _clock;
    private Action? _cancelStart;
    private double _sceneDelay;
    private bool _pendingDelayedStart;
    private double _pendingDelayRemaining;
    private AudioStream? _pendingStream;
    private Action<AudioStream>? _pendingPlayAction;

    internal bool IsPendingDelay => _pendingDelayedStart;
    internal double PendingDelayRemaining => _pendingDelayedStart ? Math.Max(0, _pendingDelayRemaining) : 0;
    internal string? ActiveSpecName => _request?.SpecName;
    internal bool IsPlaying => _positioned ? _spatial.Playing : _flat.Playing;

    public WorldSoundChannel(Node owner, string name, Action? finished = null)
    {
        _flat = new AudioStreamPlayer
        {
            Name = name,
            Bus = AudioManager.MasterBusName
        };
        _spatial = new AudioStreamPlayer3D
        {
            Name = $"{name}3D",
            Bus = AudioManager.WorldReverbBusName,
            AttenuationModel = AudioStreamPlayer3D.AttenuationModelEnum.Disabled,
            AttenuationFilterCutoffHz = AudioDirector.DryCutoffHz,
            AttenuationFilterDb = 0f
        };
        owner.AddChild(_flat);
        owner.AddChild(_spatial);
        void OnFinished()
        {
            _clock = null;
            _positioned = false;
            _followSource = null;
            _request = null;
            _currentOcclusion = 0f;
            finished?.Invoke();
        }
        _flat.Finished += OnFinished;
        _spatial.Finished += OnFinished;
    }

    public Action<AudioStream> Prepare(float volumeDb, SoundEffectRequest? request = null,
        Func<Vector3?>? locateSource = null, EffectPlaybackStart? start = null, Action<AudioStream>? onStarted = null,
        double delaySeconds = 0, float fromPosition = 0f, bool isRadio = false)
    {
        if (start is not null && request is not null)
        {
            _cancelStart?.Invoke();
            _cancelStart = null;
            _pendingDelayedStart = false;
            _pendingDelayRemaining = 0;
            _pendingStream = null;
            _pendingPlayAction = null;
            long reservation = ++_generation;
            _reservedId = request.RequestId;
            return stream =>
            {
                if (_generation != reservation) return;
                if (delaySeconds > 0) _clock = start;
                _cancelStart = start.AddLayer(() =>
                {
                    if (_generation != reservation) return;
                    _cancelStart = null;
                    Prepare(volumeDb, request, locateSource, onStarted: onStarted, fromPosition: fromPosition, isRadio: isRadio)(stream);
                    if (!request.Looping)
                    {
                        _clock = start;
                        _sceneDelay = delaySeconds;
                    }
                }, delaySeconds);
            };
        }
        if (double.IsFinite(delaySeconds) && delaySeconds > 0)
        {
            Stop();
            long reservation = ++_generation;
            _reservedId = request?.RequestId ?? 0;
            _pendingDelayedStart = true;
            _pendingDelayRemaining = delaySeconds;
            _pendingStream = null;
            _pendingPlayAction = readyStream =>
                Prepare(volumeDb, request, locateSource, start: null, onStarted: onStarted,
                    delaySeconds: 0, fromPosition: fromPosition, isRadio: isRadio)(readyStream);
            return stream =>
            {
                if (_generation != reservation) return;
                if (_pendingDelayedStart && _pendingDelayRemaining > 1e-6)
                {
                    _pendingStream = stream;
                    return;
                }
                _pendingDelayedStart = false;
                _pendingDelayRemaining = 0;
                _pendingStream = null;
                var play = _pendingPlayAction;
                _pendingPlayAction = null;
                play?.Invoke(stream);
            };
        }
        Stop();
        _request = request;
        _flat.Bus = isRadio ? AudioManager.RadioBusName : AudioManager.MasterBusName;
        _spatial.Bus = isRadio ? AudioManager.RadioBusName : AudioManager.WorldReverbBusName;
        if (request is not null && SoundEffectRange.IsBounded(request) && locateSource?.Invoke() is Vector3 position)
        {
            _positioned = true;
            _gain = Mathf.DbToLinear(volumeDb);
            _spatial.GlobalPosition = position;
            UpdatePosition();
            if (request.AttachToSource) _followSource = locateSource;
        }
        else
        {
            _flat.VolumeDb = volumeDb;
        }

        long generation = _generation;
        return stream =>
        {
            // A stop, map transition or slot reuse can precede an FSB decode's completion.
            if (_generation != generation) return;
            if (_positioned)
            {
                _spatial.Stream = stream;
                _spatial.Play(fromPosition);
            }
            else
            {
                _flat.Stream = stream;
                _flat.Play(fromPosition);
            }
            onStarted?.Invoke(stream);
        };
    }

    public void UpdateScenePlayback(double delta, bool useMixerClock)
    {
        if (_pendingDelayedStart)
        {
            double safeDelta = double.IsFinite(delta) && delta > 0 ? delta : 0;
            _pendingDelayRemaining -= safeDelta;
            if (_pendingDelayRemaining <= 1e-6 && _pendingStream is { } readyStream)
            {
                var play = _pendingPlayAction;
                _pendingDelayedStart = false;
                _pendingDelayRemaining = 0;
                _pendingStream = null;
                _pendingPlayAction = null;
                play?.Invoke(readyStream);
            }
            return;
        }
        if (_clock is null) return;
        bool paused = _positioned ? _spatial.StreamPaused : _flat.StreamPaused;
        double position = 0;
        // Movie Maker advances the recorded mix by the fixed frame step even when encoding stalls.
        if (useMixerClock)
        {
            position = _positioned ? _spatial.GetPlaybackPosition() : _flat.GetPlaybackPosition();
            if (position > 0) position += AudioServer.GetTimeSinceLastMix() + _sceneDelay;
        }
        bool hold = _clock.ShouldHold(Engine.GetProcessFrames(), delta, position);
        if (hold == paused) return;
        if (_positioned) _spatial.StreamPaused = hold;
        else _flat.StreamPaused = hold;
    }

    public void UpdatePosition(float dt = 0f, Func<Vector3, Vector3, float>? occlusionProbe = null)
    {
        if (!_positioned || _request is null) return;
        if (_followSource?.Invoke() is Vector3 source)
            _spatial.GlobalPosition = source;

        var viewport = _spatial.GetViewport();
        var listener = viewport?.GetAudioListener3D()?.GetListenerTransform().Origin ??
            viewport?.GetCamera3D()?.GetCameraTransform().Origin;
        if (listener is Vector3 position)
        {
            float dist = position.DistanceTo(_spatial.GlobalPosition);
            float targetOcclusion = occlusionProbe is not null ? occlusionProbe(position, _spatial.GlobalPosition) : 0f;
            float safeDt = float.IsFinite(dt) && dt >= 0f ? dt : 0f;
            AudioDirector.ComputeOccludedChannelGainAndCutoff(
                _currentOcclusion,
                targetOcclusion,
                safeDt,
                out _currentOcclusion,
                out float occGain,
                out float cutoffHz);
            _spatial.VolumeLinear = _gain * SoundEffectRange.Gain(_request, dist) * occGain;
            _spatial.AttenuationFilterCutoffHz = cutoffHz;
            _spatial.AttenuationFilterDb = _currentOcclusion > 0.02f ? -14f * _currentOcclusion : 0f;
        }
    }

    public bool Stop(long requestId = 0)
    {
        bool active = requestId == 0 || requestId == _request?.RequestId;
        bool cancelledReserved = requestId == 0 || requestId == _reservedId || (_reservedId == 0 && active);
        if (cancelledReserved)
        {
            _generation++;
            _reservedId = 0;
            _cancelStart?.Invoke();
            _cancelStart = null;
            _sceneDelay = 0;
            _pendingDelayedStart = false;
            _pendingDelayRemaining = 0;
            _pendingStream = null;
            _pendingPlayAction = null;
        }
        if (!active) return requestId != 0 && cancelledReserved;
        _clock = null;
        _request = null;
        _followSource = null;
        _positioned = false;
        _currentOcclusion = 0f;
        _spatial.AttenuationFilterCutoffHz = AudioDirector.DryCutoffHz;
        _spatial.AttenuationFilterDb = 0f;
        _flat.Stop();
        _flat.Stream = null;
        _spatial.Stop();
        _spatial.Stream = null;
        return true;
    }

    public void Release()
    {
        Stop();
        _flat.QueueFree();
        _spatial.QueueFree();
    }
}
