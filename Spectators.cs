using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using GameNetcodeStuff;
using Dissonance.Integrations.Unity_NFGO;
using HarmonyLib;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;
using Slot = StayLobby.LobbyStatus.Slot;

namespace StayLobby
{
    [HarmonyPatch]
    internal static class Spectators
    {
        private static readonly Dictionary<ulong, NetworkManager.ConnectionApprovalResponse> pending = new();
        private static readonly Dictionary<int, ObserverPresence> observers = new();
        private static readonly MethodInfo nextPlayer = typeof(PlayerControllerB).GetMethod("SpectateNextPlayer",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        internal static int Count => observers.Count;
        internal static bool IsObserver(int index) => observers.ContainsKey(index);
        internal static bool HasPending => pending.Count != 0;
        internal static void Reserve(ulong client, NetworkManager.ConnectionApprovalResponse response) => pending[client] = response;
        internal static bool IsReserved(ulong client, NetworkManager.ConnectionApprovalResponse response) =>
            pending.TryGetValue(client, out var saved) && ReferenceEquals(saved, response);

        [HarmonyPrefix, HarmonyPatch(typeof(StartOfRound), "OnClientDisconnect")]
        internal static void CancelReservation(ulong __0) => pending.Remove(__0);

        [HarmonyPrefix, HarmonyPatch(typeof(StartOfRound), "OnClientConnect")]
        private static bool CheckArrival(StartOfRound __instance, ulong __0)
        {
            if (!__instance.IsHost || __0 == NetworkManager.ServerClientId) return true;
            var transition = LobbyPatches.GetTransition(__instance);
            bool reserved = pending.ContainsKey(__0);
            string moonBlockReason = null;
            if (transition == DynamicTransition.None)
            {
                if (!reserved && !LobbyPatches.InRound(__instance)) return true;
                if (reserved && LobbyPatches.CanSpectate(__instance, __0, out moonBlockReason))
                {
                    Plugin.DebugLog($"spectator arrived client={__0}");
                    return true;
                }
            }

            pending.Remove(__0);
            StandaloneLobby.CancelClient(__0);
            LobbyPatches.ClearClient(__0);
            var manager = GameNetworkManager.Instance;
            if (manager != null && !__instance.ClientPlayerList.ContainsKey(__0))
            {
                int before = manager.connectedPlayers;
                manager.connectedPlayers = LobbyStatus.RollbackConnectedPlayers(before, __instance.ClientPlayerList.Count);
                Plugin.DebugLog($"rejected arrival client={__0}, transition={transition}, reserved={reserved}, moonBlock={moonBlockReason}, connectedPlayers={before}->{manager.connectedPlayers}, roster={__instance.ClientPlayerList.Count}");
            }
            NetworkManager.Singleton?.DisconnectClient(__0, LobbyPatches.ArrivalRejectionReason(__instance, moonBlockReason));
            return false;
        }

        [HarmonyPostfix, HarmonyPatch(typeof(GameNetworkManager), "Singleton_OnClientDisconnectCallback")]
        private static void OnNetworkDisconnect(ulong __0)
        {
            var net = NetworkManager.Singleton;
            if (net == null || !net.IsServer || __0 == NetworkManager.ServerClientId) return;
            pending.Remove(__0);
            StandaloneLobby.CancelClient(__0);
            LobbyPatches.ClearClient(__0);
        }

        [HarmonyPrefix, HarmonyPriority(Priority.First)]
        [HarmonyPatch(typeof(StartOfRound), "OnPlayerConnectedClientRpc")]
        private static void SyncRoster(StartOfRound __instance, ulong __0, ref ulong[] __2, int __3,
            out (Slot[] Slots, float Time, LevelWeatherType Weather) __state)
        {
            var roster = LobbyStatus.Unpack(ref __2, out float time, out bool mixed);
            __state = (roster, time, __instance.currentLevel ? __instance.currentLevel.currentWeather : (LevelWeatherType)(-1));
            if (roster != null)
            {
                if (__0 == NetworkManager.Singleton.LocalClientId)
                {
                    // The initial NGO additive synchronization can skip V81's
                    // SceneManager_OnLoad. Retire the orbit sky before ChangePlanet
                    // and spectator effects can render a frame with both suns.
                    WorldSync.HideOrbitSky(__instance);
                    MixedLobby.SilenceLocalObserver = mixed;
                    repairLocal = true;
                    publishAttempts = 0;
                    nextPublish = Time.unscaledTime + 0.5f;
                    QueueVoiceCheck();
                    __instance.inShipPhase = false;
                    // Ship is already landed. Setting shipDoorsEnabled early keeps V81's
                    // SceneManager_OnLoadComplete1 from activating the ~5s landing overlay.
                    __instance.shipDoorsEnabled = true;
                    FinishObserverLoading();
                    __instance.StartCoroutine(EnterView(__instance, __3, time));
                }
                return;
            }
            if (!__instance.IsHost || !pending.Remove(__0)) return;
            var slots = new Slot[__2.Length];
            for (int index = 0; index < slots.Length; index++)
            {
                var player = __instance.allPlayerScripts[index];
                if (index == __3 || observers.ContainsKey(index)) slots[index] = Slot.Observer;
                else if (__2[index] != 999) slots[index] = player.isPlayerDead ? Slot.Dead : Slot.Alive;
            }
            mixed = LobbyPatches.HasVanilla(__instance);
            if (mixed) MixedLobby.Defer(__0);
            __2 = LobbyStatus.Pack(__2, slots, TimeOfDay.Instance.globalTime, mixed);
        }

        [HarmonyPostfix, HarmonyPriority(Priority.Last)]
        [HarmonyPatch(typeof(StartOfRound), "OnPlayerConnectedClientRpc")]
        private static void ApplyRoster(StartOfRound __instance, ulong __0, int __3,
            (Slot[] Slots, float Time, LevelWeatherType Weather) __state)
        {
            var slots = __state.Slots;
            if (slots == null)
            {
                if (__instance.IsHost && __instance.inShipPhase && __0 != NetworkManager.ServerClientId
                    && !IsObserver(__3) && (!Settings.EnableQueue.Value || LobbyControlAdapter.OwnsApproval()))
                    WorldSync.SyncOrbitJoin(__instance, __3, __0);
                return;
            }
            ReleaseAll();
            __instance.livingPlayers = slots.Count(slot => slot == Slot.Alive);
            for (int index = 0; index < slots.Length; index++)
            {
                var player = __instance.allPlayerScripts[index];
                var slot = slots[index];
                player.isPlayerControlled = slot == Slot.Alive;
                player.isPlayerDead = slot == Slot.Observer || slot == Slot.Dead;
                if (slot == Slot.Observer) observers.Add(index, new ObserverPresence(player));
                if (slot == Slot.Dead) player.DisablePlayerModel(player.gameObject, false, false);
            }
            if (observers.Count > 0) hadObservers = true;
            if (__0 != NetworkManager.Singleton.LocalClientId) BindVision(__instance);
            else if (__instance.currentLevel)
            {
                WorldSync.HideOrbitSky(__instance);
                var scene = SceneManager.GetSceneByName(__instance.currentLevel.sceneName);
                if (!suspendedOrbitLight && scene.isLoaded) SuspendOrbitShadows(scene);
            }
            RefreshPresence(__instance);
            // V81 resets every non-server recipient to orbit on each roster RPC.
            if (!__instance.IsHost && __0 != NetworkManager.Singleton.LocalClientId
                && WorldSync.Landed(__instance))
            {
                if (TimeOfDay.Instance) TimeOfDay.Instance.globalTime = __state.Time;
                __instance.currentLevel.currentWeather = __state.Weather;
                WorldSync.RestoreMonitors(__instance);
            }
            if (__instance.IsHost) RefreshPublishedVoices(__instance);
            Plugin.DebugLog($"observers={Count}, living={__instance.livingPlayers}");
        }

        // Initial NGO synchronization may skip the normal Load event.
        // The local controller can already exist before the roster arrives.
        // Only suspend vanilla orbit shadows if a moon casts directional
        // shadows too. Do not touch custom suns or change HDRP settings.
        private static Light suspendedOrbitLight;
        private static LightShadows previousOrbitShadows;
        private static Scene shadowScene;
        internal static void MoonSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (mode == LoadSceneMode.Additive) SuspendOrbitShadows(scene);
        }

