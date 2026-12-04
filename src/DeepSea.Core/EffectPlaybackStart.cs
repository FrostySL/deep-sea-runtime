namespace DeepSea.Core;

/// <summary>Starts prepared sound layers on one scene clock when the script polls its playback dependency.</summary>
public sealed class EffectPlaybackStart
{
    private sealed class Layer(Action play, double delay)
    {
        public Action Play { get; } = play;
        public double Delay { get; } = delay;
    }

    private readonly List<Task> _preparations = [];
    private readonly List<Layer> _layers = [];
    private bool _ready;
    private bool _submitted;
    private ulong? _lastFrame;
    private double _sceneSeconds;
    private double? _holdUntil;

    /// <summary>Holds the prepared one-shots together if the mixer outruns the scene during a long frame.</summary>
    public bool ShouldHold(ulong frame, double sceneDelta, double playbackSeconds)
    {
        if (!_ready && _layers.Count != 0) return false;
        // All layers observe the same decision. Their first frame submits sample zero.
        if (_lastFrame is null) _lastFrame = frame;
        if (frame == _lastFrame) return _holdUntil.HasValue;
        _lastFrame = frame;
        _sceneSeconds += sceneDelta;
        if (_ready) SubmitDueLayers();
        if (_holdUntil is double until)
        {
            if (_sceneSeconds >= until) _holdUntil = null;
        }
        // Tolerate ordinary differences between the render frame and mixer block boundaries.
        else if (playbackSeconds - _sceneSeconds > 0.075)
        {
            _holdUntil = playbackSeconds;
        }
        return _holdUntil.HasValue;
    }

    public Action AddLayer(Action play, double delaySeconds = 0)
    {
        var layer = new Layer(play, delaySeconds);
        _layers.Add(layer);
        return () => _layers.Remove(layer);
    }

    internal void Track(Task preparation)
    {
        if (!preparation.IsCompleted) _preparations.Add(preparation);
    }

    internal bool TryStart()
    {
        if (!_ready)
        {
            if (_preparations.Any(task => !task.IsCompleted)) return false;
            _preparations.Clear();
            _ready = true;
            SubmitDueLayers();
        }
        return _submitted || _layers.Count == 0;
    }

    private void SubmitDueLayers()
    {
        for (int i = 0; i < _layers.Count;)
        {
            var layer = _layers[i];
            if (_sceneSeconds + 1e-6 < layer.Delay)
            {
                i++;
                continue;
            }
            _layers.RemoveAt(i);
            layer.Play();
            _submitted = true;
        }
    }
}
