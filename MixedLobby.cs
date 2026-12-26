using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Dissonance;
using GameNetcodeStuff;
using HarmonyLib;
using Unity.Netcode;

namespace StayLobby
{
    [HarmonyPatch]
    internal static class MixedLobby
    {
        private static readonly HashSet<ulong> deferred = new();
        private const string CosmeticMessage = "MC_CL_ReceiveCosmetics";
        private static readonly Dictionary<ulong, (byte[] Bytes, NetworkDelivery Delivery)> pendingCosmetics = new();
        private static bool MoreCompany114 => BepInEx.Bootstrap.Chainloader.PluginInfos
            .TryGetValue("me.swipez.melonloader.morecompany", out var mc)
            && mc.Metadata.Version.Major == 1 && mc.Metadata.Version.Minor >= 14;
        private static readonly MethodInfo sendRoster = AccessTools.Method(typeof(StartOfRound), "OnPlayerConnectedClientRpc");
        private static readonly MethodInfo sendNames = AccessTools.Method(typeof(PlayerControllerB), "SendNewPlayerValuesClientRpc");
        private static ulong[] orbitRecipients;
        internal static bool SilenceLocalObserver { get; set; }

        // More Suits appends entries in its Start prefix. V81 indexes the local
        // unlockables array directly in UnlockableSuit.Update on initial spawn.
        private static UnlockablesList baseList;
        private static int originalCount;

        [HarmonyPrefix, HarmonyPriority(Priority.First), HarmonyBefore("x753.More_Suits")]
        [HarmonyPatch(typeof(StartOfRound), "Start")]
        private static void CaptureBaseSuits(StartOfRound __instance)
        {
            if (!BepInEx.Bootstrap.Chainloader.PluginInfos.ContainsKey("x753.More_Suits")) return;
            var list = __instance.unlockablesList;
            if (!list || list == baseList || list.unlockables == null) return;
            baseList = list;
            originalCount = list.unlockables.Count;
        }

        private static ulong? manifest;
        internal static ulong SuitManifest()
        {
            if (manifest.HasValue) return manifest.Value;
            manifest = 0;
            if (!BepInEx.Bootstrap.Chainloader.PluginInfos.ContainsKey("x753.More_Suits")) return 0;
            try
            {
                // Normalize suit files relative to each moresuits directory so different mod
                // managers (Gale/r2modman/manual) and unrelated visual config options still match.
                var root = BepInEx.Paths.PluginPath;
                var files = new List<(string RelativePath, long Length)>();
                foreach (var dir in System.IO.Directory.GetDirectories(root, "moresuits", System.IO.SearchOption.AllDirectories))
                    foreach (var file in System.IO.Directory.GetFiles(dir, "*", System.IO.SearchOption.AllDirectories))
                        files.Add((System.IO.Path.GetRelativePath(dir, file), new System.IO.FileInfo(file).Length));
                string cfgPath = System.IO.Path.Combine(BepInEx.Paths.ConfigPath, "x753.More_Suits.cfg");
                IEnumerable<string> cfgLines = System.IO.File.Exists(cfgPath)
                    ? System.IO.File.ReadLines(cfgPath)
                    : Array.Empty<string>();
                manifest = LobbyStatus.ComputeNormalizedSuitManifest(files, cfgLines);
            }
            catch (Exception ex) { Plugin.Log.LogWarning("Suit manifest unavailable: " + ex.Message); }
            return manifest.Value;
        }

