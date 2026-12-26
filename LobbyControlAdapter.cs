using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Bootstrap;
using HarmonyLib;
using Unity.Netcode;

namespace StayLobby
{
    internal static class LobbyControlAdapter
    {
        internal const string Id = "mattymatty.LobbyControl";
        private static FieldInfo queue;
        private static MethodInfo connection;
        private static Type lateJoinType;
        private static MethodInfo connectingClientGetter;
        private static MethodInfo checkpointSetMethod;
        private static FieldInfo syncHeldCheckpoint;
        private static FieldInfo sendValuesCheckpoint;
        private static FieldInfo syncLevelsCheckpoint;

        private static Type ResolveType(Assembly asm, string fullName) =>
            asm?.GetType(fullName, throwOnError: false) ?? AccessTools.TypeByName(fullName);

        internal static void Install(Harmony harmony)
        {
            Assembly lobbyAsm = Chainloader.PluginInfos.TryGetValue(Id, out var info) && info?.Instance != null
                ? info.Instance.GetType().Assembly
                : null;
            var type = ResolveType(lobbyAsm, "LobbyControl.Patches.JoinQueuePatches");
            queue = AccessTools.Field(type, "ConnectionQueue");
            if (queue == null || !queue.IsStatic || !queue.FieldType.IsGenericType
                || queue.FieldType.GetGenericTypeDefinition() != typeof(ConcurrentQueue<>))
                throw new InvalidOperationException("Unsupported LobbyControl queue layout");
            var entry = queue.FieldType.GetGenericArguments()[0];
            connection = AccessTools.PropertyGetter(entry, "UnityConnection");
            if (connection?.ReturnType != typeof((NetworkManager.ConnectionApprovalRequest, NetworkManager.ConnectionApprovalResponse)?))
                throw new InvalidOperationException("Unsupported LobbyControl queue entry");
            lateJoinType = ResolveType(lobbyAsm, "LobbyControl.Patches.LateJoinPatches");
            var approval = AccessTools.Method(lateJoinType, "HandleLateJoin");
            if (approval == null || approval.GetParameters().Length != 3
                || approval.GetParameters()[1].ParameterType != typeof(NetworkManager.ConnectionApprovalRequest))
                throw new InvalidOperationException("Unsupported LobbyControl approval signature");
            harmony.Patch(approval, transpiler: new HarmonyMethod(typeof(LobbyControlAdapter), nameof(ExtendRoundCheck)));
            harmony.Patch(AccessTools.Method(type, "ProcessConnectionQueue"),
                transpiler: new HarmonyMethod(typeof(LobbyControlAdapter), nameof(ExtendRoundCheck)));
            InstallCheckpointBridge(harmony, type);
        }

        // LobbyControl 2.6.0 only hooks 2-arg HUDManager.SyncAllPlayerLevelsServerRpc(int, int),
        // while V81 SyncShipUnlockablesClientRpc invokes 0-arg SyncAllPlayerLevelsServerRpc().
        // Bridge V81's 0-arg RPC handler and observer WorldSync receipts to LobbyControl's checkpoints.
        private static void InstallCheckpointBridge(Harmony harmony, Type joinQueueType)
        {
            try
            {
                connectingClientGetter = AccessTools.PropertyGetter(joinQueueType, "ConnectingClient");
                syncHeldCheckpoint = AccessTools.Field(joinQueueType, "_syncAlreadyHeldObjectsCheckpoint");
                sendValuesCheckpoint = AccessTools.Field(joinQueueType, "_sendNewPlayerValuesCheckpoint");
                syncLevelsCheckpoint = AccessTools.Field(joinQueueType, "_syncAllPlayerLevelsCheckpoint");
                checkpointSetMethod = syncLevelsCheckpoint != null
                    ? AccessTools.Method(syncLevelsCheckpoint.FieldType, "Set", new[] { typeof(ulong) })
                    : null;
                if (syncLevelsCheckpoint == null || checkpointSetMethod == null) return;
                var zeroArgLevels = AccessTools.DeclaredMethod(typeof(HUDManager), "__rpc_handler_2352591293");
                if (zeroArgLevels == null) return;
                harmony.Patch(zeroArgLevels,
                    postfix: new HarmonyMethod(typeof(LobbyControlAdapter), nameof(OnZeroArgPlayerLevelsRpc)));
                Plugin.DebugLog("LobbyControl V81 0-arg SyncAllPlayerLevels checkpoint bridge active");
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Optional LobbyControl checkpoint bridge unavailable: {e.Message}");
            }
        }

