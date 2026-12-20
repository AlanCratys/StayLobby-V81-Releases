using System;
using System.Collections;
using System.Collections.Generic;
using HarmonyLib;
using Unity.Netcode;
using UnityEngine;
using Response = Unity.Netcode.NetworkManager.ConnectionApprovalResponse;

namespace StayLobby
{
    [HarmonyPatch]
    internal static class ApprovalTimeout
    {
        private static NetworkConfig adjustedConfig;
        private static int previousTimeout;
        private const int ApprovalWindow = JoinQueue<Response>.Timeout + 5;

        [HarmonyPrefix, HarmonyPatch(typeof(NetworkManager), nameof(NetworkManager.StartHost))]
        private static void PrepareHost(NetworkManager __instance)
        {
            var manager = GameNetworkManager.Instance;
            if (IsQueueHost(manager)) ExtendTimeout(__instance.NetworkConfig);
        }

        [HarmonyPrefix, HarmonyPatch(typeof(NetworkManager), nameof(NetworkManager.StartClient))]
        private static void PrepareClient(NetworkManager __instance)
        {
            if (IsQueueClient(GameNetworkManager.Instance))
                ExtendTimeout(__instance.NetworkConfig);
        }

        private static bool IsQueueHost(GameNetworkManager manager) =>
            manager && !manager.disableSteam && (Settings.EnableQueue.Value ||
                BepInEx.Bootstrap.Chainloader.PluginInfos.ContainsKey(LobbyControlAdapter.Id));

        // The remote host owns the queue, independent of the client's local hosting settings.
        private static bool IsQueueClient(GameNetworkManager manager) =>
            manager && !manager.disableSteam && manager.currentLobby?.GetData(LobbyPatches.ProtocolKey) == LobbyPatches.Protocol;

        private static void ExtendTimeout(NetworkConfig config)
        {
            if (config.ClientConnectionBufferTimeout >= ApprovalWindow) return;
            adjustedConfig = config;
            previousTimeout = config.ClientConnectionBufferTimeout;
            config.ClientConnectionBufferTimeout = ApprovalWindow;
            Plugin.DebugLog($"approval timeout {previousTimeout}->{ApprovalWindow}s");
        }

        [HarmonyPrefix, HarmonyPatch(typeof(GameNetworkManager), "SetInstanceValuesBackToDefault")]
        private static void Restore()
        {
            if (adjustedConfig?.ClientConnectionBufferTimeout == ApprovalWindow)
                adjustedConfig.ClientConnectionBufferTimeout = previousTimeout;
            adjustedConfig = null;
        }
    }

    [HarmonyPatch]
    internal static class StandaloneLobby
    {
        private static readonly JoinQueue<Response> queue = new();
        private static ulong lastDenied;
        private static float nextDenialNotice;
        private static Coroutine admission;
        private static StartOfRound host;

        [HarmonyPrefix, HarmonyPatch(typeof(GameNetworkManager), "SetInstanceValuesBackToDefault")]
        private static void Reset()
        {
            if (host && admission != null) host.StopCoroutine(admission);
            admission = null;
            host = null;
            queue.Clear();
            nextDenialNotice = 0;
        }

        private static bool HasLobby(GameNetworkManager manager) =>
            manager && !manager.disableSteam && manager.currentLobby.HasValue;

        private static int LobbyCapacity(GameNetworkManager manager) =>
            HasLobby(manager) ? manager.currentLobby.Value.MaxMembers : 0;

