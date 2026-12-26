using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Bootstrap;
using GameNetcodeStuff;
using HarmonyLib;
using Steamworks.Data;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace StayLobby
{
    // P0 safety hardening that runs unconditionally (with or without LobbyControl).
    [HarmonyPatch]
    internal static class NetworkHardening
    {
        private static readonly AccessTools.FieldRef<NetworkObject, Transform> cachedParentRef =
            AccessTools.FieldRefAccess<NetworkObject, Transform>("m_CachedParent");

        private static readonly FieldInfo connectionManagerField =
            AccessTools.Field(typeof(NetworkManager), "ConnectionManager");

        private static readonly FieldInfo transportMapField =
            AccessTools.Field(typeof(NetworkConnectionManager), "ClientIdToTransportIdMap");

        private static readonly List<ulong> failedApprovals = new();

        internal static void ApplyShipItemCapacity(StartOfRound round)
        {
            if (!round || !round.IsHost) return;
            int before = round.maxShipItemCapacity;
            int resolved = LobbyStatus.ResolveShipItemCapacity(before, Settings.ShipItemSaveLimit.Value);
            if (resolved > before)
            {
                round.maxShipItemCapacity = resolved;
                Plugin.DebugLog($"unlocked ship item save capacity {before}->{resolved}");
            }
        }

        [HarmonyPostfix, HarmonyPriority(Priority.Last)]
        [HarmonyPatch(typeof(StartOfRound), "Start")]
        private static void UnlockShipSaveLimitOnStart(StartOfRound __instance) => ApplyShipItemCapacity(__instance);

        [HarmonyPrefix, HarmonyPriority(Priority.First)]
        [HarmonyPatch(typeof(GameNetworkManager), "SaveItemsInShip")]
        private static void UnlockShipSaveLimitBeforeSave() => ApplyShipItemCapacity(StartOfRound.Instance);

        // P0.1: Clear destroyed Unity fake-null Transform references cached on NetworkObjects
        // before NGO's SceneEventData.SortChildrenNetworkObjects dereferences them.
        [HarmonyPrefix, HarmonyPatch(typeof(NetworkObject), "GetCachedParent")]
        private static void FixCachedParent(NetworkObject __instance)
        {
            if (cachedParentRef == null || ReferenceEquals(__instance, null)) return;
            ref var cached = ref cachedParentRef(__instance);
            if (!ReferenceEquals(cached, null) && !cached)
                cached = null;
        }

        // P0.2: If HandleConnectionApproval throws after AddClient (for example due to an
        // unregistered modded scene or broken parent chain), NGO leaves the client inside
        // ClientsToApprove and throws ArgumentException every frame forever. Swallow once
        // so ProcessPendingApprovals removes the entry cleanly, then disconnect afterwards.
        [HarmonyFinalizer, HarmonyPatch(typeof(NetworkConnectionManager), "HandleConnectionApproval")]
        private static Exception GuardApprovalException(ulong __0, Exception __exception)
        {
            if (__exception == null) return null;
            Plugin.Log.LogError($"Connection approval aborted for client={__0} to prevent NGO retry loop: {__exception}");
            if (__0 != NetworkManager.ServerClientId && !failedApprovals.Contains(__0))
                failedApprovals.Add(__0);
            try
            {
                Spectators.CancelReservation(__0);
                StandaloneLobby.CancelClient(__0);
                LobbyPatches.ClearClient(__0);
            }
            catch (Exception cleanupError)
            {
                Plugin.Log.LogWarning($"Approval failure cleanup warning for client={__0}: {cleanupError.Message}");
            }
            return null;
        }

        [HarmonyPostfix, HarmonyPatch(typeof(NetworkConnectionManager), "ProcessPendingApprovals")]
        private static void CleanupFailedApprovals(NetworkConnectionManager __instance)
        {
            if (failedApprovals.Count == 0) return;
            var toDisconnect = failedApprovals.ToArray();
            failedApprovals.Clear();
            var net = NetworkManager.Singleton;
            var manager = GameNetworkManager.Instance;
            var round = StartOfRound.Instance;
            for (int i = 0; i < toDisconnect.Length; i++)
            {
                ulong id = toDisconnect[i];
                if (id == NetworkManager.ServerClientId) continue;
                try
                {
                    if (manager != null && round != null && !round.ClientPlayerList.ContainsKey(id))
                        manager.connectedPlayers = LobbyStatus.RollbackConnectedPlayers(manager.connectedPlayers, round.ClientPlayerList.Count);
                }
                catch (Exception e) { Plugin.Log.LogWarning($"Rollback after approval failure skipped: {e.Message}"); }

                try { net?.DisconnectClient(id, "连接同步失败，请稍后重试。"); }
                catch (Exception e) { Plugin.Log.LogWarning($"DisconnectClient after approval failure skipped: {e.Message}"); }

                ForceDisconnectTransport(net, __instance, id);
            }
        }

        internal static void ForceDisconnectTransport(NetworkManager net, ulong clientId)
        {
            if (net == null || connectionManagerField == null) return;
            ForceDisconnectTransport(net, connectionManagerField.GetValue(net) as NetworkConnectionManager, clientId);
        }

        private static void ForceDisconnectTransport(NetworkManager net, NetworkConnectionManager connectionManager, ulong clientId)
        {
            if (net == null || connectionManager == null || clientId == NetworkManager.ServerClientId) return;
            var transport = net.NetworkConfig?.NetworkTransport;
            if (transport == null || transportMapField == null) return;
            try
            {
                if (transportMapField.GetValue(connectionManager) is Dictionary<ulong, ulong> map
                    && map.TryGetValue(clientId, out ulong transportId))
                {
                    transport.DisconnectRemoteClient(transportId);
                    Plugin.DebugLog($"transport force-disconnected client={clientId}, transportId={transportId}");
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Transport disconnect skipped for client={clientId}: {e.Message}");
            }
        }
    }

    // P0.3: Pre-check whether the currently landed moon/dungeon can safely complete NGO
    // scene synchronization for a late-joining spectator without hard dependencies on LLL/DawnLib.
    internal static class MoonCompatibility
    {
        private const string LllGuid = "imabatby.lethallevelloader";
        private const string DawnGuid = "com.github.teamxiaolan.dawnlib";

        private static readonly MethodInfo sceneHashMethod =
            AccessTools.Method(typeof(NetworkSceneManager), "SceneHashFromNameOrPath", new[] { typeof(string) });

        private static bool lllProbed;
        private static PropertyInfo lllCurrentExtendedLevel;
        private static PropertyInfo lllContentType;
        private static PropertyInfo lllNetworkBundleInstance;
        private static FieldInfo lllRouteRequestor;
        private static FieldInfo lllBundleSceneDict;

        private static bool dawnProbed;
        private static PropertyInfo dawnMoonInstance;
        private static FieldInfo dawnMoonBundle;
        private static FieldInfo dawnMoonBundlePath;
        private static PropertyInfo dawnDungeonInstance;
        private static FieldInfo dawnDungeonBundle;
        private static FieldInfo dawnDungeonBundlePath;

        internal static bool CanLateJoinCurrentMoon(StartOfRound round, out string reason)
        {
            reason = null;
            if (!round || !round.currentLevel) return true;

            if (!CheckLoadedScenes(out reason)) return false;
            if (!CheckDawnHotload(out reason)) return false;
            if (!CheckLllStreaming(round, out reason)) return false;
            return true;
        }

        private static bool CheckLoadedScenes(out string reason)
        {
            reason = null;
            var sceneManager = NetworkManager.Singleton?.SceneManager;
            if (sceneManager == null || sceneHashMethod == null) return true;

            int count = SceneManager.sceneCount;
            for (int i = 0; i < count; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded || scene.name == "DontDestroyOnLoad" || string.IsNullOrEmpty(scene.path))
                    continue;
                try
                {
                    sceneHashMethod.Invoke(sceneManager, new object[] { scene.path });
                }
                catch (TargetInvocationException ex)
                {
                    var inner = ex.InnerException ?? ex;
                    reason = $"当前场景 {scene.name} 未注册到联机场景表";
                    Plugin.DebugLog($"moon compat blocked by scene hash check scene={scene.name}, path={scene.path}, error={inner.Message}");
                    return false;
                }
                catch (Exception ex)
                {
                    reason = $"当前场景 {scene.name} 联机场景校验失败";
                    Plugin.DebugLog($"moon compat scene hash probe error scene={scene.name}: {ex.Message}");
                    return false;
                }
            }
            return true;
        }

        private static bool CheckDawnHotload(out string reason)
        {
            reason = null;
            if (!Chainloader.PluginInfos.TryGetValue(DawnGuid, out var dawnInfo)) return true;
            if (!dawnProbed)
            {
                dawnProbed = true;
                var dawnAsm = dawnInfo.Instance?.GetType().Assembly;
                var moonType = dawnAsm?.GetType("Dawn.Internal.DawnMoonNetworker");
                if (moonType != null)
                {
                    dawnMoonInstance = AccessTools.Property(moonType, "Instance");
                    dawnMoonBundle = AccessTools.Field(moonType, "_currentBundle");
                    dawnMoonBundlePath = AccessTools.Field(moonType, "_currentBundlePath");
                }
                var dungeonType = dawnAsm?.GetType("Dawn.Internal.DawnDungeonNetworker");
                if (dungeonType != null)
                {
                    dawnDungeonInstance = AccessTools.Property(dungeonType, "Instance");
                    dawnDungeonBundle = AccessTools.Field(dungeonType, "_currentBundle");
                    dawnDungeonBundlePath = AccessTools.Field(dungeonType, "_currentBundlePath");
                }
            }

            if (HasActiveDawnBundle(dawnMoonInstance, dawnMoonBundle, dawnMoonBundlePath))
            {
                reason = "当前模组星球使用 DawnLib 动态热载资源包";
                return false;
            }
            if (HasActiveDawnBundle(dawnDungeonInstance, dawnDungeonBundle, dawnDungeonBundlePath))
            {
                reason = "当前模组地牢使用 DawnLib 动态热载资源包";
                return false;
            }
            return true;
        }

        private static bool HasActiveDawnBundle(PropertyInfo instanceProp, FieldInfo bundleField, FieldInfo pathField)
        {
            if (instanceProp == null) return false;
            try
            {
                object instance = instanceProp.GetValue(null);
                if (instance == null || (instance is UnityEngine.Object uo && !uo)) return false;
                if (bundleField != null)
                {
                    object bundle = bundleField.GetValue(instance);
                    if (bundle is UnityEngine.Object buo ? (bool)buo : bundle != null)
                        return true;
                }
                if (pathField != null && pathField.GetValue(instance) is string path && !string.IsNullOrEmpty(path))
                    return true;
            }
            catch (Exception e)
            {
                Plugin.DebugLog($"DawnLib bundle check skipped: {e.Message}");
            }
            return false;
        }

        private static bool CheckLllStreaming(StartOfRound round, out string reason)
        {
            reason = null;
            if (!Chainloader.PluginInfos.TryGetValue(LllGuid, out var lllInfo)) return true;
            if (!lllProbed)
            {
                lllProbed = true;
                var lllAsm = lllInfo.Instance?.GetType().Assembly;
                var levelManagerType = lllAsm?.GetType("LethalLevelLoader.LevelManager");
                var extContentType = lllAsm?.GetType("LethalLevelLoader.ExtendedContent");
                var bundleManagerType = lllAsm?.GetType("LethalLevelLoader.NetworkBundleManager");
                lllCurrentExtendedLevel = levelManagerType != null ? AccessTools.Property(levelManagerType, "CurrentExtendedLevel") : null;
                lllContentType = extContentType != null ? AccessTools.Property(extContentType, "ContentType") : null;
                if (bundleManagerType != null)
                {
                    lllNetworkBundleInstance = AccessTools.Property(bundleManagerType, "Instance");
                    lllRouteRequestor = AccessTools.Field(bundleManagerType, "currentRouteRequestor");
                    lllBundleSceneDict = AccessTools.Field(bundleManagerType, "assetBundleGroupSceneDict");
                }
            }

            if (lllCurrentExtendedLevel == null || lllContentType == null) return true;
            try
            {
                object extLevel = lllCurrentExtendedLevel.GetValue(null);
                if (extLevel == null || (extLevel is UnityEngine.Object uo && !uo)) return true;
                object contentTypeObj = lllContentType.GetValue(extLevel);
                // LethalLevelLoader.ContentType.Vanilla == 0
                if (contentTypeObj == null || Convert.ToInt32(contentTypeObj) == 0) return true;

                if (lllNetworkBundleInstance != null)
                {
                    object bundleMgr = lllNetworkBundleInstance.GetValue(null);
                    if (bundleMgr != null && (!(bundleMgr is UnityEngine.Object bmo) || bmo))
                    {
                        if (lllRouteRequestor != null && ReferenceEquals(lllRouteRequestor.GetValue(bundleMgr), extLevel))
                        {
                            reason = "当前模组星球使用 LLL 动态资源包";
                            return false;
                        }
                        if (lllBundleSceneDict != null && lllBundleSceneDict.GetValue(bundleMgr) is IDictionary dict)
                        {
                            string levelScene = round.currentLevel.sceneName;
                            foreach (DictionaryEntry entry in dict)
                            {
                                if (MatchesSceneEntry(entry.Key, levelScene) || MatchesSceneEntry(entry.Value, levelScene))
                                {
                                    reason = "当前模组星球使用 LLL 动态资源包";
                                    return false;
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception e)
            {
                Plugin.DebugLog($"LLL streaming check skipped: {e.Message}");
            }
            return true;
        }

        private static bool MatchesSceneEntry(object value, string sceneName)
        {
            if (value == null || string.IsNullOrEmpty(sceneName)) return false;
            if (value is string text)
                return text.Equals(sceneName, StringComparison.OrdinalIgnoreCase)
                    || text.EndsWith("/" + sceneName + ".unity", StringComparison.OrdinalIgnoreCase);
            if (value is IEnumerable items)
            {
                foreach (object item in items)
                    if (item is string s && (s.Equals(sceneName, StringComparison.OrdinalIgnoreCase)
                        || s.EndsWith("/" + sceneName + ".unity", StringComparison.OrdinalIgnoreCase)))
                        return true;
            }
            return false;
        }
    }

    // P1 standalone parity patches: skipped automatically when LobbyControl is installed.
    internal static class StandaloneNetworkHardening
    {
        private static bool facepunchProbed;
        private static Type facepunchTransportType;
        private static FieldInfo targetSteamIdField;

        internal static void Install(Harmony harmony)
        {
            TryPatch(harmony, "unlockables packet size",
                AccessTools.Method(typeof(StartOfRound), "SyncShipUnlockablesClientRpc"),
                transpiler: new HarmonyMethod(typeof(StandaloneNetworkHardening), nameof(ExpandUnlockablesPacket)));

            TryPatch(harmony, "scrap sync cap",
                AccessTools.Method(typeof(StartOfRound), "SyncShipUnlockablesServerRpc"),
                transpiler: new HarmonyMethod(typeof(StandaloneNetworkHardening), nameof(ExpandScrapSyncCap)));

            TryPatch(harmony, "alive player loop",
                AccessTools.Method(typeof(StartOfRound), "OnPlayerConnectedClientRpc"),
                transpiler: new HarmonyMethod(typeof(StandaloneNetworkHardening), nameof(FixAlivePlayerLoop)));

            TryPatch(harmony, "host leave watcher",
                AccessTools.Method(typeof(GameNetworkManager), "SteamMatchmaking_OnLobbyMemberLeave"),
                postfix: new HarmonyMethod(typeof(StandaloneNetworkHardening), nameof(OnLobbyMemberLeave)));
        }

        private static void TryPatch(Harmony harmony, string label, MethodBase target,
            HarmonyMethod prefix = null, HarmonyMethod postfix = null, HarmonyMethod transpiler = null)
        {
            if (target == null)
            {
                Plugin.Log.LogWarning($"Standalone hardening '{label}' target not found, skipped.");
                return;
            }
            try
            {
                harmony.Patch(target, prefix: prefix, postfix: postfix, transpiler: transpiler);
                Plugin.DebugLog($"standalone hardening active: {label}");
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Standalone hardening '{label}' unavailable: {e.Message}");
            }
        }

        // P1.1a: Expand SyncShipUnlockablesClientRpc writer max capacity from 64 KB to 512 MB.
        private static IEnumerable<CodeInstruction> ExpandUnlockablesPacket(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            int index = code.FindIndex(i => i.operand is MethodInfo m && m.Name == "__beginSendClientRpc");
            if (index < 0)
                throw new InvalidOperationException("Missing __beginSendClientRpc in SyncShipUnlockablesClientRpc.");
            code.Insert(index + 1, CodeInstruction.Call(typeof(StandaloneNetworkHardening), nameof(ExpandUnlockablesBuffer)));
            return code;
        }

        private static FastBufferWriter ExpandUnlockablesBuffer(FastBufferWriter original)
        {
            original.Dispose();
            return new FastBufferWriter(1024, Allocator.Temp, 536870912);
        }

        // P1.1b: Lift vanilla 500 scrap value sync cap in SyncShipUnlockablesServerRpc to 5000.
        private static IEnumerable<CodeInstruction> ExpandScrapSyncCap(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            int patched = 0;
            for (int i = 0; i + 2 < code.Count; i++)
            {
                if (code[i].LoadsConstant(500)
                    && (code[i + 1].opcode == OpCodes.Ble_S || code[i + 1].opcode == OpCodes.Ble)
                    && code[i + 2].opcode == OpCodes.Ldstr
                    && code[i + 2].operand is string msg
                    && msg.Contains("500 scrap values"))
                {
                    code[i].operand = 5000;
                    patched++;
                }
            }
            if (patched != 1)
                throw new InvalidOperationException($"Expected 1 scrap cap check in SyncShipUnlockablesServerRpc, found {patched}.");
            return code;
        }

        // P1.2: Replace connectedPlayersAmount + 1 upper bound with allPlayerScripts.Length in
        // OnPlayerConnectedClientRpc so sparse slots after disconnects never miss alive crew.
        private static IEnumerable<CodeInstruction> FixAlivePlayerLoop(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var connectedField = AccessTools.Field(typeof(StartOfRound), nameof(StartOfRound.connectedPlayersAmount));
            var playersField = AccessTools.Field(typeof(StartOfRound), nameof(StartOfRound.allPlayerScripts));
            int patched = 0;
            for (int i = 0; i + 4 < code.Count; i++)
            {
                if (code[i].opcode == OpCodes.Ldarg_0
                    && code[i + 1].LoadsField(connectedField)
                    && code[i + 2].LoadsConstant(1)
                    && code[i + 3].opcode == OpCodes.Add
                    && (code[i + 4].opcode == OpCodes.Blt_S || code[i + 4].opcode == OpCodes.Blt))
                {
                    code[i + 1].opcode = OpCodes.Ldfld;
                    code[i + 1].operand = playersField;
                    code[i + 2].opcode = OpCodes.Ldlen;
                    code[i + 2].operand = null;
                    code[i + 3].opcode = OpCodes.Conv_I4;
                    code[i + 3].operand = null;
                    patched++;
                }
            }
            if (patched != 1)
                throw new InvalidOperationException($"Expected 1 alive player loop bound in OnPlayerConnectedClientRpc, found {patched}.");
            return code;
        }

        // P1.4: Disconnect gracefully if the Steam host leaves the lobby while we are a client.
        private static void OnLobbyMemberLeave(GameNetworkManager __instance, Lobby __0, Steamworks.Friend __1)
        {
            var net = NetworkManager.Singleton;
            if (!__instance || __instance.disableSteam || __instance.isDisconnecting
                || !net || !net.IsClient || net.IsServer
                || !__instance.currentLobby.HasValue || !__0.Id.Equals(__instance.currentLobby.Value.Id))
                return;

            ulong hostSteamId = ResolveTargetSteamId(net);
            if (hostSteamId == 0 || __1.Id.Value != hostSteamId) return;

            Plugin.Log.LogInfo($"Host {__1.Name} left the Steam lobby; disconnecting client.");
            __instance.disconnectionReasonMessage = "房主已离开房间。";
            __instance.Disconnect();
        }

        private static ulong ResolveTargetSteamId(NetworkManager net)
        {
            var transport = net?.NetworkConfig?.NetworkTransport;
            if (transport == null) return 0;
            var actualType = transport.GetType();
            if (!facepunchProbed)
            {
                if (actualType.FullName == "Netcode.Transports.Facepunch.FacepunchTransport")
                {
                    facepunchProbed = true;
                    facepunchTransportType = actualType;
                    targetSteamIdField = AccessTools.Field(actualType, "targetSteamId");
                }
                else
                {
                    return 0;
                }
            }
            if (targetSteamIdField != null && facepunchTransportType != null && facepunchTransportType.IsInstanceOfType(transport)
                && targetSteamIdField.GetValue(transport) is ulong steamId)
                return steamId;
            return 0;
        }

        private static bool HasHeldItem(PlayerControllerB player)
        {
            var slots = player.ItemSlots;
            if (slots == null) return false;
            for (int i = 0; i < slots.Length; i++)
                if (slots[i]) return true;
            return false;
        }

        // P1.3: Clear stale gameplay state when a player reuses a previously occupied slot in orbit.
        internal static void ResetOrbitSlot(StartOfRound round, int slot, bool isLocalOwner)
        {
            if (!round || !round.inShipPhase || slot < 0 || slot >= round.allPlayerScripts.Length) return;
            if (Spectators.IsObserver(slot)) return;
            var player = round.allPlayerScripts[slot];
            if (!player || player.isPlayerDead) return;
            try
            {
                player.disconnectedMidGame = false;
                player.isInsideFactory = false;
                player.isInElevator = true;
                player.isInHangarShipRoom = true;
                player.health = 100;
                player.bleedingHeavily = false;
                player.criticallyInjured = false;
                player.hasBeenCriticallyInjured = false;
                if (!HasHeldItem(player))
                    player.carryWeight = 1f;
                player.MakeCriticallyInjured(false);
                if (!isLocalOwner)
                    player.ResetPlayerBloodObjects(true);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Orbit slot reset skipped slot={slot}: {e.Message}");
            }
        }
    }
}
