using System.Buffers.Binary;
using DeepSea.Core;
using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

/// <summary>
/// Plays authentic BioShock 1 music, room ambience, Audio Diaries, and streamed voices from FSB3,
/// PLUS native UE 141/56 embedded MP3/WAV (incl. MS-ADPCM -> PCM16) voices &amp; map SFX from
/// *.bsm and *_int.bsm via EmbeddedSoundIndex, plus crisp procedural combat/UI SFX.
/// </summary>
public partial class AudioManager : Node
{
    internal const string MasterBusName = "Master";
    internal const string WorldReverbBusName = "WorldReverb";
    internal const string RadioBusName = "Radio";

    private readonly AudioDirector _audioDirector = new();
    private FsbAudioCatalog? _catalog;
    private EmbeddedSoundIndex? _embeddedSounds;
    private EffectsCatalog? _effectsCatalog;
    private AudioStreamPlayer _musicPlayer = null!;
    private AudioStreamPlayer _ambientPlayer = null!;
    private AudioStreamPlayer _zoneOneShotPlayer = null!;
    private AudioStreamPlayer _zonePeriodicPlayer = null!;
    private WorldSoundChannel _voiceChannel = null!;
    private AudioStreamPlayer _sfxPlayer = null!;
    private AudioStreamPlayer _footstepPlayer = null!;
    private string? _lastFootstepName;
    private const int RadioVolumeCategory = 9;
    private readonly WorldSoundChannel[] _worldSfxPlayers = new WorldSoundChannel[8];
    private readonly Dictionary<long, (WorldSoundChannel Channel, Action Complete)> _sceneSounds = [];
    private int _worldSfxCursor;
    private string _voiceName = "";
    private string _sceneVoiceName = "";
    private long _sceneVoiceId;
    private long _radioSoundId;
    private TaskCompletionSource? _resumePlayback;

    private readonly Dictionary<string, AudioStreamWav> _decodedCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, AudioStream> _embeddedStreamCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, AudioStreamWav> _sfxBank = new(StringComparer.OrdinalIgnoreCase);

    private IReadOnlyList<FsbSampleInfo> _chapterMusic = Array.Empty<FsbSampleInfo>();
    private IReadOnlyList<FsbSampleInfo> _chapterDiaries = Array.Empty<FsbSampleInfo>();
    private IReadOnlyList<FsbSampleInfo> _splicerAlert = Array.Empty<FsbSampleInfo>();
    private IReadOnlyList<FsbSampleInfo> _splicerDeath = Array.Empty<FsbSampleInfo>();
    private IReadOnlyList<FsbSampleInfo> _splicerShock = Array.Empty<FsbSampleInfo>();
    private readonly Random _rng = new();
    private int _musicIndex;
    private int _diaryIndex;
    private struct ZoneFadeState
    {
        public float Current, Target, Rate;
        public bool StopWhenSilent;

        public void Reset() => this = default;

        public void BeginPlay(AudioStreamPlayer player, AudioStream stream, float targetVol, float fadeIn)
        {
            StopWhenSilent = false;
            Target = targetVol;
            player.Stream = stream;
            if (fadeIn > 0.01f) { Current = 0f; Rate = targetVol / fadeIn; player.VolumeDb = -80f; }
            else { Current = targetVol; Rate = 0f; player.VolumeDb = LinearToDb(targetVol); }
            player.Play();
        }

        public void BeginFadeOut(AudioStreamPlayer? player, float fadeOut)
        {
            Target = 0f;
            StopWhenSilent = true;
            Rate = fadeOut > 0.01f ? MathF.Max(0.05f, Current / fadeOut) : 0f;
            if (Rate <= 0f) { Current = 0f; StopAndClearPlayer(player); StopWhenSilent = false; }
        }

        public void Advance(AudioStreamPlayer? player, float dt)
        {
            if (player is null || (Rate <= 0f && !StopWhenSilent)) return;
            Current = Rate > 0f ? Mathf.MoveToward(Current, Target, Rate * dt) : Target;
            player.VolumeDb = LinearToDb(Current);
            if (StopWhenSilent && Current <= 0.0001f) { StopAndClearPlayer(player); StopWhenSilent = false; Rate = 0f; }
            else if (MathF.Abs(Current - Target) <= 0.0001f) Rate = 0f;
        }
    }

    private string _currentChapter = "1";
    private string _currentAmbientKey = "";
    private string _currentZoneOneShotKey = "";
    private string _currentMusicKey = "";
    private long _mapLoadGeneration;
    private long _ambientGeneration;
    private long _zoneOneShotGeneration;
    private long _zonePeriodicGeneration;
    private bool _ambientDecodePending;
    private ZoneFadeState _ambientFade;
    private ZoneFadeState _zoneOneShotFade;
    private SoundEffectBinding? _activeZonePeriodicBinding;
    private float _zonePeriodicTimer;
    private int _zonePeriodicClipIndex;
    private bool _muted;
    private bool _recordingMovie;
    private readonly List<Task> _pendingDecodes = new();
    private bool _exiting;
    private bool _busesInitialized;
    private bool _acousticsUpdatedThisFrame;

    public AudioDirector Director => _audioDirector;
    public string CurrentMusicName { get; private set; } = "None";
    public string CurrentAmbientName { get; private set; } = "None";
    public string CurrentZoneOneShotName { get; private set; } = "None";
    public string CurrentZonePeriodicName => _activeZonePeriodicBinding?.SpecName ?? "None";
    public string CurrentVoiceName => _sceneVoiceId != 0 ? _sceneVoiceName : _voiceName;
    public bool IsMuted => _muted;
    internal bool CanPlayAmbient => !_exiting && !_muted;

    public override void _Ready()
    {
        EnsureAudioBuses();
        _audioDirector.MasterVolumeChanged += ApplyMasterLinearVolume;

        _recordingMovie = !string.IsNullOrEmpty(Engine.GetWriteMoviePath());
        _musicPlayer = new AudioStreamPlayer { Name = "MusicPlayer", VolumeDb = -10.5f };
        _ambientPlayer = new AudioStreamPlayer { Name = "AmbientPlayer", VolumeDb = -80f };
        _zoneOneShotPlayer = new AudioStreamPlayer { Name = "ZoneOneShotPlayer", VolumeDb = -80f };
        _zonePeriodicPlayer = new AudioStreamPlayer { Name = "ZonePeriodicPlayer", VolumeDb = -14.0f };
        _voiceChannel = new WorldSoundChannel(this, "VoicePlayer", () => _voiceName = "");
        _sfxPlayer = new AudioStreamPlayer { Name = "SfxPlayer", VolumeDb = -5.0f };
        _footstepPlayer = new AudioStreamPlayer { Name = "FootstepPlayer", Bus = WorldReverbBusName, VolumeDb = -9.0f };
        AddChild(_musicPlayer);
        AddChild(_ambientPlayer);
        AddChild(_zoneOneShotPlayer);
        AddChild(_zonePeriodicPlayer);
        AddChild(_sfxPlayer);
        AddChild(_footstepPlayer);
        for (int i = 0; i < _worldSfxPlayers.Length; i++)
            _worldSfxPlayers[i] = new WorldSoundChannel(this, $"WorldSfxPlayer{i}");

        _musicPlayer.Finished += OnMusicFinished;
        _zoneOneShotPlayer.Finished += () => { _currentZoneOneShotKey = ""; CurrentZoneOneShotName = "None"; };

        BuildProceduralSfx();
    }

    public Task StopPlaybackAsync()
    {
        StopPlayers();
        return Task.WhenAll(_pendingDecodes);
    }

    public override void _Notification(int what)
    {
        if (what == NotificationUnpaused)
            WakePendingPlayback();
    }

    private void WakePendingPlayback()
    {
        _resumePlayback?.TrySetResult();
        _resumePlayback = null;
    }

    public override void _PhysicsProcess(double delta)
    {
        _voiceChannel.UpdatePosition();
        foreach (var channel in _worldSfxPlayers) channel.UpdatePosition();
        foreach (var sound in _sceneSounds.Values) sound.Channel.UpdatePosition();
    }

    public override void _Process(double delta)
    {
        float dt = delta > 0.0 && double.IsFinite(delta) ? (float)delta : 0f;
        if (!_acousticsUpdatedThisFrame && _audioDirector.IsVolumeFadeActive)
            _audioDirector.Update(dt);
        _acousticsUpdatedThisFrame = false;

        UpdateZoneAudioFadesAndPeriodic(dt);

        _voiceChannel.UpdateScenePlayback(delta, !_recordingMovie);
        foreach (var channel in _worldSfxPlayers) channel.UpdateScenePlayback(delta, !_recordingMovie);
        foreach (var sound in _sceneSounds.Values.ToArray()) sound.Channel.UpdateScenePlayback(delta, !_recordingMovie);
    }

