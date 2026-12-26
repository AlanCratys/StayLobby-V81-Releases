using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx;
using HarmonyLib;
using Steamworks;
using Steamworks.Data;
using Unity.Netcode;

namespace StayLobby
{
    [BepInPlugin(Id, "StayLobby V81", "1.2.1")]
    [BepInIncompatibility("StayLobby")]
    [BepInDependency(LobbyControlAdapter.Id, BepInDependency.DependencyFlags.SoftDependency)]
    public sealed class Plugin : BaseUnityPlugin
    {
        private const string Id = "ALAN_TEAM.StayLobby";
        internal static BepInEx.Logging.ManualLogSource Log { get; private set; }

        internal static void DebugLog(string message)
        {
            // BepInEx filters out Debug by default. Keep diagnostics local to this plugin.
            if (Settings.DebugEnabled) Log.LogInfo("[Debug] " + message);
        }

        // On a multi-scene join the ship's networked charger can spawn after Start.
        // GI 1.5.5 dereferences it before DawnLib and vanilla can run their prefixes.
        private void Start()
        {
            if (!BepInEx.Bootstrap.Chainloader.PluginInfos.TryGetValue("ShaosilGaming.GeneralImprovements", out var gi)
                || gi.Metadata.Version.ToString() != "1.5.5" || !gi.Instance) return;
            try
            {
                var type = gi.Instance.GetType().Assembly.GetType("GeneralImprovements.Patches.StartOfRoundPatch");
                var start = type?.GetMethod("Start", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic,
                    null, new[] { typeof(StartOfRound) }, null);
                if (start != null)
                    new Harmony(Id + ".charger").Patch(start, transpiler: new HarmonyMethod(typeof(Plugin), nameof(GuardCharger)));
            }
            catch (Exception e) { Logger.LogWarning($"Optional charger compatibility unavailable: {e}"); }
        }

        private static IEnumerable<CodeInstruction> GuardCharger(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
        {
            var code = instructions.ToList();
            int find = code.FindIndex(i => i.opcode == OpCodes.Call && i.operand is MethodInfo m &&
                m.Name == "FindObjectOfType" && m.ReturnType == typeof(ItemCharger) && m.GetParameters().Length == 0);
            int end = code.FindIndex(i => i.opcode == OpCodes.Call && i.operand is MethodInfo m &&
                m.Name == "MakeChargeStationPlaceable" && m.DeclaringType?.FullName == "GeneralImprovements.Utilities.ObjectHelper");
            if (find < 0 || end <= find || end + 1 >= code.Count || code[find + 1].opcode != OpCodes.Callvirt)
                return code;
            var present = generator.DefineLabel();
            var after = generator.DefineLabel();
            // Harmony references Mono mscorlib.Label while this project targets netstandard.
            var labels = AccessTools.Field(typeof(CodeInstruction), "labels");
            ((IList)labels.GetValue(code[find + 1])).Add(present);
            ((IList)labels.GetValue(code[end + 1])).Add(after);
            code.InsertRange(find + 1, new[] {
                new CodeInstruction(OpCodes.Dup), new CodeInstruction(OpCodes.Brtrue, present),
                new CodeInstruction(OpCodes.Pop), new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(Plugin), nameof(MissingCharger))),
                new CodeInstruction(OpCodes.Br, after)
            });
            return code;
        }

        private static void MissingCharger() => DebugLog("GI 1.5.5 charger absent at Start, skipped charger setup");