        private static void SuspendOrbitShadows(Scene scene)
        {
            var net = NetworkManager.Singleton;
            if (!Settings.EnableLateJoin.Value || !net || !net.IsClient || net.IsServer ||
                suspendedOrbitLight) return;
            var lights = UnityEngine.Object.FindObjectsByType<Light>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            bool Shadow(Light l, string parent, string name) => l.name == name && l.transform.parent &&
                l.transform.parent.name == parent && l.type == LightType.Directional && l.shadows != LightShadows.None;
            var orbit = Array.Find(lights, l => l.gameObject.scene.name == "SampleSceneRelay" && Shadow(l, "Sky", "Sun"));
            if (!orbit || !Array.Exists(lights, l => l.gameObject.scene == scene &&
                Shadow(l, "SunAnimContainer", "SunWithShadows"))) return;
            shadowScene = scene;
            suspendedOrbitLight = orbit;
            // V81 can enable the light again during roster assignment.
            previousOrbitShadows = orbit.shadows;
            orbit.shadows = LightShadows.None;
            SceneManager.sceneUnloaded += RestoreOrbitLight;
            UnityEngine.Rendering.RenderPipelineManager.beginContextRendering += GuardOrbitShadows;
            Plugin.DebugLog($"suspended orbit shadows for {scene.name}");
        }