    public void UpdateAcoustics(
        float dt,
        string? reverbName,
        bool isSubmerged,
        Func<Vector3, Vector3, float>? occlusionProbe = null)
    {
        EnsureAudioBuses();
        float safeDt = float.IsFinite(dt) && dt >= 0f ? dt : 0f;
        _audioDirector.Update(safeDt, reverbName, isSubmerged);
        _acousticsUpdatedThisFrame = true;

        int reverbIdx = AudioServer.GetBusIndex(WorldReverbBusName);
        if (reverbIdx >= 0)
        {
            int effectCount = AudioServer.GetBusEffectCount(reverbIdx);
            if (effectCount > 0 && AudioServer.GetBusEffect(reverbIdx, 0) is AudioEffectReverb reverbEffect)
            {
                var r = _audioDirector.CurrentReverb;
                reverbEffect.RoomSize = r.RoomSize;
                reverbEffect.Damping = r.Damping;
                reverbEffect.Spread = r.Spread;
                reverbEffect.Wet = r.Wet;
                reverbEffect.Dry = r.Dry;
                reverbEffect.PredelayFeedback = r.PredelayFeedback;
                AudioServer.SetBusEffectEnabled(reverbIdx, 0, _audioDirector.IsReverbActive);
            }

            if (effectCount > 1 && AudioServer.GetBusEffect(reverbIdx, 1) is AudioEffectLowPassFilter lowPassEffect)
            {
                lowPassEffect.CutoffHz = _audioDirector.UnderwaterCutoffHz;
                AudioServer.SetBusEffectEnabled(reverbIdx, 1, _audioDirector.UnderwaterBlend > 0.01f);
            }
        }

        _voiceChannel.UpdatePosition(safeDt, occlusionProbe);
        foreach (var channel in _worldSfxPlayers)
            channel.UpdatePosition(safeDt, occlusionProbe);
        foreach (var sound in _sceneSounds.Values)
            sound.Channel.UpdatePosition(safeDt, occlusionProbe);
    }

    private void StopWorldChannels()
    {
        _voiceChannel.Stop();
        _voiceName = "";
        foreach (var channel in _worldSfxPlayers) channel.Stop();
        foreach (long id in _sceneSounds.Keys.ToArray()) ReleaseSceneSound(id);
    }

    private void StopPlayers()
    {
        if (_exiting) return;
        _exiting = true;
        _mapLoadGeneration++;
        _ambientGeneration++;
        _zoneOneShotGeneration++;
        _zonePeriodicGeneration++;
        _ambientDecodePending = false;
        _activeZonePeriodicBinding = null;
        WakePendingPlayback();
        StopWorldChannels();
        foreach (var child in GetChildren())
        {
            if (child is not AudioStreamPlayer player) continue;
            player.Stop();
            player.Stream = null;
        }
    }

    public override void _ExitTree()
    {
        StopPlayers();
        foreach (var s in _decodedCache.Values) s.Dispose();
        _decodedCache.Clear();
        foreach (var s in _embeddedStreamCache.Values) s.Dispose();
        _embeddedStreamCache.Clear();
        foreach (var s in _sfxBank.Values) s.Dispose();
        _sfxBank.Clear();
    }

    public void Initialize(string originalRoot)
    {
        string soundsDir = Path.Combine(originalRoot, "Content", "Sounds_Windows");
        if (Directory.Exists(soundsDir))
        {
            _catalog = new FsbAudioCatalog(soundsDir);
            _splicerAlert = _catalog.GetSplicerVoices("cry");
            _splicerDeath = _catalog.GetSplicerVoices("death");
            _splicerShock = _catalog.GetSplicerVoices("shock");
            if (_splicerShock.Count == 0) _splicerShock = _catalog.GetSplicerVoices("pain");
            if (_splicerShock.Count == 0) _splicerShock = _splicerAlert;
            GD.Print($"[Deep Sea Runtime] FSB3 Audio indexed: {_catalog.BankCount} banks, {_catalog.Samples.Count} tracks (Splicer VO: alert={_splicerAlert.Count}, death={_splicerDeath.Count}).");
        }
    }

    public void PlaySplicerVoice(string mood)
    {
        if (_muted) return;
        var list = mood switch
        {
            "death" => _splicerDeath,
            "shock" => _splicerShock,
            _ => _splicerAlert
        };
        if (list.Count == 0) return;
        var pick = list[_rng.Next(list.Count)];
        PlayVoiceSample(pick);
    }

    public void OnMapLoaded(string mapName, UnrealPackage? mapPackage = null, string? localizedMapPath = null,
        EffectsCatalog? effectsCatalog = null)
    {
        _currentChapter = mapName.Length > 0 && char.IsDigit(mapName[0]) ? mapName[0].ToString() : "1";
        _mapLoadGeneration++;
        _ambientGeneration++;
        _zoneOneShotGeneration++;
        _zonePeriodicGeneration++;
        _ambientDecodePending = false;
        _currentAmbientKey = "";
        _currentZoneOneShotKey = "";
        _currentMusicKey = "";
        _ambientFade.Reset();
        _zoneOneShotFade.Reset();
        _activeZonePeriodicBinding = null;
        _musicIndex = 0;
        _diaryIndex = 0;
        CurrentMusicName = "None";
        CurrentAmbientName = "None";
        CurrentZoneOneShotName = "None";
        _embeddedStreamCache.Clear();
        StopWorldChannels();
        StopAndClearPlayer(_musicPlayer);
        StopAndClearPlayer(_ambientPlayer);
        StopAndClearPlayer(_zoneOneShotPlayer);
        StopAndClearPlayer(_zonePeriodicPlayer);
        ResetAudioBusesAndFades();

        _embeddedSounds = new EmbeddedSoundIndex();
        if (!string.IsNullOrWhiteSpace(localizedMapPath) && File.Exists(localizedMapPath))
            _embeddedSounds.AddPackageFile(localizedMapPath, isLocalizedVoice: true);
        if (mapPackage is not null)
            _embeddedSounds.AddPackage(mapPackage, isLocalizedVoice: false);

        _effectsCatalog = effectsCatalog ?? (mapPackage is not null ? EffectsCatalogReader.Read(mapPackage) : null);

        if (_catalog is null) return;
        _chapterMusic = _catalog.GetTracksForChapter(_currentChapter, music: true);
        _chapterDiaries = _catalog.GetAudioDiariesForChapter(_currentChapter);
    }

    public void PrewarmSoundMarkerStreams(IReadOnlyList<LevelSoundZone> zones)
    {
        if (_catalog is null || _exiting || zones.Count == 0) return;
        var queue = new List<(FsbSampleInfo Sample, bool Loop, int MaxSeconds, string CacheKey)>();
        var queuedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Collect(string? schema)
        {
            var spec = ResolveZoneSchemaSpec(schema);
            if (spec is null || (spec.Looping && spec.Volume <= 0.001f)) return;
            bool loop = spec.Looping;
            const int maxSeconds = 0;
            foreach (string candidate in GetSpecCandidates(spec))
            {
                if (_embeddedSounds is not null && _embeddedSounds.TryLoad(candidate, out _)) return;
                if (FindChapterFsbMatch(candidate) is { } match)
                {
                    string cacheKey = BuildFsbCacheKey(match, maxSeconds, loop);
                    if (!_decodedCache.ContainsKey(cacheKey) && queuedKeys.Add(cacheKey))
                        queue.Add((match, loop, maxSeconds, cacheKey));
                    return;
                }
            }
        }

        for (int i = 0; i < zones.Count; i++) { Collect(zones[i].Schema1); Collect(zones[i].Schema2); }
        if (queue.Count == 0) return;
        _pendingDecodes.RemoveAll(t => t.IsCompleted);
        _pendingDecodes.Add(PrewarmStreamsAsync(queue, _mapLoadGeneration));
    }

    private async Task PrewarmStreamsAsync(
        List<(FsbSampleInfo Sample, bool Loop, int MaxSeconds, string CacheKey)> queue, long generation)
    {
        for (int i = 0; i < queue.Count; i++)
        {
            if (_exiting || _mapLoadGeneration != generation) return;
            var item = queue[i];
            if (_decodedCache.ContainsKey(item.CacheKey)) continue;
            try
            {
                var decoded = await Task.Run(() => FsbAudioCatalog.Decode(item.Sample, item.MaxSeconds));
                while (!_exiting && _mapLoadGeneration == generation && IsInsideTree() && GetTree().Paused)
                {
                    _resumePlayback ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    await _resumePlayback.Task;
                }
                if (_exiting || _mapLoadGeneration != generation || decoded is null || decoded.Pcm16Bytes.Length == 0) continue;
                StoreDecodedWav(item.CacheKey, decoded, item.Loop);
            }
            catch { }
        }
    }

    private static void StopAndClearPlayer(AudioStreamPlayer? player)
    {
        if (player is null) return;
        player.Stop();
        player.Stream = null;
    }

    public void SetMasterVolumeOverride(float targetLinearVolume) =>
        FadeVolumeOverride(targetLinearVolume, 0f);

    public void FadeVolumeOverride(float targetLinearVolume, float durationSeconds)
    {
        EnsureAudioBuses();
        _audioDirector.StartVolumeOverrideFade(targetLinearVolume, durationSeconds);
    }