        [HarmonyFinalizer, HarmonyPriority(Priority.Last)]
        [HarmonyPatch(typeof(GameNetworkManager), "ConnectionApproval")]
        private static void Enqueue(GameNetworkManager __instance, NetworkManager.ConnectionApprovalRequest __0,
            Response __1, Exception __exception)
        {
            ulong id = __0.ClientNetworkId;
            if (__exception != null || !HasLobby(__instance)
                || id == NetworkManager.ServerClientId || __1.Pending) return;
            if (!__1.Approved || !Settings.EnableQueue.Value)
            {
                NotifyHost(__instance, __0, __1, false);
                return;
            }
            var round = StartOfRound.Instance;
            if (!round || !round.IsHost)
            {
                Reject(id, __1, "房间尚未准备好，请稍后再试。");
                return;
            }
            var transition = LobbyPatches.GetTransition(round);
            if (transition != DynamicTransition.None)
            {
                Reject(id, __1, LobbyStatus.DescribeTransition(transition));
                NotifyHost(__instance, __0, __1, false);
                return;
            }
            bool waiting = queue.Busy;
            if (!queue.Enqueue(id, __1, Time.realtimeSinceStartup))
            {
                Reject(id, __1, "加入队列已满，请稍后再试。");
                NotifyHost(__instance, __0, __1, false);
                return;
            }
            __1.Pending = true;
            NotifyHost(__instance, __0, __1, waiting);
            Plugin.DebugLog($"join queued client={id}");
            if (admission == null)
            {
                host = round;
                admission = host.StartCoroutine(AdmitInOrder(host));
            }
        }

        private static void NotifyHost(GameNetworkManager manager, NetworkManager.ConnectionApprovalRequest request,
            Response response, bool waiting)
        {
            if (!manager.currentLobby.HasValue || !Settings.ShowJoinNotifications.Value || !HUDManager.Instance || !StartOfRound.Instance || !StartOfRound.Instance.IsHost) return;
            // A failed name lookup or HUD mod must never interrupt connection approval.
            try
            {
                ulong id = LobbyStatus.NotificationId(request.Payload);
                if (!response.Approved && id != 0)
                {
                    if (lastDenied == id && Time.unscaledTime < nextDenialNotice) return;
                    lastDenied = id;
                    nextDenialNotice = Time.unscaledTime + 3f;
                }
                string name = "一名玩家";
                foreach (var member in manager.currentLobby.Value.Members)
                {
                    if (member.Id.Value != id || string.IsNullOrWhiteSpace(member.Name)) continue;
                    name = member.Name.Replace('<', '＜').Replace('>', '＞').Replace('\n', ' ').Replace('\r', ' ');
                    break;
                }
                bool observer = Spectators.IsReserved(request.ClientNetworkId, response);
                string title = observer ? "观战申请" : "入房申请";
                string action = waiting ? "正在排队" : "正在加入";
                if (!response.Approved) action = "的申请已被拒绝";
                HUDManager.Instance.DisplayTip(title, $"{name} {action}");
                Plugin.DebugLog($"host notice client={request.ClientNetworkId}, approved={response.Approved}, waiting={waiting}, observer={observer}");
            }
            catch (Exception error)
            {
                Plugin.Log.LogWarning($"Join notification failed: {error.Message}");
            }
        }

        private static void Reject(ulong id, Response response, string reason)
        {
            response.Approved = false;
            response.CreatePlayerObject = false;
            response.Reason = reason;
            response.Pending = false;
            Spectators.CancelReservation(id);
            LobbyPatches.ClearClient(id);
        }

        internal static void CancelClient(ulong id) => queue.Remove(id);

        internal static void CancelWaiting(string reason)
        {
            var drained = new List<(ulong Id, Response Request)>();
            queue.DrainWaiting(drained);
            for (int i = 0; i < drained.Count; i++)
            {
                var item = drained[i];
                if (item.Request != null) Reject(item.Id, item.Request, reason);
                else
                {
                    Spectators.CancelReservation(item.Id);
                    LobbyPatches.ClearClient(item.Id);
                }
                Plugin.DebugLog($"cancelled queued join client={item.Id}, reason={reason}");
            }
        }

        [HarmonyPrefix, HarmonyPatch(typeof(StartOfRound), "OnDestroy")]
        private static void StopAdmissions(StartOfRound __instance)
        {
            if (host == __instance) Reset();
        }