        // Animators can write the sky after LateUpdate, including the first
        // frame before the roster is ready. Check the actual render boundary.
        private static void GuardOrbitShadows(UnityEngine.Rendering.ScriptableRenderContext context, List<Camera> cameras)
        {
            if (suspendedOrbitLight && suspendedOrbitLight.shadows != LightShadows.None)
                suspendedOrbitLight.shadows = LightShadows.None;
        }

        private static void RestoreOrbitLight(Scene scene)
        {
            if (scene != shadowScene) return;
            SceneManager.sceneUnloaded -= RestoreOrbitLight;
            UnityEngine.Rendering.RenderPipelineManager.beginContextRendering -= GuardOrbitShadows;
            if (suspendedOrbitLight && suspendedOrbitLight.shadows == LightShadows.None)
                suspendedOrbitLight.shadows = previousOrbitShadows;
            suspendedOrbitLight = null;
            shadowScene = default;
        }

        // A manual lever calls ShipLeave directly. Only automatic departures
        // run V81's gameOverAnimation and switch the spectator to its handle.
        [HarmonyPostfix, HarmonyPatch(typeof(StartOfRound), "ShipLeave")]
        private static void FollowDeparture(StartOfRound __instance)
        {
            var local = __instance.localPlayerController;
            if (!__instance.shipLeftAutomatically && local && local.isPlayerDead &&
                IsObserver((int)local.playerClientId))
                __instance.StartCoroutine(DepartureView(__instance, local));
        }

        private static IEnumerator DepartureView(StartOfRound round, PlayerControllerB local)
        {
            yield return new WaitForSeconds(1.5f);
            if (!round || !round.shipIsLeaving || round.inShipPhase || round.shipLeftAutomatically ||
                !local || local != round.localPlayerController || !local.isPlayerDead ||
                !IsObserver((int)local.playerClientId) || round.overrideSpectateCamera ||
                !round.gameOverCameraHandle || !round.spectateCamera || round.activeCamera != round.spectateCamera)
                yield break;
            round.SetSpectateCameraToGameOverMode(true, null);
            local.SetSpectatedPlayerEffects(true);
            Plugin.DebugLog("observer departure camera active");
        }

        private static IEnumerator EnterView(StartOfRound round, int index, float time)
        {
            yield return null;
            if (!round || index < 0 || index >= round.allPlayerScripts.Length) yield break;
            var player = round.allPlayerScripts[index];
            string sceneName = round.currentLevel ? round.currentLevel.sceneName : null;
            Plugin.DebugLog($"observer waiting slot={index}, scene={sceneName}, owner={player.IsOwner}");
            float timeout = Time.realtimeSinceStartup + 30f;
            while (round && !round.shipIsLeaving && !round.inShipPhase && observers.ContainsKey(index)
                && (!player.IsOwner || string.IsNullOrEmpty(sceneName) || !SceneManager.GetSceneByName(sceneName).isLoaded))
            {
                if (Time.realtimeSinceStartup > timeout)
                {
                    Debug.LogError("[StayLobby] scene or ownership sync timed out");
                    GameNetworkManager.Instance.Disconnect();
                    yield break;
                }
                yield return null;
                if (round && round.currentLevel) sceneName = round.currentLevel.sceneName;
            }
            if (!round || !observers.ContainsKey(index)) yield break;
            if (round.shipIsLeaving || round.inShipPhase)
            {
                if (player && player.IsOwner && round.localPlayerController != player)
                {
                    player.justConnected = false;
                    player.ConnectClientToPlayerObject();
                }
                FinishObserverLoading();
                Plugin.DebugLog($"observer exited early due to ship transition slot={index}, leaving={round.shipIsLeaving}, orbit={round.inShipPhase}");
                yield break;
            }
            try
            {
                if (round.localPlayerController != player)
                {
                    player.justConnected = false;
                    player.ConnectClientToPlayerObject();
                }
                Plugin.DebugLog($"observer scene ready slot={index}, scene={sceneName}");
                round.shipHasLanded = true;
                round.shipDoorsEnabled = true;
                round.newGameIsLoading = false;
                GameNetworkManager.Instance.gameHasStarted = true;
                var clock = TimeOfDay.Instance;
                if (clock && round.currentLevel)
                {
                    clock.globalTime = time;
                    clock.currentDayTimeStarted = true;
                    clock.movingGlobalTimeForward = round.currentLevel.planetHasTime;
                }
                GenerateInterior(round);
                WorldSync.RestoreMonitors(round);
                WorldSync.RequestSnapshot();
                player.gameplayCamera.enabled = false;
                player.visorCamera.enabled = false;
                player.cursorTip.text = string.Empty;
                player.cursorIcon.enabled = false;
                player.thisPlayerModelArms.enabled = false;
                player.playerScreen.enabled = true;
                Cursor.lockState = CursorLockMode.Locked;
                Cursor.visible = false;
                player.localVisor.position = round.notSpawnedPosition.position;
                player.ChangeAudioListenerToObject(round.spectateCamera.gameObject);
                round.SwitchCamera(round.spectateCamera);
                BindVision(round);
                var hud = HUDManager.Instance;
                if (hud)
                {
                    hud.HideHUD(true);
                    // Vanilla spectate HUD elements (Spectating text, player boxes, vote-to-leave)
                    // live under gameOverAnimator. Advance past the red death intro immediately so
                    // vanilla clients see clean spectate UI while ReviveDeadPlayers resets it cleanly.
                    if (hud.gameOverAnimator)
                    {
                        hud.gameOverAnimator.ResetTrigger("revive");
                        hud.gameOverAnimator.SetTrigger("gameOver");
                        hud.gameOverAnimator.Update(0f);
                        hud.gameOverAnimator.Update(5f);
                    }
                }
                player.isInGameOverAnimation = 0f;
                player.hasBegunSpectating = true;
                nextPlayer.Invoke(player, new object[] { false });
                if (hud)
                {
                    if (player.spectatedPlayerScript)
                        hud.SetSpectatingTextToPlayer(player.spectatedPlayerScript);
                    hud.UpdateBoxesSpectateUI();
                }
                FinishObserverLoading();
                Plugin.DebugLog($"spectator camera active slot={index}, target={player.spectatedPlayerScript?.playerClientId}, loading=false");
            }
            catch (Exception error)
            {
                Debug.LogError($"[StayLobby] spectator initialization failed: {error}");
                GameNetworkManager.Instance.Disconnect();
            }
        }