    private void ApplyMasterLinearVolume(float linearVolume)
    {
        int masterIdx = AudioServer.GetBusIndex(MasterBusName);
        if (masterIdx < 0) return;
        float clamped = float.IsFinite(linearVolume) ? Math.Clamp(linearVolume, 0f, 1f) : 1f;
        float db = clamped <= 0.0001f ? -80f : Mathf.LinearToDb(clamped);
        AudioServer.SetBusVolumeDb(masterIdx, db);
    }

    private void EnsureAudioBuses()
    {
        if (!_busesInitialized)
        {
            EnsureMasterLimiter();
            EnsureWorldReverbBus();
            EnsureRadioBus();
            _busesInitialized = true;
            return;
        }

        EnsureMasterLimiter();
        if (AudioServer.GetBusIndex(WorldReverbBusName) < 0)
            EnsureWorldReverbBus();
        if (AudioServer.GetBusIndex(RadioBusName) < 0)
            EnsureRadioBus();
    }

    private void ResetAudioBusesAndFades()
    {
        EnsureAudioBuses();
        _audioDirector.ResetOnMapLoad();
        _acousticsUpdatedThisFrame = false;

        int masterIdx = AudioServer.GetBusIndex(MasterBusName);
        if (masterIdx >= 0) AudioServer.SetBusVolumeDb(masterIdx, 0f);

        int reverbIdx = AudioServer.GetBusIndex(WorldReverbBusName);
        if (reverbIdx >= 0)
        {
            AudioServer.SetBusVolumeDb(reverbIdx, 0f);
            int effectCount = AudioServer.GetBusEffectCount(reverbIdx);
            if (effectCount > 0 && AudioServer.GetBusEffect(reverbIdx, 0) is AudioEffectReverb reverb)
            {
                reverb.RoomSize = 0f;
                reverb.Damping = 0.5f;
                reverb.Spread = 0f;
                reverb.Wet = 0f;
                reverb.Dry = 1f;
                reverb.PredelayFeedback = 0f;
            }
            if (effectCount > 1 && AudioServer.GetBusEffect(reverbIdx, 1) is AudioEffectLowPassFilter lowPass)
            {
                lowPass.CutoffHz = AudioDirector.DryCutoffHz;
            }
            for (int i = 0; i < Math.Min(2, effectCount); i++)
                AudioServer.SetBusEffectEnabled(reverbIdx, i, false);
            if (effectCount > 2)
                AudioServer.SetBusEffectEnabled(reverbIdx, 2, true);
        }

        int radioIdx = AudioServer.GetBusIndex(RadioBusName);
        if (radioIdx >= 0)
            AudioServer.SetBusVolumeDb(radioIdx, 0f);
    }

    private static int EnsureBus(string busName, string sendTo)
    {
        int idx = AudioServer.GetBusIndex(busName);
        if (idx < 0)
        {
            idx = AudioServer.BusCount;
            AudioServer.AddBus(idx);
            AudioServer.SetBusName(idx, busName);
        }
        AudioServer.SetBusSend(idx, sendTo);
        return idx;
    }

    private static void EnsureMasterLimiter()
    {
        int masterIdx = AudioServer.GetBusIndex(MasterBusName);
        if (masterIdx < 0) return;
        int count = AudioServer.GetBusEffectCount(masterIdx);
        for (int i = 0; i < count; i++)
        {
            if (AudioServer.GetBusEffect(masterIdx, i) is AudioEffectHardLimiter existing)
            {
                existing.CeilingDb = -1.0f;
                AudioServer.SetBusEffectEnabled(masterIdx, i, true);
                return;
            }
        }
        AudioServer.AddBusEffect(masterIdx, new AudioEffectHardLimiter
        {
            CeilingDb = -1.0f,
            PreGainDb = 0f,
            Release = 0.08f
        }, count);
        AudioServer.SetBusEffectEnabled(masterIdx, count, true);
    }

    private static void EnsureWorldReverbBus()
    {
        int idx = EnsureBus(WorldReverbBusName, MasterBusName);
        int count = AudioServer.GetBusEffectCount(idx);
        bool validOrder = count >= 3 &&
            AudioServer.GetBusEffect(idx, 0) is AudioEffectReverb &&
            AudioServer.GetBusEffect(idx, 1) is AudioEffectLowPassFilter &&
            AudioServer.GetBusEffect(idx, 2) is AudioEffectHardLimiter;

        if (!validOrder)
        {
            for (int i = count - 1; i >= 0; i--)
                AudioServer.RemoveBusEffect(idx, i);

            AudioServer.AddBusEffect(idx, new AudioEffectReverb
            {
                RoomSize = 0f,
                Damping = 0.5f,
                Spread = 0f,
                Dry = 1.0f,
                Wet = 0f,
                PredelayFeedback = 0f
            }, 0);
            AudioServer.SetBusEffectEnabled(idx, 0, false);

            AudioServer.AddBusEffect(idx, new AudioEffectLowPassFilter
            {
                CutoffHz = AudioDirector.DryCutoffHz,
                Resonance = 0.5f
            }, 1);
            AudioServer.SetBusEffectEnabled(idx, 1, false);

            AudioServer.AddBusEffect(idx, new AudioEffectHardLimiter
            {
                CeilingDb = -1.5f,
                PreGainDb = 0f,
                Release = 0.08f
            }, 2);
            AudioServer.SetBusEffectEnabled(idx, 2, true);
        }
    }

    public void SetEffectsCatalog(EffectsCatalog? catalog) => _effectsCatalog = catalog;

    public bool IsRadioBinding(string? tagOrSpecName)
    {
        if (string.IsNullOrWhiteSpace(tagOrSpecName) || _effectsCatalog is null)
            return false;

        if (_effectsCatalog.TryGetSoundSpec(tagOrSpecName) is { VolumeCategory: RadioVolumeCategory })
            return true;

        foreach (var binding in _effectsCatalog.TryGetSounds(tagOrSpecName))
        {
            if (binding.VolumeCategory == RadioVolumeCategory)
                return true;
        }
        return false;
    }

    private static void EnsureRadioBus()
    {
        int idx = EnsureBus(RadioBusName, MasterBusName);
        int count = AudioServer.GetBusEffectCount(idx);
        for (int i = 0; i < count; i++)
        {
            if (AudioServer.GetBusEffect(idx, i) is AudioEffectBandPassFilter existing)
            {
                existing.CutoffHz = 1450f;
                existing.Resonance = 0.70f;
                AudioServer.SetBusEffectEnabled(idx, i, true);
                return;
            }
        }

        int effectIdx = AudioServer.GetBusEffectCount(idx);
        AudioServer.AddBusEffect(idx, new AudioEffectBandPassFilter
        {
            CutoffHz = 1450f,
            Resonance = 0.70f
        }, effectIdx);
        AudioServer.SetBusEffectEnabled(idx, effectIdx, true);
    }

