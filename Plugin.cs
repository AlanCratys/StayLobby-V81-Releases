using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using BepInEx;
using HarmonyLib;
using Steamworks;
using Steamworks.Data;
using Unity.Netcode;

namespace StayLobby
{
    [BepInPlugin(Id, "StayLobby V81", "1.1.1")]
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

        private void Awake()
        {
            Log = Logger;
            Settings.Bind(Config);
            DebugLog($"lateJoin={Settings.EnableLateJoin.Value}, debug={Settings.DebugEnabled}, manualDebug={Settings.EnableDebugLogging.Value}, allowMixed={Settings.AllowMixedLobby.Value}, " +
                $"notifications={Settings.ShowJoinNotifications.Value}, status={Settings.ShowLobbyStatus.Value}, details={Settings.ShowJoinDetails.Value}, " +
                $"queue={Settings.EnableQueue.Value}, waitForSync={Settings.WaitForSync.Value}, invites={Settings.EnableInvites.Value}");
            var harmony = new Harmony(Id);
            try
            {
                harmony.PatchAll(typeof(LobbyPatches));
                harmony.PatchAll(typeof(Spectators));
                harmony.PatchAll(typeof(WorldSync));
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
                    Logger.LogInfo("StayLobby standalone join queue ready");
                }
                Logger.LogInfo("StayLobby 1.1.1 spectator patches ready");
            }
            catch (Exception exception)
            {
                harmony.UnpatchSelf();
                Logger.LogError($"StayLobby disabled: {exception}");
            }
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
        internal const string ProtocolKey = "ALAN_StayLobby";
        internal const string Protocol = LobbyStatus.Protocol;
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
            __1.SetData(ProtocolKey, Protocol);
            __1.SetData(MixedKey, "1");
        }

        [HarmonyPostfix, HarmonyPriority(Priority.Last)]
        [HarmonyPatch(typeof(GameNetworkManager), "SetConnectionDataBeforeConnecting")]
        private static void IdentifyClient(GameNetworkManager __instance)
        {
            if (__instance.disableSteam || __instance.currentLobby?.GetData(ProtocolKey) != Protocol) return;
            var config = NetworkManager.Singleton.NetworkConfig;
            var marker = __instance.currentLobby.Value.GetData(MixedKey) == "1" ? LobbyStatus.MixedMarker : LobbyStatus.Marker;
            config.ConnectionData = config.ConnectionData.Concat(marker).ToArray();
        }

        [HarmonyPrefix, HarmonyPriority(Priority.First)]
        [HarmonyPatch(typeof(GameNetworkManager), "ConnectionApproval")]
        private static void ReadProtocol(ref NetworkManager.ConnectionApprovalRequest __0)
        {
            bool matched = LobbyStatus.TakeMarker(ref __0.Payload, out bool mixed);
            Plugin.DebugLog($"request client={__0.ClientNetworkId}, phase={phase}, compatible={matched}, mixedCapable={mixed}");
            if (mixed) mixedCapable.Add(__0.ClientNetworkId);
            else mixedCapable.Remove(__0.ClientNetworkId);
            if (matched) compatible.Add(__0.ClientNetworkId);
            else compatible.Remove(__0.ClientNetworkId);
        }

        internal static void ClearClient(ulong id)
        {
            compatible.Remove(id);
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
            PublishOccupancy(__instance, lobby, true);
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
            compatible.Clear();
            mixedCapable.Clear();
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

        internal static string ArrivalRejectionReason(StartOfRound round)
        {
            var transition = GetTransition(round);
            return transition != DynamicTransition.None
                ? LobbyStatus.DescribeTransition(transition)
                : "房间状态已变化，请返回轨道后重试。";
        }

        internal static bool CanReadRoster(ulong id) => id == NetworkManager.ServerClientId || compatible.Contains(id);
        internal static bool HasVanilla(StartOfRound round) => round.ClientPlayerList.Keys.Any(id => !CanReadRoster(id));

        internal static bool InRound(StartOfRound round) => LobbyStatus.InRound(phase) && IsTracked(round, GameNetworkManager.Instance);

        internal static bool CanInvite => Settings.EnableInvites.Value && (phase == LobbyPhase.Orbit || phase == LobbyPhase.Landed)
            && IsTracked(StartOfRound.Instance, GameNetworkManager.Instance)
            && GetTransition(StartOfRound.Instance) == DynamicTransition.None;

        internal static bool CanSpectate(StartOfRound round, ulong client) =>
            IsTracked(round, GameNetworkManager.Instance) && LobbyStatus.CanSpectate(phase, round.shipHasLanded,
                round.shipIsLeaving, round.shipLeftAutomatically,
                round.beganLoadingNewLevel || round.newGameIsLoading || round.travellingToNewLevel
                    || round.firingPlayersCutsceneRunning || round.suckingPlayersOutOfShip,
                round.allPlayersDead, round.livingPlayers,
                LobbyStatus.SupportsJoin(Settings.EnableLateJoin.Value, compatible.Contains(client), HasVanilla(round),
                    Settings.AllowMixedLobby.Value, mixedCapable.Contains(client)));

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

            if (!__1.Approved && !LobbyStatus.CanReplaceDenial(__1.Reason))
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

            if (__1.Approved && CanSpectate(round, __0.ClientNetworkId))
            {
                Spectators.Reserve(__0.ClientNetworkId, __1);
                Plugin.DebugLog($"spectator reserved client={__0.ClientNetworkId}");
                return;
            }

            Plugin.DebugLog($"denied client={__0.ClientNetworkId}, phase={phase}, approvedBefore={__1.Approved}, " +
                $"lateJoin={Settings.EnableLateJoin.Value}, vanillaCrew={HasVanilla(round)}, living={round.livingPlayers}, " +
                $"landed={round.shipHasLanded}, leaving={round.shipIsLeaving}, wiped={round.allPlayersDead}");
            var level = round.currentLevel;
            var time = TimeOfDay.Instance;
            string moon = level != null && !string.IsNullOrWhiteSpace(level.PlanetName) ? level.PlanetName : "未知";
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