        // A late client misses V81's openingDoorsSequence. Its scene callback can also arrive
        // before or after the roster, so snap LoadingScreen directly back to its idle state.
        private static void FinishObserverLoading()
        {
            var hud = HUDManager.Instance;
            if (!hud) return;
            if (hud.loadingText)
            {
                hud.loadingText.enabled = false;
                hud.loadingText.text = string.Empty;
            }
            if (hud.LoadingScreen)
            {
                hud.LoadingScreen.SetBool("IsLoading", false);
                hud.LoadingScreen.Rebind();
                hud.LoadingScreen.Update(0f);
            }
        }

        [HarmonyPostfix, HarmonyPatch(typeof(StartOfRound), "SceneManager_OnLoadComplete1")]
        private static void AfterSceneSync(StartOfRound __instance, string __1)
        {
            if (__instance.IsHost || __instance.shipIsLeaving ||
                __instance.currentLevel?.sceneName != __1 || !observers.ContainsKey(__instance.thisClientPlayerId)) return;
            FinishObserverLoading();
            Plugin.DebugLog("observer cleared late scene loading overlay");
        }

        private static void GenerateInterior(StartOfRound round)
        {
            var manager = RoundManager.Instance;
            manager.currentLevel = round.currentLevel;
            manager.GetOutsideAINodes(false);
            manager.InitializeRandomNumberGenerators();
            manager.mapPropsContainer = GameObject.FindGameObjectWithTag("MapPropsContainer");
            manager.startRoomSpecialBounds = GameObject.FindGameObjectWithTag("SpecialStartRoomBounds")?.GetComponent<Collider>();
            if (round.currentLevel.spawnEnemiesAndScrap)
            {
                manager.dungeonGenerator = UnityEngine.Object.FindFirstObjectByType<DunGen.RuntimeDungeon>();
                if (!manager.dungeonGenerator) throw new InvalidOperationException("Missing runtime dungeon");
                var generator = manager.dungeonGenerator.Generator;
                bool asyncGeneration = generator.GenerateAsynchronously;
                try
                {
                    generator.GenerateAsynchronously = false;
                    manager.GenerateNewFloor();
                }
                finally
                {
                    generator.GenerateAsynchronously = asyncGeneration;
                }
                manager.insideAINodes = GameObject.FindGameObjectsWithTag("AINode");
                manager.allCaveNodes = GameObject.FindGameObjectsWithTag("CaveNode");
            }
            manager.RefreshLightsList();
            manager.dungeonCompletedGenerating = true;
            manager.dungeonFinishedGeneratingForAllPlayers = true;
            manager.SetLevelObjectVariables();
        }

        private static readonly FieldInfo voiceVariable = AccessTools.Field(typeof(NfgoPlayer), "_playerId");