    public bool TryPlayWorldSound(SoundEffectRequest request, Func<Vector3?> locateSource, EffectPlaybackStart? start,
        Action complete, out Task playback, Action<double>? radioDuration = null, Action<double>? radioStarted = null)
    {
        playback = Task.CompletedTask;
        bool hasRadioCallbacks = radioDuration is not null && request.IsVoiceOrSpeech && request.IsLocal && !request.Looping;
        bool isRadio = hasRadioCallbacks || IsRadioSoundRequest(request);
        bool radio = hasRadioCallbacks;
        if ((_muted && !radio) || _exiting) return false;
        bool silentDriver = AudioServer.GetDriverName() == "Dummy" && !_recordingMovie;
        if (silentDriver) start = null;
        double minDelay = Math.Max(0, Math.Min(request.DelaySeconds.Min, request.DelaySeconds.Max));
        double maxDelay = Math.Max(minDelay, Math.Max(request.DelaySeconds.Min, request.DelaySeconds.Max));
        double delay = minDelay == maxDelay ? minDelay : minDelay + Random.Shared.NextDouble() * (maxDelay - minDelay);
        // Track completion on dedicated channels for radio logs, authored local scene layers,
        // delayed one-shots, and non-retriggerable / periodic finite world sounds so pooled voices
        // cannot evict long music cues and LoopSoundLimit / StopEffect stay accurate.
        bool sceneSound = radio || (!request.Looping && !silentDriver &&
            (request.IsLocal || request.TrackCompletion || delay > 0));
        bool simulateRadio = radio && (_muted || silentDriver);
        var candidates = new List<string>(request.CandidateSoundNames.Count + 2);
        candidates.AddRange(request.CandidateSoundNames);
        if (!string.IsNullOrWhiteSpace(request.SpecName)) candidates.Add(request.SpecName);
        if (!string.IsNullOrWhiteSpace(request.Tag)) candidates.Add(request.Tag);

        float volumeDb = request.Volume > 0.01f
            ? Mathf.LinearToDb(Math.Clamp(request.Volume, 0.05f, 1.0f)) - (request.IsVoiceOrSpeech ? 1.5f : 3.5f)
            : -4.0f;

        Action<AudioStream> Prepare(string displayName, out Action? decodeFailed)
        {
            decodeFailed = null;
            if (!sceneSound)
            {
                var pooled = request.IsVoiceOrSpeech ? _voiceChannel : NextWorldSfxPlayer();
                return pooled.Prepare(volumeDb, request, locateSource, start,
                    request.IsVoiceOrSpeech ? _ => _voiceName = displayName : null, delay, isRadio: isRadio);
            }

            if (radio)
            {
                ReleaseSceneSound(_radioSoundId);
                _radioSoundId = request.RequestId;
            }
            var channel = CreateSceneSound(request, complete);
            decodeFailed = () => ReleaseSceneSound(request.RequestId, channel);
            return channel.Prepare(volumeDb, request, locateSource, start, request.IsVoiceOrSpeech ? stream =>
            {
                _sceneVoiceId = request.RequestId;
                _sceneVoiceName = displayName;
                if (radio) radioStarted?.Invoke(stream.GetLength());
            } : null, delay, isRadio: isRadio);
        }

        void CompleteWhenSubmitted()
        {
            if (request.Looping || sceneSound) return;
            if (start is not null) start.AddLayer(complete);
            else complete();
        }

        bool ResolveRadioDuration(double seconds)
        {
            if (!radio) return false;
            radioDuration?.Invoke(seconds);
            if (!simulateRadio) return false;
            radioStarted?.Invoke(seconds);
            complete();
            return true;
        }

        // 1) Try native UE 141/56 embedded MP3/WAV from *_int.bsm & *.bsm first (instant, zero transcoding for MP3!)
        if (_embeddedSounds is not null)
        {
            foreach (string key in candidates)
            {
                if (string.IsNullOrWhiteSpace(key)) continue;
                if (TryResolveEmbeddedStream(key, request.Looping, out var stream, out string displayName))
                {
                    if (ResolveRadioDuration(stream.GetLength())) return true;
                    Prepare(displayName, out _)(stream);
                    CompleteWhenSubmitted();
                    return true;
                }
            }
        }

        // Search the current chapter's FSB3 banks for streamed voices and ambient loops.
        if (_catalog is not null)
        {
            string bankHint = $"streams_{_currentChapter}";
            foreach (string key in candidates)
            {
                if (string.IsNullOrWhiteSpace(key)) continue;
                var match = _catalog.FindMatch(key, bankHint);
                if (match is null) continue;
                if (ResolveRadioDuration(match.SampleRate > 0 ? (double)match.SampleCount / match.SampleRate : 0))
                    return true;
                var play = Prepare(FsbAudioCatalog.NormalizeSampleKey(match.SampleName), out var decodeFailed);
                var submitted = DecodeAndPlayAsync(match, play, loop: request.Looping,
                    maxSeconds: sceneSound ? 0 : 60, decodeFailed: decodeFailed);
                if (start is not null) playback = submitted;
                CompleteWhenSubmitted();
                return true;
            }
        }

        return false;
    }

    public void StopWorldSound(SoundEffectRequest request)
    {
        if (ReleaseSceneSound(request.RequestId)) return;
        if (request.IsVoiceOrSpeech)
        {
            if (_voiceChannel.Stop(request.RequestId)) _voiceName = "";
            return;
        }
        if (request.RequestId > 0)
            foreach (var channel in _worldSfxPlayers)
                channel.Stop(request.RequestId);
    }

    private WorldSoundChannel CreateSceneSound(SoundEffectRequest request, Action complete)
    {
        long id = request.RequestId;
        string prefix = request.IsVoiceOrSpeech ? "SceneVoicePlayer" : "SceneWorldSfxPlayer";
        WorldSoundChannel? channel = null;
        channel = new WorldSoundChannel(this, $"{prefix}{id}", () => ReleaseSceneSound(id, channel));
        _sceneSounds.Add(id, (channel, complete));
        return channel;
    }

    private bool ReleaseSceneSound(long id, WorldSoundChannel? expected = null)
    {
        if (!_sceneSounds.TryGetValue(id, out var sound) ||
            (expected is not null && !ReferenceEquals(sound.Channel, expected)))
            return false;
        _sceneSounds.Remove(id);
        sound.Channel.Release();
        sound.Complete();
        if (_radioSoundId == id) _radioSoundId = 0;
        if (_sceneVoiceId == id)
        {
            _sceneVoiceId = 0;
            _sceneVoiceName = "";
        }
        return true;
    }

    private WorldSoundChannel NextWorldSfxPlayer()
    {
        int n = _worldSfxPlayers.Length, fallback = -1;
        for (int i = 0; i < n; i++)
        {
            int idx = (_worldSfxCursor + i) % n;
            var ch = _worldSfxPlayers[idx];
            if (!ch.IsPlaying && !ch.IsPendingDelay) { _worldSfxCursor = (idx + 1) % n; return ch; }
            if (fallback < 0 && !ch.IsLooping && !ch.IsPendingDelay) fallback = idx;
        }
        int pick = fallback >= 0 ? fallback : _worldSfxCursor;
        _worldSfxCursor = (pick + 1) % n;
        return _worldSfxPlayers[pick];
    }

    internal bool TryGetEmbeddedOneShot(string key, out AudioStream stream) =>
        TryResolveEmbeddedStream(key, looping: false, out stream, out _);

    internal bool TryGetEmbeddedStream(string key, bool looping, out AudioStream stream) =>
        TryResolveEmbeddedStream(key, looping, out stream, out _);

    internal FsbSampleInfo? FindChapterFsbMatch(string key) =>
        _catalog?.FindMatch(key, $"streams_{_currentChapter}");

    internal Task DecodeFsbAsync(FsbSampleInfo sample, Action<AudioStream> play, bool loop, int maxSeconds = 0) =>
        DecodeAndPlayAsync(sample, play, loop, maxSeconds);

    private bool TryResolveEmbeddedStream(string key, bool looping, out AudioStream stream, out string displayName)
    {
        string cacheKey = $"{key}|{(looping ? 1 : 0)}";
        if (_embeddedStreamCache.TryGetValue(cacheKey, out var cached))
        {
            stream = cached;
            displayName = LocalizationReader.MakeReadable(key);
            return true;
        }

        if (_embeddedSounds is not null && _embeddedSounds.TryLoad(key, out var decoded) && decoded is not null)
        {
            AudioStream? built = BuildGodotStream(decoded, looping);
            if (built is not null)
            {
                if (_embeddedStreamCache.Count > 48) _embeddedStreamCache.Clear();
                _embeddedStreamCache[cacheKey] = built;
                stream = built;
                displayName = LocalizationReader.MakeReadable(decoded.Name);
                return true;
            }
        }

        stream = null!;
        displayName = "";
        return false;
    }

    private static AudioStream? BuildGodotStream(DecodedEmbeddedSound sound, bool looping)
    {
        switch (sound.Format)
        {
            case EmbeddedAudioFormat.Mp3:
                return new AudioStreamMP3 { Data = sound.AudioBytes, Loop = looping };

            case EmbeddedAudioFormat.Ogg:
                try
                {
                    var ogg = AudioStreamOggVorbis.LoadFromBuffer(sound.AudioBytes);
                    if (ogg is not null) ogg.Loop = looping;
                    return ogg;
                }
                catch { return null; }

            case EmbeddedAudioFormat.Wav:
                return BuildGodotWavStream(sound.AudioBytes, looping);

            default:
                return null;
        }
    }