        private static ulong? legacyManifest;
        // Exact 1.2.0 manifest formula kept for bidirectional backward compatibility with 1.2.0 peers.
        internal static ulong LegacySuitManifest()
        {
            if (legacyManifest.HasValue) return legacyManifest.Value;
            legacyManifest = 0;
            if (!BepInEx.Bootstrap.Chainloader.PluginInfos.TryGetValue("x753.More_Suits", out var mod)
                || mod.Metadata.Version.ToString() != "1.5.4") return 0;
            try
            {
                var root = BepInEx.Paths.PluginPath;
                var inputs = new List<string> { mod.Metadata.Version.ToString() };
                foreach (var dir in System.IO.Directory.GetDirectories(root, "moresuits", System.IO.SearchOption.AllDirectories))
                    foreach (var file in System.IO.Directory.GetFiles(dir, "*", System.IO.SearchOption.AllDirectories))
                        inputs.Add(System.IO.Path.GetRelativePath(root, file).Replace('\\', '/') + ":" +
                            new System.IO.FileInfo(file).Length);
                if (inputs.Count == 1) return 0;
                string cfgPath = System.IO.Path.Combine(BepInEx.Paths.ConfigPath, "x753.More_Suits.cfg");
                if (System.IO.File.Exists(cfgPath))
                    inputs.AddRange(System.IO.File.ReadLines(cfgPath)
                        .Where(line => !line.StartsWith("#") && line.Contains("=")));
                using var sha = System.Security.Cryptography.SHA256.Create();
                legacyManifest = BitConverter.ToUInt64(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(string.Join("\n", inputs))), 0);
            }
            catch (Exception ex) { Plugin.Log.LogWarning("Legacy suit manifest unavailable: " + ex.Message); }
            return legacyManifest.Value;
        }

        internal static void ProtectSuitRack()
        {
            if (!Settings.HideExtraSuitsForUnverifiedClients.Value)
            {
                RestoreSuitRack();
                return;
            }
            var round = StartOfRound.Instance;
            if (!Settings.EnableLateJoin.Value || !Settings.AllowMixedLobby.Value || !round ||
                !round.IsHost || !baseList || baseList != round.unlockablesList || originalCount <= 0) return;
            int guarded = 0;
            foreach (var suit in UnityEngine.Object.FindObjectsByType<UnlockableSuit>(UnityEngine.FindObjectsSortMode.None))
            {
                if (!suit.IsSpawned || suit.syncedSuitID == null) continue;
                int index = suit.syncedSuitID.Value;
                if (index < originalCount || index >= baseList.unlockables.Count ||
                    baseList.unlockables[index]?.suitMaterial == null) continue;
                var obj = suit.NetworkObject;
                if (obj.CheckObjectVisibility != null) continue;
                obj.CheckObjectVisibility = LobbyPatches.CanReadSuits;
                guarded++;
            }
            Plugin.DebugLog($"mixed lobby: base unlockables={originalCount} extra suit guards={guarded}");
        }

        internal static void RestoreSuitRack()
        {
            var round = StartOfRound.Instance;
            var net = NetworkManager.Singleton;
            if (!round || !round.IsHost || !net) return;
            int restored = 0;
            foreach (var suit in UnityEngine.Object.FindObjectsByType<UnlockableSuit>(UnityEngine.FindObjectsSortMode.None))
            {
                if (!suit || !suit.IsSpawned) continue;
                var obj = suit.NetworkObject;
                if (obj == null || obj.CheckObjectVisibility != LobbyPatches.CanReadSuits) continue;
                obj.CheckObjectVisibility = null;
                foreach (ulong id in net.ConnectedClientsIds)
                {
                    if (id == NetworkManager.ServerClientId || obj.IsNetworkVisibleTo(id)) continue;
                    try { obj.NetworkShow(id); }
                    catch (Exception e) { Plugin.DebugLog($"suit restore show skipped client={id}: {e.Message}"); }
                }
                restored++;
            }
            if (restored > 0)
                Plugin.DebugLog($"mixed lobby: restored extra suit rack visibility count={restored}");
        }

        internal static void SyncSuitRackProtection()
        {
            if (!Settings.HideExtraSuitsForUnverifiedClients.Value)
                RestoreSuitRack();
        }

        internal static void Reset()
        {
            pendingCosmetics.Clear();
            deferred.Clear();
            orbitRecipients = null;
            SilenceLocalObserver = false;
        }

        internal static void Defer(ulong id)
        {
            deferred.Add(id);
            Plugin.DebugLog($"mixed lobby: deferred crew visibility client={id}");
        }

        [HarmonyPrefix, HarmonyPatch(typeof(HUDManager), "AddTextToChatOnServer")]
        private static bool SkipEarlyJoinNotice(string __0, int __1) =>
            !SilenceLocalObserver || __1 != -1 || __0?.EndsWith(" joined the ship.", StringComparison.Ordinal) != true;

        [HarmonyPostfix, HarmonyPatch(typeof(StartOfRound), "SetShipReadyToLand")]
        private static void EndVoiceIsolation() => SilenceLocalObserver = false;

