using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace StayLobby
{
    [HarmonyPatch]
    internal static class VoicePool
    {
        // V81 includes inactive Dissonance pool entries in every refresh.
        // After disconnect these have no player to bind. Keep active entries
        // and inactive entries with a player or pending playback name.
        [HarmonyTranspiler, HarmonyPatch(typeof(StartOfRound), "RefreshPlayerVoicePlaybackObjects")]
        private static IEnumerable<CodeInstruction> SkipReleasedPlayback(IEnumerable<CodeInstruction> source)
        {
            int matches = 0;
            foreach (var op in source)
            {
                yield return op;
                if (op.opcode == OpCodes.Call && op.operand is MethodInfo m &&
                    m.DeclaringType == typeof(UnityEngine.Object) && m.Name == "FindObjectsOfType" &&
                    m.ReturnType == typeof(PlayerVoiceIngameSettings[]))
                {
                    matches++;
                    yield return CodeInstruction.Call(typeof(VoicePool), nameof(BindablePlayback));
                }
            }
            if (matches != 1) throw new InvalidOperationException("Unexpected V81 playback lookup count: " + matches);
        }

        private static PlayerVoiceIngameSettings[] BindablePlayback(PlayerVoiceIngameSettings[] sources)
        {
            bool Bindable(PlayerVoiceIngameSettings s) => s && (s.isActiveAndEnabled || s._playerState != null ||
                (s._playbackComponent && !string.IsNullOrEmpty(s._playbackComponent.PlayerName)));
            return Array.TrueForAll(sources, Bindable) ? sources : Array.FindAll(sources, Bindable);
        }
    }
}