    private static AudioStreamWav? BuildGodotWavStream(byte[] wavBytes, bool looping)
    {
        if (wavBytes.Length < 44 || wavBytes[0] != 'R' || wavBytes[1] != 'I' || wavBytes[2] != 'F' || wavBytes[3] != 'F')
            return null;

        int pos = 12;
        ushort formatTag = 0, channels = 0, blockAlign = 0, bitsPerSample = 0;
        int sampleRate = 0;
        int fmtOffset = -1, fmtSize = 0;
        int dataOffset = -1, dataSize = 0;

        while (pos + 8 <= wavBytes.Length)
        {
            uint chunkId = BinaryPrimitives.ReadUInt32LittleEndian(wavBytes.AsSpan(pos, 4));
            int size = BinaryPrimitives.ReadInt32LittleEndian(wavBytes.AsSpan(pos + 4, 4));
            if (size < 0 || pos + 8 + size > wavBytes.Length) break;

            if (chunkId == 0x20746D66 && size >= 16) // "fmt "
            {
                fmtOffset = pos + 8;
                fmtSize = size;
                formatTag = BinaryPrimitives.ReadUInt16LittleEndian(wavBytes.AsSpan(fmtOffset, 2));
                channels = BinaryPrimitives.ReadUInt16LittleEndian(wavBytes.AsSpan(fmtOffset + 2, 2));
                sampleRate = BinaryPrimitives.ReadInt32LittleEndian(wavBytes.AsSpan(fmtOffset + 4, 4));
                blockAlign = BinaryPrimitives.ReadUInt16LittleEndian(wavBytes.AsSpan(fmtOffset + 12, 2));
                bitsPerSample = BinaryPrimitives.ReadUInt16LittleEndian(wavBytes.AsSpan(fmtOffset + 14, 2));
            }
            else if (chunkId == 0x61746164) // "data"
            {
                dataOffset = pos + 8;
                dataSize = size;
            }
            pos += 8 + size + (size & 1);
        }

        if (dataOffset < 0 || dataSize <= 0 || channels is < 1 or > 2 || sampleRate <= 0)
            return null;

        if (formatTag == 1 && bitsPerSample is 8 or 16)
        {
            var pcm = new byte[dataSize];
            Buffer.BlockCopy(wavBytes, dataOffset, pcm, 0, dataSize);
            return new AudioStreamWav
            {
                Format = bitsPerSample == 8 ? AudioStreamWav.FormatEnum.Format8Bits : AudioStreamWav.FormatEnum.Format16Bits,
                MixRate = sampleRate,
                Stereo = channels == 2,
                Data = pcm,
                LoopMode = looping ? AudioStreamWav.LoopModeEnum.Forward : AudioStreamWav.LoopModeEnum.Disabled,
                LoopEnd = pcm.Length / (channels * (bitsPerSample / 8))
            };
        }

        if (formatTag == 2 && fmtOffset >= 0 && fmtSize >= 20 && blockAlign > 0) // Microsoft ADPCM -> PCM16
        {
            var pcm16 = DecodeMsAdpcmToPcm16(wavBytes.AsSpan(fmtOffset, fmtSize), wavBytes.AsSpan(dataOffset, dataSize), channels, blockAlign);
            if (pcm16 is null || pcm16.Length == 0) return null;
            return new AudioStreamWav
            {
                Format = AudioStreamWav.FormatEnum.Format16Bits,
                MixRate = sampleRate,
                Stereo = channels == 2,
                Data = pcm16,
                LoopMode = looping ? AudioStreamWav.LoopModeEnum.Forward : AudioStreamWav.LoopModeEnum.Disabled,
                LoopEnd = pcm16.Length / (channels * 2)
            };
        }

        return null;
    }

    // WAVE format 0x0002 uses these delta adjustments and seven preset predictor pairs.
    // See "Microsoft ADPCM" in Microsoft's Multimedia Data Standards Update (April 1994).
    // https://www.mmsp.ece.mcgill.ca/Documents/AudioFormats/WAVE/Docs/RIFFNEW.pdf
    private static readonly int[] MsAdpcmAdaptationTable =
        [230, 230, 230, 230, 307, 409, 512, 614, 768, 614, 512, 409, 307, 230, 230, 230];
    private static readonly short[] DefaultMsAdpcmCoef1 = [256, 512, 0, 192, 240, 460, 392];
    private static readonly short[] DefaultMsAdpcmCoef2 = [0, -256, 0, 64, 0, -208, -232];

    private static byte[]? DecodeMsAdpcmToPcm16(ReadOnlySpan<byte> fmt, ReadOnlySpan<byte> data, int channels, int blockAlign)
    {
        int samplesPerBlock = fmt.Length >= 20 ? BinaryPrimitives.ReadUInt16LittleEndian(fmt.Slice(18, 2)) : 0;
        int numCoef = fmt.Length >= 22 ? BinaryPrimitives.ReadUInt16LittleEndian(fmt.Slice(20, 2)) : 7;
        short[] coef1 = new short[Math.Max(7, numCoef)];
        short[] coef2 = new short[Math.Max(7, numCoef)];
        Array.Copy(DefaultMsAdpcmCoef1, coef1, DefaultMsAdpcmCoef1.Length);
        Array.Copy(DefaultMsAdpcmCoef2, coef2, DefaultMsAdpcmCoef2.Length);
        if (fmt.Length >= 22 + numCoef * 4)
        {
            for (int i = 0; i < numCoef; i++)
            {
                coef1[i] = BinaryPrimitives.ReadInt16LittleEndian(fmt.Slice(22 + i * 4, 2));
                coef2[i] = BinaryPrimitives.ReadInt16LittleEndian(fmt.Slice(24 + i * 4, 2));
            }
        }

        int headerBytes = 7 * channels;
        if (blockAlign <= headerBytes) return null;
        int blocks = data.Length / blockAlign;
        if (blocks <= 0) return null;
        int calcSamplesPerBlock = 2 + ((blockAlign - headerBytes) * 2) / channels;
        if (samplesPerBlock <= 0 || samplesPerBlock > calcSamplesPerBlock) samplesPerBlock = calcSamplesPerBlock;

        var output = new byte[blocks * samplesPerBlock * channels * 2];
        int outPos = 0;

        int[] pred = new int[2], delta = new int[2], s1 = new int[2], s2 = new int[2];
        for (int b = 0; b < blocks; b++)
        {
            var blk = data.Slice(b * blockAlign, blockAlign);
            int p = 0;
            for (int ch = 0; ch < channels; ch++) pred[ch] = Math.Clamp((int)blk[p++], 0, coef1.Length - 1);
            for (int ch = 0; ch < channels; ch++) { delta[ch] = BinaryPrimitives.ReadInt16LittleEndian(blk.Slice(p, 2)); p += 2; }
            for (int ch = 0; ch < channels; ch++) { s1[ch] = BinaryPrimitives.ReadInt16LittleEndian(blk.Slice(p, 2)); p += 2; }
            for (int ch = 0; ch < channels; ch++) { s2[ch] = BinaryPrimitives.ReadInt16LittleEndian(blk.Slice(p, 2)); p += 2; }

            // Emit initial two samples per channel (s2 then s1)
            for (int ch = 0; ch < channels; ch++) WriteSample(output, ref outPos, s2[ch]);
            for (int ch = 0; ch < channels; ch++) WriteSample(output, ref outPos, s1[ch]);

            int emittedPerCh = 2;
            int nibbleCh = 0;
            while (p < blk.Length && emittedPerCh < samplesPerBlock)
            {
                byte packed = blk[p++];
                for (int shift = 4; shift >= 0 && emittedPerCh < samplesPerBlock; shift -= 4)
                {
                    int nib = (packed >> shift) & 0x0F;
                    int signed = nib >= 8 ? nib - 16 : nib;
                    int ch = nibbleCh;
                    int predicted = ((s1[ch] * coef1[pred[ch]]) + (s2[ch] * coef2[pred[ch]])) / 256 + signed * delta[ch];
                    predicted = Math.Clamp(predicted, -32768, 32767);
                    s2[ch] = s1[ch];
                    s1[ch] = predicted;
                    delta[ch] = Math.Max(16, (MsAdpcmAdaptationTable[nib] * delta[ch]) / 256);
                    WriteSample(output, ref outPos, predicted);

                    nibbleCh = (nibbleCh + 1) % channels;
                    if (nibbleCh == 0) emittedPerCh++;
                }
            }
        }
        return outPos == output.Length ? output : output.AsSpan(0, outPos).ToArray();
    }

    private static void WriteSample(byte[] dst, ref int pos, int value)
    {
        if (pos + 2 > dst.Length) return;
        short s = (short)Math.Clamp(value, -32768, 32767);
        dst[pos++] = (byte)(s & 0xFF);
        dst[pos++] = (byte)((s >> 8) & 0xFF);
    }

    public void ToggleMute()
    {
        _muted = !_muted;
        AudioServer.SetBusMute(0, _muted);
    }

    public string SkipMusicTrack()
    {
        if (_chapterMusic.Count == 0) return "No chapter music tracks";
        _musicIndex = (_musicIndex + 1) % _chapterMusic.Count;
        var next = _chapterMusic[_musicIndex];
        PlayMusicSample(next);
        return $"Music: {FsbAudioCatalog.NormalizeSampleKey(next.SampleName)}";
    }

    public void EnterSoundZone(string? schema1, string? schema2)
    {
        if (_exiting) return;
        SoundEffectBinding? loopBed = null, silenceSpec = null, periodicSpec = null, oneShotSpec = null;
        foreach (string? schema in new[] { schema1, schema2 })
        {
            var spec = ResolveZoneSchemaSpec(schema);
            if (spec is null) continue;
            if (spec.Looping)
            {
                if (spec.Volume <= 0.001f) silenceSpec ??= spec;
                else loopBed ??= spec;
            }
            else if (spec.RepeatIntervalSeconds.Max > 0f) periodicSpec ??= spec;
            else oneShotSpec ??= spec;
        }

        if (loopBed is not null)
        {
            PlayZoneLoopingBed(loopBed);
            if (silenceSpec is not null && oneShotSpec is null) FadeOutZoneOneShot(silenceSpec.FadeOutSeconds > 0.01f ? silenceSpec.FadeOutSeconds : 1.0f);
        }
        else if (silenceSpec is not null)
        {
            float fade = silenceSpec.FadeOutSeconds > 0.01f ? silenceSpec.FadeOutSeconds : 1.0f;
            FadeOutAmbientBed(silenceSpec.SpecName, fade);
            if (oneShotSpec is null) FadeOutZoneOneShot(fade);
        }
        if (oneShotSpec is not null) PlayZoneOneShot(oneShotSpec);
        if (periodicSpec is not null) ActivateZonePeriodic(periodicSpec);
        else ClearZonePeriodic();
    }