        // V81's two generated RPC wrappers have no public recipient argument. Supply
        // the same target list to both stages of NGO's normal reliable send.
        [HarmonyTranspiler, HarmonyPatch(typeof(StartOfRound), "OnPlayerConnectedClientRpc")]
        private static IEnumerable<CodeInstruction> RouteRoster(IEnumerable<CodeInstruction> instructions) =>
            Route(instructions, nameof(RosterTargets));

        [HarmonyTranspiler, HarmonyPatch(typeof(PlayerControllerB), "SendNewPlayerValuesClientRpc")]
        private static IEnumerable<CodeInstruction> RouteNames(IEnumerable<CodeInstruction> instructions) =>
            Route(instructions, nameof(NameTargets));

        private static IEnumerable<CodeInstruction> Route(IEnumerable<CodeInstruction> instructions, string selector)
        {
            var code = instructions.ToList();
            foreach (string name in new[] { "__beginSendClientRpc", "__endSendClientRpc" })
            {
                int index = code.FindIndex(i => i.operand is MethodInfo method && method.Name == name);
                if (index < 2 || !code[index - 1].LoadsConstant(0))
                    throw new InvalidOperationException($"Unexpected V81 RPC send layout: {selector}/{name}");
                int insertAt = index - 1;
                if (selector == nameof(RosterTargets))
                {
                    code.Insert(insertAt, new CodeInstruction(OpCodes.Ldarg_1));
                    insertAt++;
                }
                code.Insert(insertAt, CodeInstruction.Call(typeof(MixedLobby), selector));
            }
            return code;
        }

        private static ClientRpcParams RosterTargets(ClientRpcParams rpc, ulong joining)
        {
            if (orbitRecipients != null) rpc.Send.TargetClientIds = orbitRecipients;
            else if (deferred.Contains(joining))
                rpc.Send.TargetClientIds = LobbyStatus.ObserverRecipients(StartOfRound.Instance.ClientPlayerList.Keys,
                    joining, LobbyPatches.CanReadRoster);
            return rpc;
        }

        private static ClientRpcParams NameTargets(ClientRpcParams rpc)
        {
            if (orbitRecipients != null) rpc.Send.TargetClientIds = orbitRecipients;
            else if (deferred.Count != 0)
                rpc.Send.TargetClientIds = StartOfRound.Instance.ClientPlayerList.Keys.Where(LobbyPatches.CanReadRoster).ToArray();
            return rpc;
        }

        // MoreCompany 1.14 sends the slot (not the NGO client ID) as UInt64.
        // A vanilla recipient has no head transform for an unpublished slot yet.
        [HarmonyPrefix, HarmonyPatch(typeof(CustomMessagingManager), "SendNamedMessageToAll")]
        private static bool RouteCosmetics(CustomMessagingManager __instance, string __0, FastBufferWriter __1, NetworkDelivery __2)
        {
            if (deferred.Count == 0 || __0 != CosmeticMessage || __1.Length < sizeof(ulong) || !MoreCompany114)
                return true;
            var round = StartOfRound.Instance;
            if (!round || !round.IsHost) return true;
            var bytes = __1.ToArray();
            ulong slot = BitConverter.ToUInt64(bytes, 0);
            foreach (ulong id in deferred)
            {
                if (!round.ClientPlayerList.TryGetValue(id, out int index) || (ulong)index != slot) continue;
                pendingCosmetics[id] = (bytes, __2);
                var visible = NetworkManager.Singleton.ConnectedClientsIds.Where(LobbyPatches.CanReadRoster).ToArray();
                __instance.SendNamedMessage(__0, visible, __1, __2);
                Plugin.DebugLog($"mixed lobby: held cosmetics for slot={slot}");
                return false;
            }
            return true;
        }

        private static void PublishCosmetics(ulong id, ulong[] recipients)
        {
            if (!pendingCosmetics.Remove(id, out var packet)) return;
            try
            {
                using var writer = new FastBufferWriter(packet.Bytes.Length, Unity.Collections.Allocator.Temp);
                writer.WriteBytesSafe(packet.Bytes, packet.Bytes.Length);
                NetworkManager.Singleton.CustomMessagingManager.SendNamedMessage(CosmeticMessage, recipients, writer, packet.Delivery);
                Plugin.DebugLog($"mixed lobby: published cosmetics client={id}");
            }
            catch (Exception error) { Plugin.Log.LogWarning($"orbit cosmetic sync failed: {error}"); }
        }

