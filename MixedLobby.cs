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
        private static readonly MethodInfo sendRoster = AccessTools.Method(typeof(StartOfRound), "OnPlayerConnectedClientRpc");
        private static readonly MethodInfo sendNames = AccessTools.Method(typeof(PlayerControllerB), "SendNewPlayerValuesClientRpc");
        private static ulong[] orbitRecipients;
        internal static bool SilenceLocalObserver { get; set; }

        internal static void Reset()
        {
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

        [HarmonyPrefix, HarmonyPatch(typeof(StartOfRound), "OnClientDisconnectClientRpc")]
        private static bool RouteDisconnect(StartOfRound __instance, ulong __1, ref ClientRpcParams __2)
        {
            if (!__instance.IsHost || !deferred.Remove(__1)) return true;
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
                deferred.RemoveWhere(id => !roster.ContainsKey(id));
                if (deferred.Count == 0) return;
                var recipients = roster.Keys.Where(id => !LobbyPatches.CanReadRoster(id)).ToArray();
                if (recipients.Length == 0)
                {
                    deferred.Clear();
                    return;
                }
                var players = round.allPlayerScripts;
                var ids = Enumerable.Repeat(999UL, players.Length).ToArray();
                foreach (var pair in roster) ids[pair.Value] = pair.Key;
                var clock = TimeOfDay.Instance;
                var terminal = UnityEngine.Object.FindObjectOfType<Terminal>();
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
                }
                // Clear deferred routing before broadcasting refreshed SteamIDs/names to all clients.
                orbitRecipients = null;
                sendNames.Invoke(players[0], new object[] { players.Select(p => p.playerSteamId).ToArray() });
                Plugin.DebugLog($"mixed lobby: published crew to {recipients.Length} vanilla clients in orbit and refreshed names");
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
