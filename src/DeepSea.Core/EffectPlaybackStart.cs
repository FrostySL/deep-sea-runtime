namespace DeepSea.Core;

/// <summary>Starts all prepared sound layers together when the script polls its playback dependency.</summary>
public sealed class EffectPlaybackStart
{
    private readonly List<Task> _preparations = [];
    private readonly List<Action> _layers = [];
    private ulong? _lastFrame;
    private double _sceneSeconds;
    private double? _holdUntil;

    /// <summary>Holds the prepared one-shots together if the mixer outruns the scene during a long frame.</summary>
    public bool ShouldHold(ulong frame, double sceneDelta, double playbackSeconds)
    {
        // All layers observe the same decision. Their first frame submits sample zero.
        if (_lastFrame is null) _lastFrame = frame;
        if (frame == _lastFrame) return _holdUntil.HasValue;
        _lastFrame = frame;
        _sceneSeconds += sceneDelta;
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

    public void AddLayer(Action play) => _layers.Add(play);

    internal void Track(Task preparation)
    {
        if (!preparation.IsCompleted) _preparations.Add(preparation);
    }

    internal bool TryStart()
    {
        if (_preparations.Any(task => !task.IsCompleted)) return false;
        _preparations.Clear();
        foreach (var play in _layers) play();
        _layers.Clear();
        return true;
    }
}