        // Refresh existing identities through NGO's normal read permissions. Do not
        // replay a disconnected owner's value into a newly assigned player slot.
        internal static void RefreshPublishedVoices(StartOfRound round)
        {
            if (!round || !round.IsHost || voiceVariable == null || !round.voiceChatModule) return;
            try { PublishObserverIdentities(round); }
            catch (Exception e) { Plugin.Log.LogWarning("Voice refresh skipped: " + e.Message); }
        }

        private static void PublishObserverIdentities(StartOfRound round)
        {
            foreach (var slot in observers.Keys)
            {
                var player = round.allPlayerScripts[slot];
                if (!player || !round.ClientPlayerList.TryGetValue(player.actualClientId, out var current) ||
                    current != slot) continue;
                var tracker = player.GetComponentInChildren<NfgoPlayer>(true);
                if (!tracker || !tracker.IsSpawned || tracker.OwnerClientId != player.actualClientId ||
                    !tracker.IsTracking || string.IsNullOrEmpty(tracker.PlayerId) ||
                    round.voiceChatModule.FindPlayer(tracker.PlayerId) == null) continue;
                if (voiceVariable.GetValue(tracker) is NetworkVariableBase id)
                {
                    id.SetDirty(true);
                    WorldSync.PublishVoice(round, slot, player.actualClientId, tracker.PlayerId);
                    Plugin.DebugLog($"refresh native voice identity slot={slot}");
                }
            }
        }

        // Only retain a server hint for an existing remote observer. Never write a
        // remote player's NetworkVariable or substitute for a valid native binding.
        private static readonly Dictionary<NfgoPlayer, (int Slot, ulong Owner, string Name)> voiceHints = new();
        private static readonly MethodInfo stopVoice = AccessTools.Method(typeof(NfgoPlayer), "StopTracking");
        private static NfgoPlayer retiring;
        private static string retiringName;

        // Dissonance indexes an unlinked tracker by PlayerId on PlayerLeft. Unlink
        // while the old identity is still available, before V81 clears its slot.
        private static void UnlinkVoice(StartOfRound round, int slot, ulong owner)
        {
            if (voiceHints.Count == 0 || !round.voiceChatModule || slot < 0 || slot >= round.allPlayerScripts.Length) return;
            var player = round.allPlayerScripts[slot];
            var tracker = player ? player.GetComponentInChildren<NfgoPlayer>(true) : null;
            if (!tracker || !voiceHints.TryGetValue(tracker, out var hint) || hint.Owner != owner || hint.Slot != slot ||
                !tracker.IsTracking || !ReferenceEquals(round.voiceChatModule.FindPlayer(hint.Name)?.Tracker, tracker)) return;
            try
            {
                retiring = tracker;
                retiringName = hint.Name;
                stopVoice?.Invoke(tracker, null);
                Plugin.DebugLog($"released observer voice slot={slot}");
            }
            catch (Exception e) { Plugin.Log.LogWarning("Observer voice unlink skipped: " + e.GetBaseException().Message); }
            finally { retiring = null; retiringName = null; }
        }

        // Local teardown can destroy every network object before OnPlayerDC.
        // Release only the remote identities we repaired for this connection.
        [HarmonyPrefix, HarmonyPatch(typeof(GameNetworkManager), "Disconnect")]
        private static void ReleaseLocalVoiceLinks()
        {
            var round = StartOfRound.Instance;
            if (!round || voiceHints.Count == 0 || round.IsHost) return;
            foreach (var hint in voiceHints.Values.ToArray())
                UnlinkVoice(round, hint.Slot, hint.Owner);
        }

        internal static void ReceiveVoice(int slot, ulong owner, string name)
        {
            var r = StartOfRound.Instance;
            if (!r || r.IsHost || !IsObserver(slot) || string.IsNullOrEmpty(name) ||
                !r.ClientPlayerList.TryGetValue(owner, out int current) || current != slot) return;
            var player = r.allPlayerScripts[slot];
            var tracker = player ? player.GetComponentInChildren<NfgoPlayer>(true) : null;
            if (!tracker || tracker.IsOwner || tracker.OwnerClientId != owner) return;
            voiceHints[tracker] = (slot, owner, name);
            Plugin.DebugLog($"received native voice hint slot={slot}");
            QueueVoiceCheck();
        }

        [HarmonyPostfix, HarmonyPatch(typeof(NfgoPlayer), nameof(NfgoPlayer.PlayerId), MethodType.Getter)]
        private static void ResolveVoiceHint(NfgoPlayer __instance, ref string __result)
        {
            if (ReferenceEquals(__instance, retiring)) { __result = retiringName; return; }
            if (voiceHints.Count == 0 || !voiceHints.TryGetValue(__instance, out var hint) || hint.Name == __result) return;
            var r = StartOfRound.Instance;
            if (!r || !r.voiceChatModule || !__instance.IsSpawned || __instance.OwnerClientId != hint.Owner ||
                !r.ClientPlayerList.TryGetValue(hint.Owner, out int current) || current != hint.Slot ||
                (!string.IsNullOrEmpty(__result) && r.voiceChatModule.FindPlayer(__result) != null) ||
                r.voiceChatModule.FindPlayer(hint.Name) == null) return;
            __result = hint.Name;
        }