        private static void OnZeroArgPlayerLevelsRpc(NetworkBehaviour __0, __RpcParams __2)
        {
            if (!__0 || !__0.IsServer || connectingClientGetter?.Invoke(null, null) == null) return;
            TrySetCheckpoint(syncLevelsCheckpoint, __2.Server.Receive.SenderClientId);
        }

        internal static void CompleteObserverCheckpoints(ulong clientId)
        {
            if (checkpointSetMethod == null || connectingClientGetter?.Invoke(null, null) == null) return;
            TrySetCheckpoint(syncHeldCheckpoint, clientId);
            TrySetCheckpoint(sendValuesCheckpoint, clientId);
            TrySetCheckpoint(syncLevelsCheckpoint, clientId);
        }

        private static void TrySetCheckpoint(FieldInfo field, ulong clientId)
        {
            if (field == null || checkpointSetMethod == null) return;
            try
            {
                object checkpoint = field.GetValue(null);
                if (checkpoint != null)
                    checkpointSetMethod.Invoke(checkpoint, new object[] { clientId });
            }
            catch (Exception e)
            {
                Plugin.DebugLog($"LobbyControl checkpoint bridge skipped ({field.Name}): {e.Message}");
            }
        }

        // LobbyControl evaluates this flag again in LateUpdate, after approval has finished.
        private static IEnumerable<CodeInstruction> ExtendRoundCheck(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            var code = instructions.ToList();
            var gate = AccessTools.Field(lateJoinType ?? AccessTools.TypeByName("LobbyControl.Patches.LateJoinPatches"), "_allowNewConnection");
            if (gate?.FieldType != typeof(bool) || code.Count(i => i.LoadsField(gate)) != 1)
                throw new InvalidOperationException("Unexpected LobbyControl landing check");
            int index = code.FindIndex(i => i.LoadsField(gate));
            // Evaluate the individual request without changing the shared admission flag.
            if (original.Name == "HandleLateJoin")
            {
                code.Insert(index + 1, new CodeInstruction(OpCodes.Ldarg_1));
                code.Insert(index + 2, CodeInstruction.Call(typeof(LobbyControlAdapter), nameof(AllowRequest)));
                return code;
            }
            var check = AccessTools.Method(typeof(LobbyControlAdapter), nameof(AllowHead)).MakeGenericMethod(queue.FieldType.GetGenericArguments());
            code.Insert(index + 1, new CodeInstruction(OpCodes.Ldsfld, queue));
            code.Insert(index + 2, new CodeInstruction(OpCodes.Call, check));
            return code;
        }

        private static bool AllowRequest(bool open, NetworkManager.ConnectionApprovalRequest request) =>
            !LobbyPatches.IsTransitioning(StartOfRound.Instance)
            && (open || LobbyPatches.CanSpectate(StartOfRound.Instance, request.ClientNetworkId));

        private static bool AllowHead<T>(bool open, ConcurrentQueue<T> requests)
        {
            if (LobbyPatches.IsTransitioning(StartOfRound.Instance)) return false;
            return open || (ReservedHead(requests) is ulong id && LobbyPatches.CanSpectate(StartOfRound.Instance, id));
        }

        private static ulong? ReservedHead<T>(ConcurrentQueue<T> requests)
        {
            if (!Spectators.HasPending || !requests.TryPeek(out var head)) return null;
            if (!(connection.Invoke(head, null) is ValueTuple<NetworkManager.ConnectionApprovalRequest,
                NetworkManager.ConnectionApprovalResponse> ticket)) return null;
            ulong id = ticket.Item1.ClientNetworkId;
            return ticket.Item2.Approved && ticket.Item2.Pending && Spectators.IsReserved(id, ticket.Item2)
                ? id : null;
        }

        internal static bool OwnsApproval() =>
            Harmony.GetPatchInfo(AccessTools.Method(typeof(GameNetworkManager), "ConnectionApproval"))
                ?.Transpilers.Any(patch => patch.owner == Id) == true;

    }
}