    private SoundEffectBinding? ResolveZoneSchemaSpec(string? schema)
    {
        if (string.IsNullOrWhiteSpace(schema)) return null;
        if (_effectsCatalog?.TryGetSoundSpec(schema) is { } spec) return spec;
        bool isOneShot = schema.StartsWith("music_", StringComparison.OrdinalIgnoreCase);
        return new SoundEffectBinding(schema, schema, new[] { schema }, isOneShot ? 0.50f : 0.25f, 0f, 0f, !isOneShot, false);
    }

    private void FadeOutAmbientBed(string specName, float fadeSeconds)
    {
        _ambientGeneration++; _ambientDecodePending = false; _currentAmbientKey = specName; CurrentAmbientName = "Silence";
        _ambientFade.BeginFadeOut(_ambientPlayer, fadeSeconds);
    }

    private void FadeOutZoneOneShot(float fadeSeconds)
    {
        _zoneOneShotGeneration++; _currentZoneOneShotKey = ""; CurrentZoneOneShotName = "None";
        _zoneOneShotFade.BeginFadeOut(_zoneOneShotPlayer, fadeSeconds);
    }

    private void PlayZoneLoopingBed(SoundEffectBinding spec)
    {
        float targetVol = Math.Clamp(spec.Volume, 0f, 1f);
        bool activeOrLoading = _ambientDecodePending || (_ambientPlayer is not null && _ambientPlayer.Playing);
        if (activeOrLoading && string.Equals(_currentAmbientKey, spec.SpecName, StringComparison.OrdinalIgnoreCase) && !_ambientFade.StopWhenSilent)
        {
            _ambientFade.Target = targetVol;
            if (spec.FadeInSeconds > 0.01f)
                _ambientFade.Rate = MathF.Max(0.05f, MathF.Abs(targetVol - _ambientFade.Current) / spec.FadeInSeconds);
            return;
        }
        long gen = ++_ambientGeneration;
        _currentAmbientKey = spec.SpecName;
        CurrentAmbientName = spec.SpecName;
        _ambientFade.StopWhenSilent = false;
        _ambientDecodePending = true;
        ResolveZoneSpecStream(spec, loop: true, maxSeconds: 0, stream =>
        {
            if (_ambientGeneration != gen) return;
            _ambientDecodePending = false;
            if (!_exiting && _ambientPlayer is not null)
                _ambientFade.BeginPlay(_ambientPlayer, stream, targetVol, spec.FadeInSeconds);
        }, () => { if (_ambientGeneration == gen) { _ambientDecodePending = false; _currentAmbientKey = ""; } });
    }

    private void PlayZoneOneShot(SoundEffectBinding spec)
    {
        if (_zoneOneShotPlayer is not null && _zoneOneShotPlayer.Playing && !_zoneOneShotFade.StopWhenSilent &&
            string.Equals(_currentZoneOneShotKey, spec.SpecName, StringComparison.OrdinalIgnoreCase))
            return;
        long gen = ++_zoneOneShotGeneration;
        float targetVol = Math.Clamp(spec.Volume, 0f, 1f);
        _currentZoneOneShotKey = spec.SpecName;
        CurrentZoneOneShotName = spec.SpecName;
        _zoneOneShotFade.StopWhenSilent = false;
        ResolveZoneSpecStream(spec, loop: false, maxSeconds: 0, stream =>
        {
            if (!_exiting && _zoneOneShotGeneration == gen && _zoneOneShotPlayer is not null)
                _zoneOneShotFade.BeginPlay(_zoneOneShotPlayer, stream, targetVol, spec.FadeInSeconds);
        });
    }

    private void ActivateZonePeriodic(SoundEffectBinding spec)
    {
        if (_activeZonePeriodicBinding is not null &&
            string.Equals(_activeZonePeriodicBinding.SpecName, spec.SpecName, StringComparison.OrdinalIgnoreCase))
            return;
        _zonePeriodicGeneration++;
        _activeZonePeriodicBinding = spec;
        _zonePeriodicClipIndex = 0;
        _zonePeriodicTimer = SoundZoneGeometry.ComputePeriodicDelay(spec.RepeatIntervalSeconds, spec.SpecName, 0);
    }

    private void ClearZonePeriodic()
    {
        if (_activeZonePeriodicBinding is null) return;
        _activeZonePeriodicBinding = null; _zonePeriodicGeneration++; StopAndClearPlayer(_zonePeriodicPlayer);
    }

    private void UpdateZoneAudioFadesAndPeriodic(float dt)
    {
        _ambientFade.Advance(_ambientPlayer, dt);
        _zoneOneShotFade.Advance(_zoneOneShotPlayer, dt);
        if (_activeZonePeriodicBinding is not { } periodic || _exiting || _muted || _zonePeriodicPlayer is null) return;
        _zonePeriodicTimer -= dt;
        if (_zonePeriodicTimer > 0f) return;

        int idx = _zonePeriodicClipIndex++;
        _zonePeriodicTimer = SoundZoneGeometry.ComputePeriodicDelay(periodic.RepeatIntervalSeconds, periodic.SpecName, _zonePeriodicClipIndex);
        if (_zonePeriodicPlayer.Playing || periodic.SoundNames.Count == 0) return;

        float volDb = LinearToDb(Math.Clamp(periodic.Volume, 0f, 1f));
        long periodicGen = _zonePeriodicGeneration;
        int count = periodic.SoundNames.Count;
        for (int offset = 0; offset < count; offset++)
        {
            string clip = periodic.SoundNames[(idx + offset) % count];
            if (string.IsNullOrWhiteSpace(clip)) continue;
            if (TryResolveEmbeddedStream(clip, looping: false, out var embStream, out _))
            {
                _zonePeriodicPlayer.VolumeDb = volDb;
                _zonePeriodicPlayer.Stream = embStream;
                _zonePeriodicPlayer.Play();
                break;
            }
            if (FindChapterFsbMatch(clip) is { } fsbMatch)
            {
                DecodeAndPlayAsync(fsbMatch, stream =>
                {
                    if (_exiting || _zonePeriodicGeneration != periodicGen || _zonePeriodicPlayer is null) return;
                    _zonePeriodicPlayer.VolumeDb = volDb;
                    _zonePeriodicPlayer.Stream = stream;
                    _zonePeriodicPlayer.Play();
                }, loop: false, maxSeconds: 0);
                break;
            }
        }
    }

    private void ResolveZoneSpecStream(SoundEffectBinding spec, bool loop, int maxSeconds, Action<AudioStream> onReady, Action? onUnavailable = null)
    {
        foreach (string candidate in GetSpecCandidates(spec))
        {
            if (TryResolveEmbeddedStream(candidate, loop, out var embStream, out _))
            {
                if (!_muted) onReady(embStream);
                else onUnavailable?.Invoke();
                return;
            }
            if (FindChapterFsbMatch(candidate) is { } fsbMatch)
            {
                DecodeAndPlayAsync(fsbMatch, onReady, loop, maxSeconds, decodeFailed: onUnavailable);
                return;
            }
        }
        onUnavailable?.Invoke();
    }

    private static IEnumerable<string> GetSpecCandidates(SoundEffectBinding spec)
    {
        for (int i = 0; i < spec.SoundNames.Count; i++)
            if (!string.IsNullOrWhiteSpace(spec.SoundNames[i]))
                yield return spec.SoundNames[i];
        if (!string.IsNullOrWhiteSpace(spec.SpecName))
            yield return spec.SpecName;
    }

    private static float LinearToDb(float linear) =>
        linear <= 0.0001f ? -80f : Mathf.LinearToDb(Math.Clamp(linear, 0.0001f, 1f));

    private bool IsRadioSoundRequest(SoundEffectRequest request)
    {
        if (!request.IsVoiceOrSpeech || request.Looping)
            return false;

        if (request.VolumeCategory == RadioVolumeCategory)
            return true;

        if (IsRadioBinding(request.SpecName) || IsRadioBinding(request.Tag))
            return true;

        return request.SpecName.StartsWith("vo_R_", StringComparison.OrdinalIgnoreCase);
    }

    public bool TryPlaySchemaSound(string schemaName, bool isRadio = false)
    {
        if (_catalog is null || string.IsNullOrWhiteSpace(schemaName)) return false;
        var match = _catalog.FindMatch(schemaName, $"streams_{_currentChapter}");
        if (match is null) return false;
        PlayVoiceSample(match, isRadio || IsRadioBinding(schemaName));
        return true;
    }

