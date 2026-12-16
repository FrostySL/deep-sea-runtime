using DeepSea.Core;
using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

/// <summary>
/// Drives spatialized 3D playback for the nearest active placed AmbientSound actors
/// using their authored Event="Spawned" SoundEffectSpecification (radii, volume, looping/periodic).
/// </summary>
internal sealed class AmbientSoundRuntime
{
    private const int MaxVoices = 6;

    private sealed class VoiceSlot
    {
        public AudioStreamPlayer3D Player { get; }
        public int ActorExportRef { get; set; }
        public string SpecName { get; set; } = "";
        public long Generation { get; set; }

        public VoiceSlot(Node parent, int index)
        {
            Player = new AudioStreamPlayer3D
            {
                Name = $"PlacedAmbient3D_{index}",
                Bus = AudioManager.WorldReverbBusName,
                AttenuationModel = AudioStreamPlayer3D.AttenuationModelEnum.Disabled,
                AttenuationFilterCutoffHz = AudioDirector.DryCutoffHz,
                AttenuationFilterDb = 0f
            };
            parent.AddChild(Player);
        }

        public void Release()
        {
            Generation++;
            ActorExportRef = 0;
            SpecName = "";
            Player.Stop();
            Player.Stream = null;
            Player.VolumeLinear = 0f;
        }
    }

    private readonly IReadOnlyList<ResolvedAmbientSource> _sources;
    private readonly AudioManager _audio;
    private readonly VoiceSlot[] _voices;
    private readonly Dictionary<int, (float Remaining, int ClipIndex)> _periodicTimers = new();
    private readonly HashSet<int> _selectedIds = new();
    private readonly Dictionary<int, VoiceSlot> _activeByActor = new();

    public int ResolvedSourceCount => _sources.Count;
    public int ActiveVoiceCount => _activeByActor.Count;
    public IReadOnlyList<string> GetActiveSpecNames() =>
        _activeByActor.Count == 0 ? Array.Empty<string>() : _activeByActor.Values.Where(v => v.SpecName.Length > 0).Select(v => v.SpecName).ToArray();

    public AmbientSoundRuntime(IReadOnlyList<LevelAmbientSound> actors, EffectsCatalog? catalog, AudioManager audio, Node hostParent)
    {
        _sources = SoundZoneGeometry.ResolveAmbientSources(actors, catalog);
        _audio = audio;
        var root = new Node3D { Name = "PlacedAmbientSounds" };
        hostParent.AddChild(root);
        _voices = new VoiceSlot[MaxVoices];
        for (int i = 0; i < MaxVoices; i++) _voices[i] = new VoiceSlot(root, i);
    }

    public void Update(float dt, Vector3 listenerPosition)
    {
        if (_sources.Count == 0) return;
        if (!_audio.CanPlayAmbient) { StopAll(); return; }

        var selected = SoundZoneGeometry.SelectNearestAmbientSources(
            _sources, new System.Numerics.Vector3(listenerPosition.X, listenerPosition.Y, listenerPosition.Z), MaxVoices);
        _selectedIds.Clear();
        for (int i = 0; i < selected.Count; i++) _selectedIds.Add(selected[i].Source.Actor.ActorExportRef);

        foreach (int actorRef in _activeByActor.Keys.ToArray())
        {
            if (_selectedIds.Contains(actorRef)) continue;
            _activeByActor[actorRef].Release();
            _activeByActor.Remove(actorRef);
            _periodicTimers.Remove(actorRef);
        }

        float safeDt = float.IsFinite(dt) && dt > 0f ? dt : 0f;
        for (int i = 0; i < selected.Count; i++)
        {
            var (source, dist) = selected[i];
            int actorRef = source.Actor.ActorExportRef;
            var binding = source.Binding;
            float gain = SoundZoneGeometry.ComputeAmbientLinearGain(binding, dist);
            if (!_activeByActor.TryGetValue(actorRef, out var slot))
            {
                slot = AllocateFreeSlot();
                if (slot is null) continue;
                slot.ActorExportRef = actorRef;
                slot.SpecName = binding.SpecName;
                slot.Player.GlobalPosition = new Vector3(source.Actor.Position.X, source.Actor.Position.Y, source.Actor.Position.Z);
                slot.Player.VolumeLinear = gain;
                _activeByActor[actorRef] = slot;
                StartClipOnSlot(slot, binding, clipIndex: 0, loop: binding.Looping);
                if (!binding.Looping && binding.RepeatIntervalSeconds.Max > 0f)
                    _periodicTimers[actorRef] = (SoundZoneGeometry.ComputePeriodicDelay(binding.RepeatIntervalSeconds, binding.SpecName, 1), 1);
                continue;
            }
            slot.Player.VolumeLinear = gain;
            if (!binding.Looping && binding.RepeatIntervalSeconds.Max > 0f && _periodicTimers.TryGetValue(actorRef, out var timer))
            {
                float rem = timer.Remaining - safeDt;
                if (rem <= 0f)
                {
                    if (!slot.Player.Playing) StartClipOnSlot(slot, binding, timer.ClipIndex, loop: false);
                    _periodicTimers[actorRef] = (SoundZoneGeometry.ComputePeriodicDelay(binding.RepeatIntervalSeconds, binding.SpecName, timer.ClipIndex + 1), timer.ClipIndex + 1);
                }
                else _periodicTimers[actorRef] = (rem, timer.ClipIndex);
            }
        }
    }

    public void StopAll()
    {
        foreach (var slot in _voices)
            slot.Release();
        _activeByActor.Clear();
        _periodicTimers.Clear();
    }

    private VoiceSlot? AllocateFreeSlot()
    {
        for (int i = 0; i < _voices.Length; i++)
            if (_voices[i].ActorExportRef == 0)
                return _voices[i];
        return null;
    }

    private void StartClipOnSlot(VoiceSlot slot, SoundEffectBinding binding, int clipIndex, bool loop)
    {
        if (binding.SoundNames.Count == 0) return;
        long gen = ++slot.Generation;
        int count = binding.SoundNames.Count;
        for (int offset = 0; offset < count; offset++)
        {
            string clip = binding.SoundNames[(clipIndex + offset) % count];
            if (string.IsNullOrWhiteSpace(clip)) continue;

            if (_audio.TryGetEmbeddedStream(clip, loop, out var embeddedStream))
            {
                if (slot.Generation != gen || !_audio.CanPlayAmbient) return;
                slot.Player.Stream = embeddedStream;
                slot.Player.Play();
                return;
            }

            if (_audio.FindChapterFsbMatch(clip) is { } fsbMatch)
            {
                _ = _audio.DecodeFsbAsync(fsbMatch, stream =>
                {
                    if (slot.Generation != gen || !_audio.CanPlayAmbient || !GodotObject.IsInstanceValid(slot.Player)) return;
                    slot.Player.Stream = stream;
                    slot.Player.Play();
                }, loop, maxSeconds: loop ? 45 : 20);
                return;
            }
        }
    }
}