        // Only run while requests exist. Roster sync and disconnect release the active slot.
        private static IEnumerator AdmitInOrder(StartOfRound round)
        {
            yield return null;
            while (round && round.IsHost && queue.Busy)
            {
                Process(round);
                yield return new WaitUntil(() => queue.Ready(Time.realtimeSinceStartup));
            }
            admission = null;
            host = null;
        }

        private static void Process(StartOfRound round)
        {
            float now = Time.realtimeSinceStartup;
            if (queue.ActiveExpired(now))
            {
                ulong stalled = queue.Active.Value;
                queue.Remove(stalled);
                Plugin.Log.LogWarning($"join sync timeout client={stalled}");
                if (!round.ClientPlayerList.ContainsKey(stalled))
                {
                    Spectators.CancelReservation(stalled);
                    LobbyPatches.ClearClient(stalled);
                    NetworkManager.Singleton?.DisconnectClient(stalled, "加入同步超时，请重试。");
                }
            }
            if (!queue.TryTake(now, out ulong id, out var response, out bool expired)) return;
            int capacity = LobbyCapacity(GameNetworkManager.Instance);
            var transition = LobbyPatches.GetTransition(round);
            string reason = null;
            if (!response.Approved || !response.Pending)
            {
                queue.Remove(id);
                Spectators.CancelReservation(id);
                return;
            }
            if (expired) reason = "等待加入超时，请重试。";
            else if (capacity <= 0)
                reason = "飞船状态已变化，请稍后重试。";
            else if (transition != DynamicTransition.None)
                reason = LobbyStatus.DescribeTransition(transition);
            else if (round.connectedPlayersAmount + 1 >= Math.Min(capacity, round.allPlayerScripts.Length))
                reason = "Lobby is full!";
            else if (Spectators.IsReserved(id, response) ? !LobbyPatches.CanSpectate(round, id)
                : !round.inShipPhase || LobbyPatches.InRound(round))
                reason = "房间状态已变化，请回到轨道后重试。";
            if (reason != null)
            {
                queue.Remove(id);
                Reject(id, response, reason);
                return;
            }
            response.Pending = false;
            Plugin.DebugLog($"join resumed client={id}");
        }

        internal static void CompleteIfActive(ulong id)
        {
            if (queue.Active != id) return;
            queue.Remove(id);
            Plugin.DebugLog($"join synced via world sync client={id}");
        }

        [HarmonyPostfix, HarmonyPatch(typeof(StartOfRound), "SyncAlreadyHeldObjectsServerRpc")]
        private static void OnRosterSync(StartOfRound __instance, int __0)
        {
            ulong id = unchecked((uint)__0);
            if (!__instance.IsHost || queue.Active != id || !__instance.ClientPlayerList.ContainsKey(id)) return;
            queue.Remove(id);
            Plugin.DebugLog($"join synced client={id}");
        }

        [HarmonyPrefix, HarmonyPatch(typeof(StartOfRound), "OnClientDisconnect")]
        private static void OnDisconnect(ulong __0) => queue.Remove(__0);

        [HarmonyPostfix, HarmonyPatch(typeof(QuickMenuManager), "OpenQuickMenu")]
        private static void ShowInvite(QuickMenuManager __instance)
        {
            if (LobbyPatches.CanInvite) __instance.inviteFriendsTextAlpha.alpha = 1f;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(QuickMenuManager), "InviteFriendsButton")]
        private static bool Invite()
        {
            if (!LobbyPatches.CanInvite) return true;
            GameNetworkManager.Instance.InviteFriendsUI();
            return false;
        }

        [HarmonyPrefix, HarmonyPriority(Priority.First), HarmonyPatch(typeof(StartOfRound), "StartGame")]
        private static bool WaitForQueue(StartOfRound __instance)
        {
            if (!Settings.WaitForSync.Value || !queue.Busy || !__instance.IsHost || !__instance.inShipPhase) return true;
            UnityEngine.Object.FindObjectOfType<StartMatchLever>()?.CancelStartGameClientRpc();
            HUDManager.Instance?.DisplayTip("等待玩家加入", "玩家同步完成后，请重新拉杆。");
            return false;
        }
    }
}