        private void Awake()
        {
            Log = Logger;
            Settings.Bind(Config);
            if (BepInEx.Bootstrap.Chainloader.PluginInfos.ContainsKey("twig.latecompany"))
                Logger.LogWarning("检测到 LateCompany (twig.latecompany) 与 StayLobby 存在连接审批与大厅控制冲突，建议移除 LateCompany 以避免入房异常。");
            DebugLog($"lateJoin={Settings.EnableLateJoin.Value}, debug={Settings.DebugEnabled}, manualDebug={Settings.EnableDebugLogging.Value}, allowMixed={Settings.AllowMixedLobby.Value}, hideExtraSuits={Settings.HideExtraSuitsForUnverifiedClients.Value}, " +
                $"notifications={Settings.ShowJoinNotifications.Value}, status={Settings.ShowLobbyStatus.Value}, details={Settings.ShowJoinDetails.Value}, " +
                $"queue={Settings.EnableQueue.Value}, waitForSync={Settings.WaitForSync.Value}, invites={Settings.EnableInvites.Value}, joinTimeout={Settings.ClampedJoinTimeout}s, shipSaveCap={Settings.ClampedShipItemSaveLimit}");
            var harmony = new Harmony(Id);
            try
            {
                harmony.PatchAll(typeof(NetworkHardening));
                harmony.PatchAll(typeof(LobbyPatches));
                harmony.PatchAll(typeof(ApprovalTimeout));
                harmony.PatchAll(typeof(Spectators));
                // An incompatible voice overhaul must not disable the join queue and world sync.
                try { harmony.PatchAll(typeof(VoicePool)); }
                catch (Exception e) { Logger.LogWarning($"Voice pool compatibility patch unavailable: {e}"); }
                UnityEngine.SceneManagement.SceneManager.sceneLoaded += Spectators.MoonSceneLoaded;
                harmony.PatchAll(typeof(WorldSync));
                harmony.PatchAll(typeof(SceneReadiness));
                // V81 PlayAmbienceClipClientRpc. Skip a transient clip before NGO
                // enters the RPC execution stage, never interrupt a state update.
                var ambience = AccessTools.DeclaredMethod(typeof(SoundManager), "__rpc_handler_580761520");
                if (ambience != null)
                    harmony.Patch(ambience, prefix: new HarmonyMethod(typeof(SceneReadiness), nameof(SceneReadiness.AmbienceReady)));
                harmony.PatchAll(typeof(MixedLobby));
                harmony.PatchAll(typeof(Settlement));
                if (BepInEx.Bootstrap.Chainloader.PluginInfos.ContainsKey(LobbyControlAdapter.Id))
                {
                    LobbyControlAdapter.Install(harmony);
                    Logger.LogInfo("StayLobby LobbyControl queue patch ready");
                }
                else
                {
                    harmony.PatchAll(typeof(StandaloneLobby));
                    StandaloneLobby.InstallCheckpoints(harmony);
                    StandaloneNetworkHardening.Install(harmony);
                    Logger.LogInfo("StayLobby standalone join queue ready");
                }
                Logger.LogInfo("StayLobby 1.2.1 spectator patches ready");
            }
            catch (Exception exception)
            {
                enabled = false;
                harmony.UnpatchSelf();
                Logger.LogError($"StayLobby disabled: {exception}");
            }
        }
    }

    // NGO can spawn the loaded moon before the local player and its camera exist.
    [HarmonyPatch]
    internal static class SceneReadiness
    {
        private static bool RemoteClient => NetworkManager.Singleton && NetworkManager.Singleton.IsClient
            && !NetworkManager.Singleton.IsServer;

        [HarmonyPrefix, HarmonyPatch(typeof(TerminalAccessibleObject), "Update")]
        [HarmonyPatch(typeof(TimeOfDay), "SetInsideLightingDimness")]
        [HarmonyPatch(typeof(EnemyAI), "DisableAnimatorWhenNotVisible")]
        private static bool HasPlayer() => !RemoteClient ||
            (GameNetworkManager.Instance && GameNetworkManager.Instance.localPlayerController);

        [HarmonyPrefix, HarmonyPatch(typeof(DocileLocustBeesAI), "Update")]
        private static bool HasCamera() => !RemoteClient ||
            (StartOfRound.Instance && StartOfRound.Instance.activeCamera);

        [HarmonyPrefix, HarmonyPatch(typeof(FoliageDetailDistance), "Start")]
        private static bool DeferFoliage(FoliageDetailDistance __instance)
        {
            if (!RemoteClient || (StartOfRound.Instance && StartOfRound.Instance.localPlayerController)) return true;
            __instance.StartCoroutine(InitializeFoliage(__instance));
            return false;
        }

        private static IEnumerator InitializeFoliage(FoliageDetailDistance foliage)
        {
            while (foliage && RemoteClient)
            {
                if (StartOfRound.Instance && StartOfRound.Instance.localPlayerController)
                {
                    AccessTools.Method(typeof(FoliageDetailDistance), "Start").Invoke(foliage, null);
                    yield break;
                }
                yield return null;
            }
        }

        internal static bool AmbienceReady(NetworkBehaviour __0) =>
            !RemoteClient || !(__0 is SoundManager sound) || sound.currentLevelAmbience;

        // Use the same lookup as EnemyAI.Start if the initial swimming RPC arrives first.
        [HarmonyPrefix, HarmonyPatch(typeof(EnemyAI), "SyncAgentMaskSwimmingRpc")]
        private static void BindAgent(EnemyAI __instance)
        {
            if (RemoteClient && !__instance.agent)
                __instance.agent = __instance.GetComponentInChildren<UnityEngine.AI.NavMeshAgent>();
        }
    }

    [HarmonyPatch]
    internal static class LobbyPatches
    {
        private static StartOfRound trackedRound;
        private static SteamId trackedLobby;
        private static LobbyPhase phase;
        private static string originalName;
        private static string markedName;
        private static bool lobbyCompatShieldedVanilla;
        internal const string ProtocolKey = "ALAN_StayLobby";
        internal const string Protocol = LobbyStatus.Protocol;
        private const string CapabilityKey = "ALAN_SL_C1";
        private const string CapabilityV2Key = "ALAN_SL_C2";
        private static readonly HashSet<ulong> suitPeers = new();
        private static readonly HashSet<ulong> voicePeers = new();
        internal static bool CanReadVoice(ulong id) => voicePeers.Contains(id);
        internal static bool CanReadSuits(ulong id) => id == NetworkManager.ServerClientId || suitPeers.Contains(id);
        internal static byte[] LocalCapabilities(bool hostSupportsNormalized = true) =>
            LobbyStatus.CapabilityMarker(LobbyStatus.SelectSuitManifestForHost(
                hostSupportsNormalized, MixedLobby.SuitManifest(), MixedLobby.LegacySuitManifest()));
        private const string MixedKey = "ALAN_SL_Mixed";
        private const string OccupancyKey = "ALAN_SL_Occupied";
        private static int publishedCount;
        private static readonly HashSet<ulong> compatible = new HashSet<ulong>();
        private static readonly HashSet<ulong> mixedCapable = new();

        [HarmonyPostfix, HarmonyPatch(typeof(GameNetworkManager), "SteamMatchmaking_OnLobbyCreated")]
        private static void Advertise(Result __0, Lobby __1)
        {
            if (__0 != Result.OK) return;
            compatible.Clear();
            mixedCapable.Clear();
            suitPeers.Clear();
            voicePeers.Clear();
            lobbyCompatShieldedVanilla = false;
            __1.SetData(ProtocolKey, Protocol);
            __1.SetData(MixedKey, "1");
            __1.SetData(CapabilityKey, "1");
            __1.SetData(CapabilityV2Key, "1");
        }

        [HarmonyPostfix, HarmonyPriority(Priority.Last)]
        [HarmonyPatch(typeof(GameNetworkManager), "SetConnectionDataBeforeConnecting")]
        private static void IdentifyClient(GameNetworkManager __instance)
        {
            if (__instance.disableSteam || __instance.currentLobby?.GetData(ProtocolKey) != Protocol) return;
            var config = NetworkManager.Singleton.NetworkConfig;
            var lobby = __instance.currentLobby.Value;
            bool supportsC2 = lobby.GetData(CapabilityV2Key) == "1";
            var marker = (supportsC2 || lobby.GetData(CapabilityKey) == "1") ? LocalCapabilities(supportsC2) :
                lobby.GetData(MixedKey) == "1" ? LobbyStatus.MixedMarker : LobbyStatus.Marker;
            config.ConnectionData = config.ConnectionData.Concat(marker).ToArray();
        }

        [HarmonyPrefix, HarmonyPriority(Priority.First)]
        [HarmonyPatch(typeof(GameNetworkManager), "ConnectionApproval")]
        private static void ReadProtocol(ref NetworkManager.ConnectionApprovalRequest __0)
        {
            bool mixed = LobbyStatus.TakeCapabilities(ref __0.Payload, out ulong suits);
            if (mixed) voicePeers.Add(__0.ClientNetworkId);
            else voicePeers.Remove(__0.ClientNetworkId);
            bool matched = mixed || LobbyStatus.TakeMarker(ref __0.Payload, out mixed);
            suitPeers.Remove(__0.ClientNetworkId);
            if (LobbyStatus.SuitManifestMatches(suits, MixedLobby.SuitManifest(), MixedLobby.LegacySuitManifest()))
                suitPeers.Add(__0.ClientNetworkId);
            Plugin.DebugLog($"suit manifest client={__0.ClientNetworkId} compatible={CanReadSuits(__0.ClientNetworkId)}");
            Plugin.DebugLog($"request client={__0.ClientNetworkId}, phase={phase}, compatible={matched}, mixedCapable={mixed}");
            if (mixed) mixedCapable.Add(__0.ClientNetworkId);
            else mixedCapable.Remove(__0.ClientNetworkId);
            if (matched) compatible.Add(__0.ClientNetworkId);
            else compatible.Remove(__0.ClientNetworkId);
            if (Settings.HideExtraSuitsForUnverifiedClients.Value
                && !CanReadSuits(__0.ClientNetworkId) && __0.ClientNetworkId != NetworkManager.ServerClientId)
            {
                try { MixedLobby.ProtectSuitRack(); }
                catch (Exception e) { Plugin.Log.LogWarning($"suit visibility unavailable: {e.Message}"); }
            }
        }

        internal static void ClearClient(ulong id)
        {
            compatible.Remove(id);
            suitPeers.Remove(id);
            voicePeers.Remove(id);
            mixedCapable.Remove(id);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(StartOfRound), "Start")]
        private static void TrackHostRound(StartOfRound __instance)
        {
            var manager = GameNetworkManager.Instance;
            if (!__instance || !__instance.IsHost || manager == null || manager.disableSteam || !manager.currentLobby.HasValue)
                return;
            var lobby = manager.currentLobby.Value;
            trackedRound = __instance;
            trackedLobby = lobby.Id;
            phase = LobbyPhase.Orbit;
            originalName = lobby.GetData("name");
            markedName = null;
            publishedCount = 0;
            lobbyCompatShieldedVanilla = LobbyStatus.IsLobbyCompatVanillaShielded(
                lobby.GetData("modded"), lobby.GetData("_joinable"), lobby.GetData("joinable"));
            if (lobbyCompatShieldedVanilla)
                Plugin.DebugLog("LobbyCompatibility vanilla joinable shield detected; syncing _joinable while preserving joinable=false");
            PublishOccupancy(__instance, lobby, true);
        }

        // Preserve LobbyCompatibility's vanilla-client shield (joinable=false, _joinable=true/false)
        // whenever StayLobby, LobbyControl or vanilla toggles SetLobbyJoinable on our tracked lobby.
        [HarmonyPostfix, HarmonyPriority(Priority.Last)]
        [HarmonyPatch(typeof(GameNetworkManager), nameof(GameNetworkManager.SetLobbyJoinable))]
        private static void SyncLobbyCompatibilityJoinable(GameNetworkManager __instance, bool joinable)
        {
            if (!IsTracked(StartOfRound.Instance, __instance)) return;
            var lobby = __instance.currentLobby.Value;
            if (!lobbyCompatShieldedVanilla && !LobbyStatus.HasLobbyCompatJoinableKey(lobby.GetData("modded"), lobby.GetData("_joinable")))
                return;
            lobby.SetData("_joinable", joinable ? "true" : "false");
            if (joinable && lobbyCompatShieldedVanilla)
                lobby.SetData("joinable", "false");
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(StartOfRound), "OnDestroy")]
        [HarmonyPatch(typeof(GameNetworkManager), "SetInstanceValuesBackToDefault")]
        private static void Reset()
        {
            trackedRound = null;
            trackedLobby = default;
            phase = LobbyPhase.Orbit;
            originalName = null;
            markedName = null;
            publishedCount = 0;
            lobbyCompatShieldedVanilla = false;
            compatible.Clear();
            mixedCapable.Clear();
            suitPeers.Clear();
            voicePeers.Clear();
        }

        internal static DynamicTransition GetTransition(StartOfRound round)
        {
            if (round == null) return DynamicTransition.None;
            return LobbyStatus.ActiveTransition(phase, round.inShipPhase, round.shipHasLanded,
                round.shipIsLeaving, round.shipLeftAutomatically, round.beganLoadingNewLevel,
                round.newGameIsLoading, round.travellingToNewLevel,
                round.firingPlayersCutsceneRunning, round.suckingPlayersOutOfShip);
        }

        internal static bool IsTransitioning(StartOfRound round) =>
            IsTracked(round, GameNetworkManager.Instance) && GetTransition(round) != DynamicTransition.None;

        internal static string ArrivalRejectionReason(StartOfRound round, string moonBlockReason = null)
        {
            var transition = GetTransition(round);
            if (transition != DynamicTransition.None)
                return LobbyStatus.DescribeTransition(transition);
            if (!string.IsNullOrEmpty(moonBlockReason))
            {
                string moon = round && round.currentLevel && !string.IsNullOrWhiteSpace(round.currentLevel.PlanetName)
                    ? round.currentLevel.PlanetName : "未知";
                return LobbyStatus.DescribeUnsupportedMoon(moon, moonBlockReason, Settings.ShowJoinDetails.Value);
            }
            return "房间状态已变化，请返回轨道后重试。";
        }

        internal static bool CanReadRoster(ulong id) => id == NetworkManager.ServerClientId || compatible.Contains(id);
        internal static bool HasVanilla(StartOfRound round) => round.ClientPlayerList.Keys.Any(id => !CanReadRoster(id));

        internal static bool InRound(StartOfRound round) => LobbyStatus.InRound(phase) && IsTracked(round, GameNetworkManager.Instance);

        internal static bool CanInvite => Settings.EnableInvites.Value && (phase == LobbyPhase.Orbit || phase == LobbyPhase.Landed)
            && IsTracked(StartOfRound.Instance, GameNetworkManager.Instance)
            && GetTransition(StartOfRound.Instance) == DynamicTransition.None;

        internal static bool CanSpectate(StartOfRound round, ulong client) =>
            CanSpectate(round, client, out _);

        internal static bool CanSpectate(StartOfRound round, ulong client, out string moonBlockReason)
        {
            moonBlockReason = null;
            bool baseAllowed = IsTracked(round, GameNetworkManager.Instance) && LobbyStatus.CanSpectate(phase, round.shipHasLanded,
                round.shipIsLeaving, round.shipLeftAutomatically,
                round.beganLoadingNewLevel || round.newGameIsLoading || round.travellingToNewLevel
                    || round.firingPlayersCutsceneRunning || round.suckingPlayersOutOfShip,
                round.allPlayersDead, round.livingPlayers,
                LobbyStatus.SupportsJoin(Settings.EnableLateJoin.Value, compatible.Contains(client), HasVanilla(round),
                    Settings.AllowMixedLobby.Value, mixedCapable.Contains(client)));
            if (!baseAllowed) return false;
            return MoonCompatibility.CanLateJoinCurrentMoon(round, out moonBlockReason);
        }

        [HarmonyPrefix]
        [HarmonyPriority(Priority.Last)]
        [HarmonyAfter(LobbyControlAdapter.Id)]
        [HarmonyPatch(typeof(StartOfRound), nameof(StartOfRound.StartGame))]
        private static void BeforeStartGame(StartOfRound __instance, bool __runOriginal)
        {
            if (!__runOriginal || !__instance.IsHost || !__instance.inShipPhase)
                return;

            var manager = GameNetworkManager.Instance;
            if (manager == null || manager.disableSteam || !manager.currentLobby.HasValue)
                return;

            if (phase == LobbyPhase.Landing && IsTracked(__instance, manager))
                return;

            var lobby = manager.currentLobby.Value;
            trackedRound = __instance;
            trackedLobby = lobby.Id;
            phase = LobbyPhase.Landing;
            Plugin.DebugLog($"phase={phase}, living={__instance.livingPlayers}");
            originalName = lobby.GetData("name");
            markedName = null;
            manager.SetLobbyJoinable(false);
            StandaloneLobby.CancelWaiting(LobbyStatus.DescribeTransition(DynamicTransition.Landing));
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(GameNetworkManager), nameof(GameNetworkManager.LeaveLobbyAtGameStart))]
        private static bool LeaveAtGameStart(GameNetworkManager __instance)
        {
            if (phase == LobbyPhase.Landing && IsTracked(StartOfRound.Instance, __instance)) return false;
            // V81 also calls this from the client's openingDoorsSequence. Leaving here
            // removes a still-connected crew member from Steam's native MemberCount.
            var net = NetworkManager.Singleton;
            if (__instance.disableSteam || !__instance.currentLobby.HasValue || !net) return true;
            return !LobbyStatus.KeepClientMembership(net.IsConnectedClient, net.IsServer,
                __instance.currentLobby.Value.GetData(ProtocolKey));
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(StartOfRound), "OnShipLandedMiscEvents")]
        private static void AfterLanding(StartOfRound __instance)
        {
            var manager = GameNetworkManager.Instance;
            if (phase != LobbyPhase.Landing || !IsTracked(__instance, manager))
                return;

            if (__instance.shipIsLeaving || __instance.shipLeftAutomatically || __instance.allPlayersDead)
            {
                EnterReturning(__instance);
                return;
            }

            phase = LobbyPhase.Landed;
            Plugin.DebugLog($"phase={phase}, living={__instance.livingPlayers}");
            if (Settings.ShowLobbyStatus.Value) SetNamePrefix(manager.currentLobby.Value, "[已降落] ");
            PublishOccupancy(__instance, manager.currentLobby.Value, true);
            manager.SetLobbyJoinable(true);
        }

        private static void EnterReturning(StartOfRound round)
        {
            var manager = GameNetworkManager.Instance;
            if (!IsTracked(round, manager))
                return;

            manager.SetLobbyJoinable(false);
            string reason = LobbyStatus.DescribeTransition(DynamicTransition.Returning);
            if (phase == LobbyPhase.Returning)
            {
                StandaloneLobby.CancelWaiting(reason);
                return;
            }

            phase = LobbyPhase.Returning;
            Plugin.DebugLog($"phase={phase}, living={round.livingPlayers}");
            if (Settings.ShowLobbyStatus.Value) SetNamePrefix(manager.currentLobby.Value, "[结算中] ");
            PublishOccupancy(round, manager.currentLobby.Value, true);
            StandaloneLobby.CancelWaiting(reason);
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(StartOfRound), "EndGameServerRpc")]
        private static void OnEndGameRequested(StartOfRound __instance)
        {
            if (__instance.IsHost && !__instance.shipHasLanded)
                EnterReturning(__instance);
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(StartOfRound), "ShipLeaveAutomatically")]
        private static void OnShipLeaveAutomatically(StartOfRound __instance)
        {
            if (__instance.IsHost && __instance.shipLeftAutomatically)
                EnterReturning(__instance);
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(StartOfRound), "ShipLeave")]
        private static void OnShipLeave(StartOfRound __instance)
        {
            if (__instance.IsHost)
                EnterReturning(__instance);
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(StartOfRound), "SetShipReadyToLand")]
        private static void BeforeReturnToOrbit(StartOfRound __instance)
        {
            var manager = GameNetworkManager.Instance;
            if (InRound(__instance) && LobbyControlAdapter.OwnsApproval())
                manager.SetLobbyJoinable(false);
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(StartOfRound), "SetShipReadyToLand")]
        private static void OnReturnToOrbit(StartOfRound __instance)
        {
            var manager = GameNetworkManager.Instance;
            if (!InRound(__instance))
                return;

            phase = LobbyPhase.Orbit;
            Plugin.DebugLog($"phase={phase}, living={__instance.livingPlayers}");
            if (Settings.DebugEnabled)
                Plugin.DebugLog($"orbit roster connected={__instance.connectedPlayersAmount + 1}, living={__instance.livingPlayers}, observers={Spectators.Count}");
            MixedLobby.PublishCrew(__instance);
            var lobby = manager.currentLobby.Value;
            if (markedName != null && lobby.GetData("name") == markedName)
                lobby.SetData("name", originalName);
            markedName = null;
            PublishOccupancy(__instance, lobby, true);
            if (!LobbyControlAdapter.OwnsApproval() && !__instance.firingPlayersCutsceneRunning && !__instance.suckingPlayersOutOfShip)
                manager.SetLobbyJoinable(true);
        }

        [HarmonyTranspiler]
        [HarmonyAfter(LobbyControlAdapter.Id)]
        [HarmonyPatch(typeof(GameNetworkManager), "ConnectionApproval")]
        private static IEnumerable<CodeInstruction> UseRoundJoinState(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var started = AccessTools.Field(typeof(GameNetworkManager), nameof(GameNetworkManager.gameHasStarted));
            var reads = code.Where(instruction => instruction.LoadsField(started)).ToList();
            if (reads.Count == 0 && LobbyControlAdapter.OwnsApproval())
                return code;
            if (reads.Count != 1)
                throw new InvalidOperationException("Expected one V81 round check in ConnectionApproval.");

            // Change only the round gate. All other vanilla approval checks still run.
            reads[0].opcode = OpCodes.Call;
            reads[0].operand = AccessTools.Method(typeof(LobbyPatches), nameof(JoinBlockedByRound));
            return code;
        }

        private static bool JoinBlockedByRound(GameNetworkManager manager)
        {
            var round = StartOfRound.Instance;
            return IsTracked(round, manager) ? GetTransition(round) != DynamicTransition.None : manager.gameHasStarted;
        }

        [HarmonyPostfix]
        [HarmonyPriority(Priority.Last)]
        [HarmonyAfter(LobbyControlAdapter.Id)]
        [HarmonyPatch(typeof(GameNetworkManager), "ConnectionApproval")]
        private static void ShowRoomStatus(GameNetworkManager __instance,
            NetworkManager.ConnectionApprovalRequest __0, NetworkManager.ConnectionApprovalResponse __1)
        {
            var round = StartOfRound.Instance;
            if (!IsTracked(round, __instance)
                || NetworkManager.Singleton == null || __0.ClientNetworkId == NetworkManager.Singleton.LocalClientId)
                return;

            var transition = GetTransition(round);
            if (!InRound(round) && transition == DynamicTransition.None)
                return;

            if (Settings.DebugEnabled)
                Plugin.DebugLog($"approval client={__0.ClientNetworkId}, phase={phase}, transition={transition}, connected={round.connectedPlayersAmount + 1}, " +
                    $"living={round.livingPlayers}, observers={Spectators.Count}, hasVanilla={HasVanilla(round)}, mixedCapable={mixedCapable.Contains(__0.ClientNetworkId)}");

            if (!__1.Approved && !LobbyStatus.CanReplaceDenial(__1.Reason, transition))
            {
                Plugin.DebugLog($"preserved external denial client={__0.ClientNetworkId}");
                return;
            }

            if (transition != DynamicTransition.None)
            {
                Plugin.DebugLog($"denied during transition client={__0.ClientNetworkId}, phase={phase}, transition={transition}");
                __1.Approved = false;
                __1.Pending = false;
                __1.CreatePlayerObject = false;
                __1.Reason = LobbyStatus.DescribeTransition(transition);
                return;
            }

            string moonBlockReason = null;
            if (__1.Approved && CanSpectate(round, __0.ClientNetworkId, out moonBlockReason))
            {
                Spectators.Reserve(__0.ClientNetworkId, __1);
                Plugin.DebugLog($"spectator reserved client={__0.ClientNetworkId}");
                return;
            }

            var level = round.currentLevel;
            string moon = level != null && !string.IsNullOrWhiteSpace(level.PlanetName) ? level.PlanetName : "未知";
            if (!string.IsNullOrEmpty(moonBlockReason))
            {
                Plugin.Log.LogInfo($"Blocked mid-round spectate client={__0.ClientNetworkId} on moon={moon}: {moonBlockReason}");
                __1.Approved = false;
                __1.Pending = false;
                __1.CreatePlayerObject = false;
                __1.Reason = LobbyStatus.DescribeUnsupportedMoon(moon, moonBlockReason, Settings.ShowJoinDetails.Value);
                return;
            }

            Plugin.DebugLog($"denied client={__0.ClientNetworkId}, phase={phase}, approvedBefore={__1.Approved}, " +
                $"lateJoin={Settings.EnableLateJoin.Value}, vanillaCrew={HasVanilla(round)}, living={round.livingPlayers}, " +
                $"landed={round.shipHasLanded}, leaving={round.shipIsLeaving}, wiped={round.allPlayersDead}");
            var time = TimeOfDay.Instance;
            string clock = level != null && level.planetHasTime && time != null
                ? LobbyStatus.Clock(time.normalizedTimeOfDay, time.numberOfHours)
                : "无";
            __1.Approved = false;
            __1.Pending = false;
            __1.CreatePlayerObject = false;
            int crewTotal = Math.Max(0, LobbyStatus.Occupied(round.connectedPlayersAmount) - Spectators.Count);
            __1.Reason = Settings.ShowJoinDetails.Value
                ? LobbyStatus.Describe(phase, moon, round.livingPlayers, crewTotal, clock)
                : "请等飞船返回轨道后加入。";
        }

        private static bool IsTracked(StartOfRound round, GameNetworkManager manager) =>
            round != null && round.IsHost && round == trackedRound && manager != null && !manager.disableSteam
            && manager.currentLobby.HasValue && manager.currentLobby.Value.Id.Equals(trackedLobby);

        [HarmonyPostfix]
        [HarmonyPatch(typeof(StartOfRound), "OnPlayerConnectedClientRpc")]
        [HarmonyPatch(typeof(StartOfRound), "OnPlayerDC")]
        private static void RosterChanged(StartOfRound __instance)
        {
            var manager = GameNetworkManager.Instance;
            if (phase != LobbyPhase.Landing && IsTracked(__instance, manager))
                PublishOccupancy(__instance, manager.currentLobby.Value, false);
        }

        private static void PublishOccupancy(StartOfRound round, Lobby lobby, bool force)
        {
            int count = LobbyStatus.Occupied(round.connectedPlayersAmount);
            if (count < 1 || (!force && count == publishedCount)) return;
            if (lobby.SetData(OccupancyKey, count.ToString(System.Globalization.CultureInfo.InvariantCulture)))
                publishedCount = count;
            else
                publishedCount = 0;
        }

        // MoreCompany writes MemberCount after the vanilla iterator finishes. Wrap its
        // result so we only touch the final display, never Steam membership or admission.
        [HarmonyPostfix, HarmonyPriority(Priority.Last), HarmonyAfter("me.swipez.melonloader.morecompany")]
        [HarmonyPatch(typeof(SteamLobbyManager), "loadLobbyListAndFilter")]
        private static IEnumerator ShowOccupancy(IEnumerator result, SteamLobbyManager __instance)
        {
            while (result.MoveNext()) yield return result.Current;
            if (!__instance || !__instance.levelListContainer) yield break;
            foreach (var slot in __instance.levelListContainer.GetComponentsInChildren<LobbySlot>())
            {
                if (!slot || !slot.playerCount) continue;
                var lobby = slot.thisLobby;
                if (lobby.Id.Value == 0 || lobby.GetData(ProtocolKey) != Protocol) continue;
                int capacity = lobby.MaxMembers;
                int count = LobbyStatus.ReadOccupancy(lobby.GetData(OccupancyKey), capacity);
                if (count > 0) slot.playerCount.text = $"{count} / {capacity}";
            }
        }

        private static void SetNamePrefix(Lobby lobby, string prefix)
        {
            string current = lobby.GetData("name");
            if (markedName == null || current != markedName)
                originalName = current;
            string updated = prefix + originalName;
            if (lobby.SetData("name", updated))
                markedName = updated;
        }
    }
}
