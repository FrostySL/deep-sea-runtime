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
    private readonly record struct SourceKey(int ActorExportRef, string SpecKey);

    private sealed class VoiceSlot
    {
        public AudioStreamPlayer3D Player { get; }
        public bool InUse { get; set; }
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
            InUse = false;
            SpecName = "";
            Player.Stop();
            Player.Stream = null;
            Player.VolumeLinear = 0f;
        }
    }

    private readonly IReadOnlyList<ResolvedAmbientSource> _sources;
    private readonly AudioManager _audio;
    private readonly VoiceSlot[] _voices;
    private readonly Dictionary<SourceKey, (float Remaining, int ClipIndex)> _periodicTimers = new();
    private readonly HashSet<SourceKey> _selectedKeys = new();
    private readonly Dictionary<SourceKey, VoiceSlot> _activeByKey = new();

    public int ResolvedSourceCount => _sources.Count;
    public int ActiveVoiceCount => _activeByKey.Count;
    public IReadOnlyList<string> GetActiveSpecNames() =>
        _activeByKey.Count == 0 ? Array.Empty<string>() : _activeByKey.Values.Where(v => v.SpecName.Length > 0).Select(v => v.SpecName).ToArray();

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
        _selectedKeys.Clear();
        for (int i = 0; i < selected.Count; i++) _selectedKeys.Add(KeyOf(selected[i].Source));

        foreach (var key in _activeByKey.Keys.ToArray())
        {
            if (_selectedKeys.Contains(key)) continue;
            _activeByKey[key].Release();
            _activeByKey.Remove(key);
            _periodicTimers.Remove(key);
        }

        float safeDt = float.IsFinite(dt) && dt > 0f ? dt : 0f;
        for (int i = 0; i < selected.Count; i++)
        {
            var (source, dist) = selected[i];
            var key = KeyOf(source);
            var binding = source.Binding;
            float gain = SoundZoneGeometry.ComputeAmbientLinearGain(binding, dist);
            if (!_activeByKey.TryGetValue(key, out var slot))
            {
                slot = AllocateFreeSlot();
                if (slot is null) continue;
                slot.InUse = true;
                slot.SpecName = binding.SpecName;
                slot.Player.GlobalPosition = new Vector3(source.Actor.Position.X, source.Actor.Position.Y, source.Actor.Position.Z);
                slot.Player.VolumeLinear = gain;
                _activeByKey[key] = slot;
                StartClipOnSlot(slot, binding, clipIndex: 0, loop: binding.Looping);
                if (!binding.Looping && binding.RepeatIntervalSeconds.Max > 0f)
                    _periodicTimers[key] = (SoundZoneGeometry.ComputePeriodicDelay(binding.RepeatIntervalSeconds, binding.SpecName, 1), 1);
                continue;
            }
            slot.Player.VolumeLinear = gain;
            if (!binding.Looping && binding.RepeatIntervalSeconds.Max > 0f && _periodicTimers.TryGetValue(key, out var timer))
            {
                float rem = timer.Remaining - safeDt;
                if (rem <= 0f)
                {
                    if (!slot.Player.Playing) StartClipOnSlot(slot, binding, timer.ClipIndex, loop: false);
                    _periodicTimers[key] = (SoundZoneGeometry.ComputePeriodicDelay(binding.RepeatIntervalSeconds, binding.SpecName, timer.ClipIndex + 1), timer.ClipIndex + 1);
                }
                else _periodicTimers[key] = (rem, timer.ClipIndex);
            }
        }
    }

    public void StopAll()
    {
        foreach (var slot in _voices)
            slot.Release();
        _activeByKey.Clear();
        _periodicTimers.Clear();
    }

    private static SourceKey KeyOf(ResolvedAmbientSource source) =>
        new(source.Actor.ActorExportRef, source.Binding.SpecName.ToUpperInvariant());

    private VoiceSlot? AllocateFreeSlot()
    {
        for (int i = 0; i < _voices.Length; i++)
            if (!_voices[i].InUse)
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
                }, loop, maxSeconds: 0);
                return;
            }
        }
    }
}
