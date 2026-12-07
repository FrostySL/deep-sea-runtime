using DeepSea.Core;
using DeepSea.Packages;

namespace DeepSea.Game;

/// <summary>Plays a collected audio diary and queues its localized subtitle.</summary>
internal sealed class AudioDiaryPlayback(
    AudioManager audio, LocalizationReader localization, CutsceneDirector cutscenes, LevelScriptRuntime scripts)
{
    public string Play(LevelInteractable item)
    {
        string message = audio.PlayNextAudioDiary();
        string? itemLeaf = item.ItemClassName is { } itemClass ? itemClass[(itemClass.LastIndexOf('.') + 1)..] : null;
        string? diaryText = (itemLeaf is not null ? localization.TryGetDiaryText(itemLeaf) : null)
            ?? localization.TryGetDiaryText(item.Label);
        if (diaryText is not null)
        {
            cutscenes.HandleWorldAction(new WorldActionRequest(scripts.TimeSeconds, 0, 0, "ActionAISpeech",
                new Dictionary<string, object?> { ["Subtitle"] = diaryText, ["Duration"] = 8f }, Array.Empty<int>()));
        }
        return message;
    }
}
