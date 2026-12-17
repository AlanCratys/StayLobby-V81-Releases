using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using GameNetcodeStuff;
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
            if (transition == DynamicTransition.None)
            {
                if (!reserved && !LobbyPatches.InRound(__instance)) return true;
                if (reserved && LobbyPatches.CanSpectate(__instance, __0))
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
                Plugin.DebugLog($"rejected arrival client={__0}, transition={transition}, reserved={reserved}, connectedPlayers={before}->{manager.connectedPlayers}, roster={__instance.ClientPlayerList.Count}");
            }
            NetworkManager.Singleton?.DisconnectClient(__0, LobbyPatches.ArrivalRejectionReason(__instance));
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
            out Slot[] __state)
        {
            __state = LobbyStatus.Unpack(ref __2, out float time, out bool mixed);
            if (__state != null)
            {
                if (__0 == NetworkManager.Singleton.LocalClientId)
                {
                    MixedLobby.SilenceLocalObserver = mixed;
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
        private static void ApplyRoster(StartOfRound __instance, Slot[] __state)
        {
            if (__state == null) return;
            ReleaseAll();
            __instance.livingPlayers = __state.Count(slot => slot == Slot.Alive);
            for (int index = 0; index < __state.Length; index++)
            {
                var player = __instance.allPlayerScripts[index];
                var slot = __state[index];
                player.isPlayerControlled = slot == Slot.Alive;
                player.isPlayerDead = slot == Slot.Observer || slot == Slot.Dead;
                if (slot == Slot.Observer) observers.Add(index, new ObserverPresence(player));
                if (slot == Slot.Dead) player.DisablePlayerModel(player.gameObject, false, false);
            }
            RefreshPresence(__instance);
            Plugin.DebugLog($"observers={Count}, living={__instance.livingPlayers}");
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
                manager.dungeonGenerator = UnityEngine.Object.FindObjectOfType<DunGen.RuntimeDungeon>();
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

        private static bool syncingVoice;

        [HarmonyPostfix, HarmonyPriority(Priority.Last), HarmonyPatch(typeof(StartOfRound), "LateUpdate")]
        private static void RefreshPresence(StartOfRound __instance)
        {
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
            if (syncingVoice || !round) return;
            syncingVoice = true;
            try
            {
                Plugin.DebugLog("binding late observer voice playback objects");
                round.RefreshPlayerVoicePlaybackObjects();
                round.UpdatePlayerVoiceEffects();
            }
            finally
            {
                syncingVoice = false;
            }
        }

        private static void ReleaseAll()
        {
            foreach (var observer in observers.Values) observer.Release();
            observers.Clear();
        }

        [HarmonyPrefix, HarmonyPatch(typeof(StartOfRound), "OnPlayerDC")]
        private static void ReleaseSlot(int __0, out bool __state)
        {
            __state = observers.Remove(__0, out var observer);
            observer?.Release();
        }

        [HarmonyPostfix, HarmonyPatch(typeof(StartOfRound), "OnPlayerDC")]
        private static void RemoveObserver(StartOfRound __instance, int __0, ulong __1, bool __state)
        {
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
            __state = observers.ContainsKey(__instance.thisClientPlayerId);
            ReleaseAll();
        }

        [HarmonyPostfix, HarmonyPatch(typeof(StartOfRound), "ReviveDeadPlayers")]
        private static void RestoreHud(bool __state)
        {
            if (__state && HUDManager.Instance) HUDManager.Instance.HideHUD(false);
        }

        [HarmonyPrefix, HarmonyPatch(typeof(StartOfRound), "OnDestroy")]
        private static void Reset()
        {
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
