using DeepSea.Core;
using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

internal sealed class SecurityBotGunAudio
{
    private readonly Node3D _source;
    private readonly List<Layer> _layers = [];
    private bool _firing;

    private sealed record Layer(WorldSoundChannel Attack, SoundEffectRequest Request, AudioStream Start,
        WorldSoundChannel? Tail, AudioStream? Release, float ReleaseOffset);

    public SecurityBotGunAudio(Node3D source, AudioManager audio, SecurityBotGun gun, Random random)
    {
        _source = source;
        float layerHeadroom = gun.Sounds.Count > 1 ? 1f / MathF.Sqrt(gun.Sounds.Count) : 1f;
        foreach (var sound in gun.Sounds)
        {
            var binding = sound.Binding;
            var key = binding.SoundNames[random.Next(binding.SoundNames.Count)];
            if (!audio.TryGetEmbeddedOneShot(key, out var stream)) continue;

            var request = new SoundEffectRequest(_layers.Count + 1, binding.Tag, binding.SpecName,
                binding.SoundNames, 0, source.Name, binding.Volume * layerHeadroom, binding.InnerRadiusMeters,
                binding.OuterRadiusMeters, sound.HasRelease, false) { AttachToSource = binding.AttachToSource };
            var channel = new WorldSoundChannel(source, binding.SpecName);
            if (stream is AudioStreamMP3 mp3 && sound.HasRelease && sound.LoopEndSeconds < mp3.GetLength())
            {
                // The native attack plays through to the sustain region, which loops until release.
                var sustain = new AudioStreamMP3
                {
                    Data = mp3.Data,
                    Loop = true,
                    LoopOffset = sound.LoopStartSeconds,
                    Bpm = 60.0 / sound.LoopEndSeconds,
                    BeatCount = 1
                };
                var tail = new WorldSoundChannel(source, $"{binding.SpecName}_Tail");
                _layers.Add(new(channel, request, sustain, tail, mp3, sound.LoopEndSeconds));
            }
            else if (!sound.HasRelease)
            {
                _layers.Add(new(channel, request, stream, null, null, 0f));
            }
        }
    }

    private void Begin(float age)
    {
        foreach (var layer in _layers)
        {
            float cursor = age;
            if (layer.Start is AudioStreamMP3 { Loop: true } mp3 && cursor >= layer.ReleaseOffset)
                cursor = (float)(mp3.LoopOffset + (cursor - layer.ReleaseOffset) % (layer.ReleaseOffset - mp3.LoopOffset));
            if (cursor >= layer.Start.GetLength()) continue;
            layer.Attack.Prepare(Mathf.LinearToDb(layer.Request.Volume), layer.Request, Locate,
                fromPosition: cursor)(layer.Start);
        }
    }

    private void End()
    {
        foreach (var layer in _layers)
        {
            if (layer.Tail is not { } tail || layer.Release is not { } release) continue;
            layer.Attack.Stop();
            tail.Prepare(Mathf.LinearToDb(layer.Request.Volume), layer.Request, Locate,
                fromPosition: layer.ReleaseOffset)(release);
        }
    }

    public void Advance(bool firing, float age)
    {
        if (firing != _firing)
        {
            if (firing) Begin(age);
            else End();
            _firing = firing;
        }
        foreach (var layer in _layers)
        {
            layer.Attack.UpdatePosition();
            layer.Tail?.UpdatePosition();
        }
    }

    private Vector3? Locate() => _source.IsInsideTree() ? _source.GlobalPosition : null;
}