    public string PlayNextAudioDiary()
    {
        if (_chapterDiaries.Count == 0)
        {
            PlaySfx("pickup");
            return "Audio Diary logged";
        }
        var sample = _chapterDiaries[_diaryIndex % _chapterDiaries.Count];
        _diaryIndex++;
        PlayVoiceSample(sample);
        return $"Playing Audio Diary: {FsbAudioCatalog.NormalizeSampleKey(sample.SampleName)}";
    }

    public void PlaySfx(string name)
    {
        if (_exiting || _muted) return;
        if (_sfxBank.TryGetValue(name, out var wav))
        {
            _sfxPlayer.PitchScale = 1.0f;
            _sfxPlayer.Stream = wav;
            _sfxPlayer.Play();
        }
    }

    public void PlaySurfaceFootstep(string? surfaceType, bool isWetSurface = false, float waterDepthMeters = 0f)
    {
        if (_exiting || _muted) return;

        var kind = AudioDirector.ClassifyFootstep(surfaceType, isWetSurface, waterDepthMeters);
        string[] prefixes;
        string fallbackKey;

        switch (kind)
        {
            case FootstepAcousticKind.ShallowWater:
                prefixes = ["footstep_water_swim", "footstep_common_step_water", "footstep_water"];
                fallbackKey = "step_water";
                break;
            case FootstepAcousticKind.WetStone:
                prefixes = ["footstep_common_step_water", "footstep_boot_step_stone", "gatherer_footstep_marble"];
                fallbackKey = "step_wet_stone";
                break;
            case FootstepAcousticKind.MetalGrate:
                prefixes = ["footstep_catwalk", "footstep_boot_step_metal", "footstep_gumboot_metal", "footstep_dressshoe_metal"];
                fallbackKey = "step_metal_grate";
                break;
            case FootstepAcousticKind.BrassMetal:
                prefixes = ["footstep_boot_step_metal", "footstep_gumboot_metal", "footstep_dressshoe_metal"];
                fallbackKey = "step_brass_metal";
                break;
            case FootstepAcousticKind.Wood:
                prefixes = ["footstep_gumboot_wood", "footstep_dressshoe_wood", "footstep_heel_wood", "footstep_boot_step_wood"];
                fallbackKey = "step_wood";
                break;
            case FootstepAcousticKind.Stone:
                prefixes = ["footstep_boot_step_stone", "gatherer_footstep_marble"];
                fallbackKey = "step_stone";
                break;
            default:
                if (!string.IsNullOrWhiteSpace(surfaceType) &&
                    (surfaceType.Contains("Carpet", StringComparison.OrdinalIgnoreCase) ||
                     surfaceType.Contains("Cloth", StringComparison.OrdinalIgnoreCase)))
                {
                    prefixes = ["footstep_boot_step_carpet", "footstep_carpet"];
                    fallbackKey = "step_carpet";
                }
                else if (!string.IsNullOrWhiteSpace(surfaceType) &&
                         (surfaceType.Contains("Dirt", StringComparison.OrdinalIgnoreCase) ||
                          surfaceType.Contains("Mud", StringComparison.OrdinalIgnoreCase) ||
                          surfaceType.Contains("Plant", StringComparison.OrdinalIgnoreCase) ||
                          surfaceType.Contains("Trash", StringComparison.OrdinalIgnoreCase) ||
                          surfaceType.Contains("Cardboard", StringComparison.OrdinalIgnoreCase) ||
                          surfaceType.Contains("Paper", StringComparison.OrdinalIgnoreCase)))
                {
                    prefixes = ["footstep_common_step_mud", "footstep_common_turn_dirt", "footstep_dirt", "footstep_boot_step_trash"];
                    fallbackKey = "step_dirt";
                }
                else
                {
                    prefixes = ["footstep_gumboot_concrete", "footstep_dressshoe_concrete", "footstep_barefoot_concrete", "footstep_boot_step_stone"];
                    fallbackKey = "step";
                }
                break;
        }

        if (_embeddedSounds is not null)
        {
            foreach (string prefix in prefixes)
            {
                var matches = _embeddedSounds.FindByPrefixOrGroup(prefix);
                if (matches.Count == 0) continue;

                int startIdx = Random.Shared.Next(matches.Count);
                var chosen = matches[startIdx];
                if (matches.Count > 1 && string.Equals(chosen.FullName, _lastFootstepName, StringComparison.OrdinalIgnoreCase))
                    chosen = matches[(startIdx + 1) % matches.Count];

                if (TryResolveEmbeddedStream(chosen.FullName, false, out var stream, out _))
                {
                    _lastFootstepName = chosen.FullName;
                    _footstepPlayer.PitchScale = 0.94f + Random.Shared.NextSingle() * 0.12f;
                    _footstepPlayer.Stream = stream;
                    _footstepPlayer.Play();
                    return;
                }
            }
        }

        if (_catalog is not null)
        {
            foreach (string prefix in prefixes)
            {
                var match = _catalog.FindMatch(prefix, $"streams_{_currentChapter}");
                if (match is not null)
                {
                    _footstepPlayer.PitchScale = 0.94f + Random.Shared.NextSingle() * 0.12f;
                    DecodeAndPlayAsync(match, _footstepPlayer, loop: false, maxSeconds: 3);
                    return;
                }
            }
        }

        if (_sfxBank.TryGetValue(fallbackKey, out var wav) || _sfxBank.TryGetValue("step", out wav))
        {
            _footstepPlayer.PitchScale = 0.94f + Random.Shared.NextSingle() * 0.12f;
            _footstepPlayer.Stream = wav;
            _footstepPlayer.Play();
        }
    }

    public void PlayDoorSound(string? schemaName, bool open)
    {
        if (_exiting || _muted) return;

        if (!string.IsNullOrWhiteSpace(schemaName))
        {
            if (TryResolveEmbeddedStream(schemaName, false, out var exactStream, out _))
            {
                _sfxPlayer.PitchScale = 1.0f;
                _sfxPlayer.Stream = exactStream;
                _sfxPlayer.Play();
                return;
            }

            if (_embeddedSounds is not null)
            {
                var matches = _embeddedSounds.FindByPrefixOrGroup(schemaName);
                if (matches.Count > 0)
                {
                    string actionHint = open ? "open" : "close";
                    var chosen = matches[Random.Shared.Next(matches.Count)];
                    for (int i = 0; i < matches.Count; i++)
                    {
                        if (matches[i].Name.Contains(actionHint, StringComparison.OrdinalIgnoreCase))
                        {
                            chosen = matches[i];
                            break;
                        }
                    }

                    if (TryResolveEmbeddedStream(chosen.FullName, false, out var stream, out _))
                    {
                        _sfxPlayer.PitchScale = 1.0f;
                        _sfxPlayer.Stream = stream;
                        _sfxPlayer.Play();
                        return;
                    }
                }
            }

            if (_catalog is not null)
            {
                var match = _catalog.FindMatch(schemaName, $"streams_{_currentChapter}");
                if (match is not null)
                {
                    _sfxPlayer.PitchScale = 1.0f;
                    DecodeAndPlayAsync(match, _sfxPlayer, loop: false, maxSeconds: 6);
                    return;
                }
            }
        }

        _sfxPlayer.PitchScale = open ? 1.0f : 0.9f;
        if (_sfxBank.TryGetValue("door_slide", out var fallback))
        {
            _sfxPlayer.Stream = fallback;
            _sfxPlayer.Play();
        }
    }

    private void OnMusicFinished()
    {
        if (_exiting || _chapterMusic.Count == 0 || _muted) return;
        _musicIndex = (_musicIndex + 1) % _chapterMusic.Count;
        PlayMusicSample(_chapterMusic[_musicIndex]);
    }

    private void PlayMusicSample(FsbSampleInfo sample)
    {
        string key = $"{sample.BankName}:{sample.SampleName}";
        if (string.Equals(_currentMusicKey, key, StringComparison.OrdinalIgnoreCase)) return;
        _currentMusicKey = key;
        CurrentMusicName = FsbAudioCatalog.NormalizeSampleKey(sample.SampleName);
        DecodeAndPlayAsync(sample, _musicPlayer, loop: false, maxSeconds: 95);
    }

    private void PlayVoiceSample(FsbSampleInfo sample, bool isRadio = false)
    {
        _voiceName = FsbAudioCatalog.NormalizeSampleKey(sample.SampleName);
        DecodeAndPlayAsync(sample, _voiceChannel.Prepare(-3f, isRadio: isRadio), loop: false, maxSeconds: 60);
    }

    private static string BuildFsbCacheKey(FsbSampleInfo sample, int maxSeconds, bool loop) =>
        $"{sample.BankName}:{sample.SampleName}:{maxSeconds}:{loop}";

    private AudioStreamWav StoreDecodedWav(string cacheKey, DecodedPcmAudio decoded, bool loop)
    {
        var wav = new AudioStreamWav
        {
            Format = AudioStreamWav.FormatEnum.Format16Bits,
            MixRate = decoded.SampleRate,
            Stereo = decoded.Channels == 2,
            Data = decoded.Pcm16Bytes,
            LoopMode = loop ? AudioStreamWav.LoopModeEnum.Forward : AudioStreamWav.LoopModeEnum.Disabled,
            LoopEnd = decoded.Pcm16Bytes.Length / (decoded.Channels * 2)
        };
        if (_decodedCache.Count > 64) _decodedCache.Clear();
        _decodedCache[cacheKey] = wav;
        return wav;
    }