        private static bool syncingVoice;
        private static float checkVoiceAt, checkVoiceUntil;
        private static readonly MethodInfo publishVoice = AccessTools.Method(typeof(NfgoPlayer), "SetNameServerRpc", new[] { typeof(string) });
        private static float nextPublish;
        private static int publishAttempts;
        private static bool repairLocal;
        private static bool hadObservers;

        // VoiceChatTrackingStart skips the owner's announcement if the roster already
        // marked it dead. Only the owner can re-announce its own Dissonance identity.
        private static void CheckLocalVoice(StartOfRound round, float now)
        {
            var local = round.localPlayerController;
            if (!repairLocal || !local || !local.IsOwner || !local.IsSpawned || now < nextPublish) return;
            var tracker = local.GetComponentInChildren<NfgoPlayer>(true);
            var name = round.voiceChatModule.LocalPlayerName;
            if (!tracker || !tracker.IsOwner || !tracker.IsSpawned || string.IsNullOrEmpty(name)) return;
            if (tracker.PlayerId == name || publishAttempts >= 2 || publishVoice == null)
            {
                repairLocal = false;
                return;
            }
            nextPublish = now + 2f;
            publishAttempts++;
            try
            {
                publishVoice.Invoke(tracker, new object[] { name });
                Plugin.DebugLog($"requested native observer voice identity slot={local.playerClientId} attempt={publishAttempts}");
            }
            catch (Exception error)
            {
                repairLocal = false;
                Plugin.Log.LogWarning("Native voice announcement unavailable: " + error.GetBaseException().Message);
            }
        }

        // V81 replicates PlayerId itself. Playback and the roster can arrive in either
        // order. Match the current owner against Dissonance before asking V81 to bind.
        private static void QueueVoiceCheck()
        {
            if (observers.Count == 0 && !repairLocal && !hadObservers) return;
            float now = Time.unscaledTime;
            if (checkVoiceUntil <= now) checkVoiceAt = now + 0.2f;
            checkVoiceUntil = now + 6f;
        }

        [HarmonyPostfix, HarmonyPatch(typeof(StartOfRound), "OnPlayerConnectedClientRpc")]
        private static void RosterChanged() => QueueVoiceCheck();

        private static void CheckVoice(StartOfRound round)
        {
            float now = Time.unscaledTime;
            if (now >= checkVoiceUntil)
            {
                if (observers.Count == 0) hadObservers = false;
                return;
            }
            if (now < checkVoiceAt || !round.voiceChatModule || round.allPlayerScripts == null) return;
            checkVoiceAt = now + 0.5f;
            CheckLocalVoice(round, now);
            foreach (var player in round.allPlayerScripts)
            {
                if (!player || player == round.localPlayerController ||
                    !(player.isPlayerControlled || player.isPlayerDead || IsObserver((int)player.playerClientId))) continue;
                var tracker = player.GetComponentInChildren<NfgoPlayer>(true);
                if (!tracker || !tracker.IsTracking || string.IsNullOrEmpty(tracker.PlayerId)) continue;
                var state = round.voiceChatModule.FindPlayer(tracker.PlayerId);
                if (!(state?.Playback is Dissonance.Audio.Playback.VoicePlayback playback) ||
                    !playback.AudioSource || !playback.AudioSource.gameObject.activeInHierarchy ||
                    player.currentVoiceChatAudioSource == playback.AudioSource) continue;
                Plugin.DebugLog($"voice playback ready slot={player.playerClientId}, refreshing native bindings");
                SyncObserverVoices(round);
                break;
            }
        }

        [HarmonyPostfix, HarmonyPriority(Priority.Last), HarmonyPatch(typeof(StartOfRound), "LateUpdate")]
        private static void RefreshPresence(StartOfRound __instance)
        {
            CheckVoice(__instance);
            bool needsBind = false;
            foreach (var observer in observers.Values)
                if (observer.Refresh(__instance, __instance.localPlayerController, true))
                    needsBind = true;
            if (needsBind) SyncObserverVoices(__instance);
        }

        [HarmonyPostfix, HarmonyPriority(Priority.Last)]
        [HarmonyPatch(typeof(StartOfRound), "UpdatePlayerVoiceEffects")]
        private static void AfterVoiceEffects(StartOfRound __instance) => RefreshVoice(__instance);

