using BepInEx;
using BepInEx.Bootstrap;
using HarmonyLib;

namespace StayLobby
{
    [BepInPlugin("ALAN_TEAM.StayLobbyVoice", "StayLobby Voice Only", "0.1.0")]
    [BepInDependency("ALAN_TEAM.StayLobby", BepInDependency.DependencyFlags.SoftDependency)]
    public sealed class VoiceOnly : BaseUnityPlugin
    {
        private void Awake()
        {
            if (Chainloader.PluginInfos.ContainsKey("ALAN_TEAM.StayLobby")) return;
            new Harmony(Info.Metadata.GUID).PatchAll(typeof(VoicePool));
            Logger.LogInfo("V81 voice pool fix active (client only, no lobby handshake)");
        }
    }
}