    private void DecodeAndPlayAsync(FsbSampleInfo sample, AudioStreamPlayer player, bool loop, int maxSeconds)
    {
        DecodeAndPlayAsync(sample, stream =>
        {
            player.Stream = stream;
            player.Play();
        }, loop, maxSeconds);
    }

    private Task DecodeAndPlayAsync(FsbSampleInfo sample, Action<AudioStream> play, bool loop, int maxSeconds,
        Action? decodeFailed = null)
    {
        if (_exiting) return Task.CompletedTask;
        string cacheKey = BuildFsbCacheKey(sample, maxSeconds, loop);
        if (_decodedCache.TryGetValue(cacheKey, out var cached))
        {
            if (!_muted) play(cached);
            else decodeFailed?.Invoke();
            return Task.CompletedTask;
        }

        _pendingDecodes.RemoveAll(task => task.IsCompleted);
        var playback = DecodeStreamAsync(sample, play, cacheKey, loop, maxSeconds, decodeFailed);
        _pendingDecodes.Add(playback);
        return playback;
    }

    private async Task DecodeStreamAsync(FsbSampleInfo sample, Action<AudioStream> play, string cacheKey, bool loop,
        int maxSeconds, Action? decodeFailed)
    {
        bool prepared = false;
        try
        {
            // Only PCM decoding runs on the worker. The continuation uses Godot's main-thread context.
            var decoded = await Task.Run(() => FsbAudioCatalog.Decode(sample, maxSeconds));
            // A worker can finish after the scene has paused, before the next audio request is submitted.
            while (!_exiting && GetTree().Paused)
            {
                _resumePlayback ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                await _resumePlayback.Task;
            }
            if (_exiting || decoded is null || decoded.Pcm16Bytes.Length == 0) return;
            var wav = StoreDecodedWav(cacheKey, decoded, loop);
            if (!_muted)
            {
                play(wav);
                prepared = true;
            }
        }
        catch (Exception ex)
        {
            GD.PushError($"Audio playback failed for {sample.SampleName}: {ex.Message}");
        }
        finally
        {
            if (!prepared) decodeFailed?.Invoke();
        }
    }

    private void BuildProceduralSfx()
    {
        _sfxBank["wrench_swing"] = SynthWave(0.18f, (t, rng) =>
            (MathF.Sin(t * 950f * (1f - t * 2.5f)) * 0.25f + (rng.NextSingle() * 2f - 1f) * 0.45f) * MathF.Exp(-t * 14f));
        _sfxBank["wrench_hit"] = SynthWave(0.24f, (t, rng) =>
            (MathF.Sin(t * 2100f) * 0.55f + MathF.Sin(t * 3420f) * 0.35f + (rng.NextSingle() * 2f - 1f) * 0.4f) * MathF.Exp(-t * 16f));
        _sfxBank["pistol_shot"] = SynthWave(0.22f, (t, rng) =>
            ((rng.NextSingle() * 2f - 1f) * 0.85f + MathF.Sin(t * 620f * MathF.Exp(-t * 12f)) * 0.55f) * MathF.Exp(-t * 18f));
        _sfxBank["reload"] = SynthWave(0.20f, (t, rng) =>
            (t is > 0.02f and < 0.06f || t is > 0.12f and < 0.16f ? (MathF.Sin(t * 4200f) * 0.5f + (rng.NextSingle() * 2f - 1f) * 0.3f) : 0f));
        _sfxBank["electro_bolt"] = SynthWave(0.32f, (t, rng) =>
            (MathF.Sin(t * 1800f + MathF.Sin(t * 190f) * 8f) * 0.45f + (rng.NextSingle() * 2f - 1f) * 0.55f) * MathF.Exp(-t * 6.5f));
        _sfxBank["door_slide"] = SynthWave(0.45f, (t, rng) =>
            (MathF.Sin(t * 360f) * 0.35f + MathF.Sin(t * 540f) * 0.2f + (rng.NextSingle() * 2f - 1f) * 0.25f) * MathF.Sin(MathF.Min(1f, t / 0.45f) * MathF.PI));
        _sfxBank["door_locked"] = SynthWave(0.16f, (t, _) =>
            MathF.Sin(t * 480f) * 0.45f * MathF.Exp(-t * 22f));
        _sfxBank["switch"] = SynthWave(0.12f, (t, _) =>
            (MathF.Sin(t * 2800f) * 0.5f + MathF.Sin(t * 1400f) * 0.4f) * MathF.Exp(-t * 28f));
        _sfxBank["pickup"] = SynthWave(0.22f, (t, _) =>
            (MathF.Sin(t * (t < 0.09f ? 3200f : 4400f)) * 0.4f) * MathF.Exp(-t * 10f));
        _sfxBank["step"] = SynthWave(0.08f, (t, rng) =>
            ((rng.NextSingle() * 2f - 1f) * 0.22f + MathF.Sin(t * 380f) * 0.18f) * MathF.Exp(-t * 38f));
        _sfxBank["step_water"] = SynthWave(0.26f, (t, rng) =>
            ((rng.NextSingle() * 2f - 1f) * 0.45f * MathF.Sin(MathF.Min(1f, t / 0.26f) * MathF.PI)
             + MathF.Sin(t * (220f + 90f * MathF.Sin(t * 40f))) * 0.20f * MathF.Exp(-t * 10f)) * MathF.Exp(-t * 6.0f));
        _sfxBank["step_wet_stone"] = SynthWave(0.16f, (t, rng) =>
            ((rng.NextSingle() * 2f - 1f) * 0.24f + MathF.Sin(t * 540f) * 0.24f) * MathF.Exp(-t * 32f)
            + (t > 0.03f ? ((rng.NextSingle() * 2f - 1f) * 0.22f + MathF.Sin(t * 1350f) * 0.10f) * MathF.Exp(-(t - 0.03f) * 18f) : 0f));
        _sfxBank["step_metal_grate"] = SynthWave(0.15f, (t, rng) =>
            (MathF.Sin(t * 1420f) * 0.28f + MathF.Sin(t * 2380f) * 0.24f + MathF.Sin(t * 3640f) * 0.14f + (rng.NextSingle() * 2f - 1f) * 0.20f) * MathF.Exp(-t * 20f));
        _sfxBank["step_brass_metal"] = SynthWave(0.12f, (t, rng) =>
            (MathF.Sin(t * 240f) * 0.36f + MathF.Sin(t * 620f) * 0.20f + MathF.Sin(t * 930f) * 0.10f + (rng.NextSingle() * 2f - 1f) * 0.14f) * MathF.Exp(-t * 26f));
        _sfxBank["step_wood"] = SynthWave(0.10f, (t, rng) =>
            (MathF.Sin(t * 210f) * 0.36f + MathF.Sin(t * 420f) * 0.20f + (rng.NextSingle() * 2f - 1f) * 0.12f) * MathF.Exp(-t * 26f));
        _sfxBank["step_carpet"] = SynthWave(0.09f, (t, rng) =>
            ((rng.NextSingle() * 2f - 1f) * 0.14f + MathF.Sin(t * 160f) * 0.08f) * MathF.Exp(-t * 30f));
        _sfxBank["step_stone"] = SynthWave(0.085f, (t, rng) =>
            ((rng.NextSingle() * 2f - 1f) * 0.24f + MathF.Sin(t * 580f) * 0.26f + MathF.Sin(t * 1180f) * 0.12f) * MathF.Exp(-t * 36f));
        _sfxBank["step_dirt"] = SynthWave(0.12f, (t, rng) =>
            ((rng.NextSingle() * 2f - 1f) * 0.28f + MathF.Sin(t * 210f) * 0.10f) * MathF.Exp(-t * 22f));
        _sfxBank["save"] = SynthWave(0.26f, (t, _) =>
            (MathF.Sin(t * 2600f) * 0.3f + MathF.Sin(t * 3900f) * 0.25f) * MathF.Exp(-t * 9f));
    }

    private static AudioStreamWav SynthWave(float durationSec, Func<float, Random, float> sampleFn)
    {
        const int rate = 22050;
        int count = Math.Max(1, (int)(rate * durationSec));
        var data = new byte[count * 2];
        var rng = new Random(42);
        for (int i = 0; i < count; i++)
        {
            float t = (float)i / rate;
            float v = Math.Clamp(sampleFn(t, rng), -1f, 1f);
            short s = (short)(v * 26000f);
            data[i * 2] = (byte)(s & 0xFF);
            data[i * 2 + 1] = (byte)((s >> 8) & 0xFF);
        }
        return new AudioStreamWav
        {
            Format = AudioStreamWav.FormatEnum.Format16Bits,
            MixRate = rate,
            Stereo = false,
            Data = data
        };
    }
}