        [HarmonyPostfix, HarmonyPriority(Priority.Last)]
        [HarmonyPatch(typeof(StartOfRound), "RefreshPlayerVoicePlaybackObjects")]
        private static void RefreshVoice(StartOfRound __instance)
        {
            if (!__instance) return;
            foreach (var observer in observers.Values)
                observer.Refresh(__instance, __instance.localPlayerController, false);
        }

        [HarmonyPostfix, HarmonyPriority(Priority.Last)]
        [HarmonyPatch(typeof(PlayerVoiceIngameSettings), "OnEnable")]
        private static void OnVoicePlaybackEnabled()
        {
            QueueVoiceCheck();
            if (observers.Count == 0) return;
            var round = StartOfRound.Instance;
            if (!round) return;
            bool needsBind = false;
            foreach (var observer in observers.Values)
                if (observer.Refresh(round, round.localPlayerController, false))
                    needsBind = true;
            if (needsBind) SyncObserverVoices(round);
        }

        private static void SyncObserverVoices(StartOfRound round)
        {
            if (syncingVoice || !round || !round.voiceChatModule || round.allPlayerScripts == null) return;
            syncingVoice = true;
            try
            {
                Plugin.DebugLog("binding late observer voice playback objects");
                round.RefreshPlayerVoicePlaybackObjects();
                round.UpdatePlayerVoiceEffects();
            }
            catch (Exception error)
            {
                Plugin.Log.LogWarning($"observer voice refresh skipped: {error.Message}");
            }
            finally
            {
                syncingVoice = false;
            }
        }

        private static void BindVision(StartOfRound round)
        {
            var local = round.localPlayerController;
            if (!local || !IsObserver((int)local.playerClientId) ||
                !BepInEx.Bootstrap.Chainloader.PluginInfos.ContainsKey("Auuueser.EnhancedSpectator")) return;
            Plugin.DebugLog("Enhanced observer vision ready");
            UnityEngine.Rendering.RenderPipelineManager.beginCameraRendering += BeginVision;
            UnityEngine.Rendering.RenderPipelineManager.endCameraRendering += EndVision;
        }

        private static Light vision;
        private static bool loggedVision;
        // Keep Enhanced's own grading. Borrow only the vanilla lamp for this lens.
        private static void BeginVision(UnityEngine.Rendering.ScriptableRenderContext context, Camera camera)
        {
            var r = StartOfRound.Instance;
            if (vision || !r || camera != r.spectateCamera || camera != r.activeCamera ||
                r.overrideSpectateCamera || !WorldSync.Landed(r) || !IsObserver(r.thisClientPlayerId)) return;
            var local = r.localPlayerController;
            var target = local ? local.spectatedPlayerScript : null;
            if (!local || !local.isPlayerDead || !target || !target.isPlayerControlled || target.isPlayerDead ||
                !target.isInsideFactory || !target.nightVision) return;
            var lamp = target.nightVision;
            if (!lamp.isActiveAndEnabled || lamp.cullingMask != 0) return;
            if (!loggedVision)
            {
                Plugin.DebugLog($"restoring observer night mask slot={target.playerClientId}");
                loggedVision = true;
            }
            vision = lamp;
            lamp.cullingMask = ~0;
        }

        private static void EndVision(UnityEngine.Rendering.ScriptableRenderContext context, Camera camera)
        {
            if (camera && StartOfRound.Instance && camera != StartOfRound.Instance.spectateCamera) return;
            if (vision && vision.cullingMask == ~0) vision.cullingMask = 0;
            vision = null;
        }

        private static void ReleaseAll()
        {
            UnityEngine.Rendering.RenderPipelineManager.beginCameraRendering -= BeginVision;
            UnityEngine.Rendering.RenderPipelineManager.endCameraRendering -= EndVision;
            EndVision(default, null);
            loggedVision = false;
            foreach (var observer in observers.Values) observer.Release();
            observers.Clear();
        }

        [HarmonyPrefix, HarmonyPatch(typeof(StartOfRound), "OnPlayerDC")]
        private static void ReleaseSlot(StartOfRound __instance, int __0, ulong __1, out bool __state)
        {
            UnlinkVoice(__instance, __0, __1);
            __state = observers.Remove(__0, out var observer);
            observer?.Release();
        }

        [HarmonyPostfix, HarmonyPatch(typeof(StartOfRound), "OnPlayerDC")]
        private static void RemoveObserver(StartOfRound __instance, int __0, ulong __1, bool __state)
        {
            foreach (var key in voiceHints.Where(p => p.Value.Owner == __1 || p.Value.Slot == __0).Select(p => p.Key).ToArray())
                voiceHints.Remove(key);
            WorldSync.ForgetClient(__1);
            pending.Remove(__1);
            if (__state) __instance.allPlayerScripts[__0].disconnectedMidGame = false;
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(HUDManager), "FillEndGameStats")]
        [HarmonyPatch(typeof(StartOfRound), "WritePlayerNotes")]
        private static void HideObservers()
        {
            var players = StartOfRound.Instance?.allPlayerScripts;
            if (players == null) return;
            foreach (int slot in observers.Keys)
                if (slot >= 0 && slot < players.Length && players[slot])
                    players[slot].isPlayerDead = false;
        }