        [HarmonyPrefix, HarmonyPatch(typeof(StartOfRound), "OnClientDisconnectClientRpc")]
        private static bool RouteDisconnect(StartOfRound __instance, ulong __1, ref ClientRpcParams __2)
        {
            if (!__instance.IsHost || !deferred.Remove(__1)) return true;
            pendingCosmetics.Remove(__1);
            var recipients = (__2.Send.TargetClientIds ?? __instance.ClientPlayerList.Keys.ToArray())
                .Where(id => id != __1 && LobbyPatches.CanReadRoster(id)).ToArray();
            __2.Send.TargetClientIds = recipients;
            return recipients.Length > 0;
        }

        internal static void PublishCrew(StartOfRound round)
        {
            if (Settings.DebugEnabled)
                Plugin.DebugLog($"mixed lobby: orbit pending={deferred.Count}");
            if (deferred.Count == 0) return;
            try
            {
                var roster = round.ClientPlayerList;
                foreach (ulong missing in deferred.Where(id => !roster.ContainsKey(id)).ToArray())
                {
                    deferred.Remove(missing);
                    pendingCosmetics.Remove(missing);
                }
                if (deferred.Count == 0) return;
                var recipients = roster.Keys.Where(id => !LobbyPatches.CanReadRoster(id)).ToArray();
                if (recipients.Length == 0)
                {
                    pendingCosmetics.Clear();
                    deferred.Clear();
                    return;
                }
                var players = round.allPlayerScripts;
                var ids = Enumerable.Repeat(999UL, players.Length).ToArray();
                foreach (var pair in roster) ids[pair.Value] = pair.Key;
                var clock = TimeOfDay.Instance;
                var terminal = UnityEngine.Object.FindFirstObjectByType<Terminal>();
                orbitRecipients = recipients;
                foreach (ulong id in deferred.ToArray())
                {
                    if (!roster.TryGetValue(id, out int slot))
                    {
                        deferred.Remove(id);
                        continue;
                    }
                    // V81 adds one to the pre-join count, which excludes the host.
                    sendRoster.Invoke(round, new object[] { id, roster.Count - 2, ids, slot, terminal.groupCredits,
                        round.currentLevelID, clock.profitQuota, (int)clock.timeUntilDeadline, clock.quotaFulfilled,
                        round.randomMapSeed, round.isChallengeFile });
                    deferred.Remove(id);
                    PublishCosmetics(id, recipients);
                }
                // Clear deferred routing before broadcasting refreshed SteamIDs/names to all clients.
                orbitRecipients = null;
                // Vanilla name resolution requires an initialized Steam Friends interface.
                if (GameNetworkManager.Instance && !GameNetworkManager.Instance.disableSteam)
                    sendNames.Invoke(players[0], new object[] { players.Select(p => p.playerSteamId).ToArray() });
                Plugin.DebugLog($"mixed lobby: published crew to {recipients.Length} vanilla clients in orbit");
            }
            catch (Exception error)
            {
                Plugin.Log.LogError($"mixed lobby: orbit roster sync failed: {error}");
            }
            finally
            {
                orbitRecipients = null;
            }
        }

        // Vanilla listeners cannot filter observers. Silence only game voice capture
        // for this observer, leaving the user's own mute setting intact.
        [HarmonyTranspiler, HarmonyPatch(typeof(DissonanceComms), "Update")]
        private static IEnumerable<CodeInstruction> VoicePolicy(IEnumerable<CodeInstruction> instructions)
        {
            var getter = AccessTools.PropertyGetter(typeof(DissonanceComms), nameof(DissonanceComms.IsMuted));
            int reads = 0;
            foreach (var instruction in instructions)
            {
                yield return instruction;
                if (!instruction.Calls(getter)) continue;
                reads++;
                yield return CodeInstruction.Call(typeof(MixedLobby), nameof(ShouldMute));
            }
            if (reads == 0) throw new InvalidOperationException("Missing V81 voice mute check");
        }

        private static bool ShouldMute(bool muted) => muted || SilenceLocalObserver;
    }
}
