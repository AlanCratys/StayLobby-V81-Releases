using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Unity.Netcode;

namespace StayLobby
{
    internal static class LobbyControlAdapter
    {
        internal const string Id = "mattymatty.LobbyControl";
        private static FieldInfo queue;
        private static MethodInfo connection;

        internal static void Install(Harmony harmony)
        {
            var type = AccessTools.TypeByName("LobbyControl.Patches.JoinQueuePatches");
            queue = AccessTools.Field(type, "ConnectionQueue");
            if (queue == null || !queue.IsStatic || !queue.FieldType.IsGenericType
                || queue.FieldType.GetGenericTypeDefinition() != typeof(ConcurrentQueue<>))
                throw new InvalidOperationException("Unsupported LobbyControl queue layout");
            var entry = queue.FieldType.GetGenericArguments()[0];
            connection = AccessTools.PropertyGetter(entry, "UnityConnection");
            if (connection?.ReturnType != typeof((NetworkManager.ConnectionApprovalRequest, NetworkManager.ConnectionApprovalResponse)?))
                throw new InvalidOperationException("Unsupported LobbyControl queue entry");
            var approval = AccessTools.Method(AccessTools.TypeByName("LobbyControl.Patches.LateJoinPatches"), "HandleLateJoin");
            if (approval == null || approval.GetParameters().Length != 3
                || approval.GetParameters()[1].ParameterType != typeof(NetworkManager.ConnectionApprovalRequest))
                throw new InvalidOperationException("Unsupported LobbyControl approval signature");
            harmony.Patch(approval, transpiler: new HarmonyMethod(typeof(LobbyControlAdapter), nameof(ExtendRoundCheck)));
            harmony.Patch(AccessTools.Method(type, "ProcessConnectionQueue"),
                transpiler: new HarmonyMethod(typeof(LobbyControlAdapter), nameof(ExtendRoundCheck)));
        }

        // LobbyControl evaluates this flag again in LateUpdate, after approval has finished.
        private static IEnumerable<CodeInstruction> ExtendRoundCheck(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            var code = instructions.ToList();
            var gate = AccessTools.Field(AccessTools.TypeByName("LobbyControl.Patches.LateJoinPatches"), "_allowNewConnection");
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