        [HarmonyPostfix, HarmonyPriority(Priority.Last), HarmonyPatch(typeof(HUDManager), "FillEndGameStats")]
        private static void CompactEndGameStats(HUDManager __instance)
        {
            if (observers.Count == 0 || !__instance || __instance.statsUIElements == null) return;
            // Respect custom results mods (e.g. AdvancedSpectator) that suppress the vanilla stats
            // canvas and still read statsUIElements.playerNotesText by original player slot index.
            if (__instance.endgameStatsAnimator &&
                __instance.endgameStatsAnimator.TryGetComponent<CanvasGroup>(out var cg) &&
                cg.alpha <= 0.01f)
                return;

            var ui = __instance.statsUIElements;
            var names = ui.playerNamesText;
            var states = ui.playerStates;
            var notes = ui.playerNotesText;
            if (names == null || states == null || notes == null) return;
            int count = Math.Min(names.Length, Math.Min(states.Length, notes.Length));
            int write = 0;
            for (int read = 0; read < count; read++)
            {
                bool populated = (names[read] && !string.IsNullOrEmpty(names[read].text))
                    || (states[read] && states[read].enabled);
                if (!populated) continue;
                if (write != read)
                {
                    if (names[write] && names[read]) names[write].text = names[read].text;
                    if (states[write] && states[read])
                    {
                        states[write].enabled = states[read].enabled;
                        states[write].sprite = states[read].sprite;
                    }
                    if (notes[write] && notes[read]) notes[write].text = notes[read].text;
                }
                write++;
            }
            for (int i = write; i < count; i++)
            {
                if (names[i]) names[i].text = string.Empty;
                if (states[i]) states[i].enabled = false;
                if (notes[i]) notes[i].text = string.Empty;
            }
        }

        [HarmonyFinalizer]
        [HarmonyPatch(typeof(HUDManager), "FillEndGameStats")]
        [HarmonyPatch(typeof(StartOfRound), "WritePlayerNotes")]
        private static void RestoreObservers()
        {
            var players = StartOfRound.Instance?.allPlayerScripts;
            if (players == null) return;
            foreach (int slot in observers.Keys)
                if (slot >= 0 && slot < players.Length && players[slot])
                    players[slot].isPlayerDead = true;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(StartOfRound), "ReviveDeadPlayers")]
        private static void RejoinCrew(StartOfRound __instance, out bool __state)
        {
            WorldSync.ClearRound();
            __state = observers.ContainsKey(__instance.thisClientPlayerId);
            if (__instance.IsHost) RefreshPublishedVoices(__instance);
            ReleaseAll();
        }

        [HarmonyPostfix, HarmonyPatch(typeof(StartOfRound), "ReviveDeadPlayers")]
        private static void RestoreHud(bool __state)
        {
            if (__state)
            {
                if (HUDManager.Instance) HUDManager.Instance.HideHUD(false);
                repairLocal = true;
                publishAttempts = 0;
                nextPublish = Time.unscaledTime + 0.5f;
            }
            QueueVoiceCheck();
        }

        [HarmonyPrefix, HarmonyPatch(typeof(StartOfRound), "OnDestroy")]
        private static void Reset()
        {
            RestoreOrbitLight(shadowScene);
            checkVoiceAt = checkVoiceUntil = nextPublish = 0;
            repairLocal = false;
            hadObservers = false;
            voiceHints.Clear();
            WorldSync.Reset();
            MixedLobby.Reset();
            ReleaseAll();
            pending.Clear();
        }
    }

    [HarmonyPatch]
    internal static class Settlement
    {
        private static MethodBase TargetMethod() => AccessTools.EnumeratorMoveNext(AccessTools.Method(typeof(StartOfRound), "EndOfGame"));

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var living = AccessTools.Field(typeof(StartOfRound), nameof(StartOfRound.livingPlayers));
            int index = code.FindIndex(instruction => instruction.LoadsField(living));
            if (index < 0 || code[index + 1].opcode != OpCodes.Sub) throw new InvalidOperationException("Unexpected V81 penalty calculation");
            code.Insert(index + 2, new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(Settlement), nameof(CrewDeaths))));
            return code;
        }

        private static int CrewDeaths(int missing)
        {
            int observers = Spectators.Count;
            int deaths = LobbyStatus.CrewDeaths(missing, observers);
            if (Settings.DebugEnabled)
                Plugin.DebugLog($"settlement missing={missing}, observers={observers}, crewDeaths={deaths}");
            return deaths;
        }
    }
}
