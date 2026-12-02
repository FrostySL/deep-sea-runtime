namespace DeepSea.Core;

/// <summary>Starts all prepared sound layers together when the script polls its playback dependency.</summary>
public sealed class EffectPlaybackStart
{
    private readonly List<Task> _preparations = [];
    private readonly List<Action> _layers = [];

    public void AddLayer(Action play) => _layers.Add(play);

    internal void Track(Task preparation)
    {
        if (!preparation.IsCompleted) _preparations.Add(preparation);
    }

    internal bool TryStart()
    {
        if (_preparations.Any(task => !task.IsCompleted)) return false;
        foreach (var play in _layers) play();
        _layers.Clear();
        return true;
    }
}
