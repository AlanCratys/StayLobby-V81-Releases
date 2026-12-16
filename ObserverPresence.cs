using System.Collections.Generic;
using Dissonance.Audio.Playback;
using Dissonance.Integrations.Unity_NFGO;
using GameNetcodeStuff;
using UnityEngine;

namespace StayLobby
{
    // Local presentation only. Never disable the network object or the voice session.
    internal sealed class ObserverPresence
    {
        private readonly PlayerControllerB player;
        private readonly List<Renderer> found = new();
        private readonly HashSet<Renderer> hidden = new();
        private readonly List<Collider> foundColliders = new();
        private readonly HashSet<Collider> disabledColliders = new();
        private NfgoPlayer voiceTracker;
        private float nextScan;
        private float nextVoiceBind;
        private AudioSource muted;
        private bool restoreBillboard;
        private bool restoreController;
        private bool parked;

        internal ObserverPresence(PlayerControllerB player) => this.player = player;

        internal bool Refresh(StartOfRound round, PlayerControllerB listener, bool refreshModel)
        {
            if (!player) return false;
            player.isPlayerDead = true;
            player.isPlayerControlled = false;
            if (refreshModel)
            {
                if (player.thisController && player.thisController.enabled)
                {
                    restoreController = true;
                    player.thisController.enabled = false;
                }
                // Suits and cosmetics can be attached after the roster RPC.
                if (Time.unscaledTime >= nextScan)
                {
                    nextScan = Time.unscaledTime + 0.2f;
                    player.GetComponentsInChildren(true, found);
                    foreach (var renderer in found)
                    {
                        if (!renderer || renderer.forceRenderingOff || renderer.GetComponentInParent<GrabbableObject>()) continue;
                        if (renderer is MeshRenderer || renderer is SkinnedMeshRenderer) hidden.Add(renderer);
                    }
                    player.GetComponentsInChildren(true, foundColliders);
                    foreach (var col in foundColliders)
                    {
                        if (!col || !col.enabled || col is CharacterController || col.GetComponentInParent<GrabbableObject>()) continue;
                        disabledColliders.Add(col);
                    }
                }
                foreach (var renderer in hidden)
                    if (renderer && !renderer.forceRenderingOff) renderer.forceRenderingOff = true;
                foreach (var col in disabledColliders)
                    if (col && col.enabled) col.enabled = false;
                if (round && round.notSpawnedPosition &&
                    (player.transform.position - round.notSpawnedPosition.position).sqrMagnitude > 4f)
                {
                    player.transform.position = round.notSpawnedPosition.position;
                    if (!parked)
                    {
                        parked = true;
                        Plugin.DebugLog($"observer parked slot={player.playerClientId}, colliders={disabledColliders.Count}");
                    }
                }
                if (player.usernameBillboard && player.usernameBillboard.gameObject.activeSelf)
                {
                    restoreBillboard = true;
                    player.usernameBillboard.gameObject.SetActive(false);
                }
            }

            var source = ResolveVoiceSource(round, out bool bound);
            bool silence = listener && LobbyStatus.MuteObserver(listener == player, listener.isPlayerDead);
            if (!silence || muted != source) ReleaseVoice();
            if (silence && source && !source.mute)
            {
                bool changed = muted != source;
                muted = source;
                source.mute = true;
                if (changed)
                    Plugin.DebugLog($"observer voice muted slot={player.playerClientId}, bound={bound}");
            }

            if (!bound && source && Time.unscaledTime >= nextVoiceBind)
            {
                nextVoiceBind = Time.unscaledTime + 1f;
                return true;
            }
            return false;
        }

        private AudioSource ResolveVoiceSource(StartOfRound round, out bool bound)
        {
            var source = player.currentVoiceChatAudioSource;
            if (!source && player.currentVoiceChatIngameSettings)
                source = player.currentVoiceChatIngameSettings.voiceAudio;
            if (source)
            {
                bound = true;
                return source;
            }

            bound = false;
            // Dissonance spawns VoicePlayback asynchronously after late join, leaving an
            // unbound AudioSource floating near the ship until RefreshPlayerVoicePlaybackObjects runs.
            if (player.voicePlayerState?.Playback is VoicePlayback direct && direct.AudioSource)
                return direct.AudioSource;

            var comms = round ? round.voiceChatModule : null;
            if (!comms) return null;
            if (!voiceTracker) voiceTracker = player.GetComponentInChildren<NfgoPlayer>(true);
            string id = voiceTracker ? voiceTracker.PlayerId : null;
            if (string.IsNullOrEmpty(id)) return null;
            return comms.FindPlayer(id)?.Playback is VoicePlayback playback ? playback.AudioSource : null;
        }

        private void ReleaseVoice()
        {
            if (muted) muted.mute = false;
            muted = null;
        }

        internal void Release()
        {
            ReleaseVoice();
            foreach (var renderer in hidden)
                if (renderer) renderer.forceRenderingOff = false;
            foreach (var col in disabledColliders)
                if (col) col.enabled = true;
            disabledColliders.Clear();
            if (restoreController && player && player.thisController)
                player.thisController.enabled = true;
            restoreController = false;
            parked = false;
            if (restoreBillboard && player && player.usernameBillboard)
                player.usernameBillboard.gameObject.SetActive(true);
        }
    }
}
