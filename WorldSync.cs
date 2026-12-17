using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

namespace StayLobby
{
    [HarmonyPatch]
    internal static class WorldSync
    {
        private const string Channel = "ALAN_StayLobby.WorldSync.V1";
        private const byte RequestSnapshotMsg = 1;
        private const byte SnapshotMsg = 2;
        private static readonly FieldInfo doorLockOpenedField = AccessTools.Field(typeof(DoorLock), "isDoorOpened");
        private static readonly FieldInfo bigDoorOpenField = AccessTools.Field(typeof(TerminalAccessibleObject), "isDoorOpen");
        private static bool registered;

        [HarmonyPostfix, HarmonyPatch(typeof(StartOfRound), "Start")]
        private static void OnRoundStart() => EnsureRegistered();

        internal static void EnsureRegistered()
        {
            if (registered) return;
            var messaging = NetworkManager.Singleton?.CustomMessagingManager;
            if (messaging == null) return;
            messaging.RegisterNamedMessageHandler(Channel, OnMessage);
            registered = true;
            Plugin.DebugLog("world sync channel registered");
        }

        internal static void Reset()
        {
            if (!registered) return;
            try
            {
                NetworkManager.Singleton?.CustomMessagingManager?.UnregisterNamedMessageHandler(Channel);
            }
            catch
            {
                // NetworkManager may already be tearing down.
            }
            registered = false;
        }

        internal static void RequestSnapshot()
        {
            var manager = NetworkManager.Singleton;
            if (manager == null || manager.IsHost || !manager.IsClient) return;
            EnsureRegistered();
            if (!registered) return;
            using var writer = new FastBufferWriter(4, Allocator.Temp);
            writer.WriteValueSafe(RequestSnapshotMsg);
            manager.CustomMessagingManager.SendNamedMessage(Channel, NetworkManager.ServerClientId, writer, NetworkDelivery.ReliableSequenced);
            Plugin.DebugLog("requested world door snapshot from host");
        }

        private static void OnMessage(ulong senderClientId, FastBufferReader reader)
        {
            try
            {
                if (!reader.TryBeginRead(1)) return;
                reader.ReadValue(out byte kind);
                if (kind == RequestSnapshotMsg) HandleRequest(senderClientId);
                else if (kind == SnapshotMsg && senderClientId == NetworkManager.ServerClientId) ApplySnapshot(reader);
            }
            catch (Exception error)
            {
                Plugin.Log.LogWarning($"world sync failed: {error.Message}");
            }
        }

        private static void HandleRequest(ulong senderClientId)
        {
            var round = StartOfRound.Instance;
            var manager = NetworkManager.Singleton;
            if (!round || !round.IsHost || manager == null || !round.ClientPlayerList.ContainsKey(senderClientId)) return;
            StandaloneLobby.CompleteIfActive(senderClientId);
            if (round.shipIsLeaving || round.inShipPhase) return;

            var shipDoor = UnityEngine.Object.FindObjectOfType<HangarShipDoor>();
            bool hangarClosed = round.hangarDoorsClosed;
            float doorPower = shipDoor ? shipDoor.doorPower : 1f;

            var allLocks = UnityEngine.Object.FindObjectsOfType<DoorLock>();
            var lockEntries = new List<(ulong netId, Vector3 pos, byte flags)>(allLocks.Length);
            for (int i = 0; i < allLocks.Length; i++)
            {
                var door = allLocks[i];
                if (!door) continue;
                ulong netId = door.NetworkObject ? door.NetworkObjectId : 0UL;
                bool opened = doorLockOpenedField != null && (bool)doorLockOpenedField.GetValue(door);
                byte flags = (byte)((door.isLocked ? 1 : 0) | (opened ? 2 : 0));
                lockEntries.Add((netId, door.transform.position, flags));
            }

            var allBig = UnityEngine.Object.FindObjectsOfType<TerminalAccessibleObject>();
            var bigEntries = new List<(string code, Vector3 pos, bool open)>();
            for (int i = 0; i < allBig.Length; i++)
            {
                var obj = allBig[i];
                if (!obj || !obj.isBigDoor) continue;
                bool open = bigDoorOpenField != null && (bool)bigDoorOpenField.GetValue(obj);
                bigEntries.Add((obj.objectCode ?? string.Empty, obj.transform.position, open));
            }

            int initialCapacity = 64 + lockEntries.Count * 24 + bigEntries.Count * 32;
            using var writer = new FastBufferWriter(initialCapacity, Allocator.Temp, 65536);
            writer.WriteValueSafe(SnapshotMsg);
            writer.WriteValueSafe(hangarClosed);
            writer.WriteValueSafe(doorPower);

            writer.WriteValueSafe(lockEntries.Count);
            for (int i = 0; i < lockEntries.Count; i++)
            {
                var item = lockEntries[i];
                writer.WriteValueSafe(item.netId);
                writer.WriteValueSafe(item.pos);
                writer.WriteValueSafe(item.flags);
            }

            writer.WriteValueSafe(bigEntries.Count);
            for (int i = 0; i < bigEntries.Count; i++)
            {
                var item = bigEntries[i];
                writer.WriteValueSafe(item.code);
                writer.WriteValueSafe(item.pos);
                writer.WriteValueSafe(item.open);
            }

            manager.CustomMessagingManager.SendNamedMessage(Channel, senderClientId, writer, NetworkDelivery.ReliableFragmentedSequenced);
            Plugin.DebugLog($"sent world door snapshot to client={senderClientId}: shipClosed={hangarClosed}, doorLocks={lockEntries.Count}, bigDoors={bigEntries.Count}");
        }

        private static void ApplySnapshot(FastBufferReader reader)
        {
            var round = StartOfRound.Instance;
            if (!round || round.IsHost) return;

            reader.ReadValueSafe(out bool hangarClosed);
            reader.ReadValueSafe(out float doorPower);

            round.hangarDoorsClosed = hangarClosed;
            var shipDoor = UnityEngine.Object.FindObjectOfType<HangarShipDoor>();
            if (shipDoor)
            {
                shipDoor.doorPower = doorPower;
                if (shipDoor.shipDoorsAnimator) shipDoor.shipDoorsAnimator.SetBool("Closed", hangarClosed);
            }

            reader.ReadValueSafe(out int lockCount);
            var localLocks = UnityEngine.Object.FindObjectsOfType<DoorLock>();
            var lockByNetId = new Dictionary<ulong, DoorLock>(localLocks.Length);
            for (int i = 0; i < localLocks.Length; i++)
            {
                var door = localLocks[i];
                if (door && door.NetworkObject && door.NetworkObjectId != 0)
                    lockByNetId[door.NetworkObjectId] = door;
            }

            int appliedLocks = 0;
            for (int i = 0; i < lockCount; i++)
            {
                reader.ReadValueSafe(out ulong netId);
                reader.ReadValueSafe(out Vector3 pos);
                reader.ReadValueSafe(out byte flags);
                bool isLocked = (flags & 1) != 0;
                bool isOpened = (flags & 2) != 0;

                DoorLock target = null;
                if (netId != 0) lockByNetId.TryGetValue(netId, out target);
                if (!target) target = FindNearestDoorLock(localLocks, pos, 0.5f);
                if (!target) continue;

                if (!isLocked && target.isLocked)
                {
                    target.UnlockDoor();
                    if (target.doorLockSFX) target.doorLockSFX.Stop();
                }
                else if (isLocked && !target.isLocked)
                {
                    target.LockDoor();
                }

                target.SetDoorAsOpen(isOpened);
                var trigger = target.GetComponent<AnimatedObjectTrigger>()
                    ?? target.GetComponentInParent<AnimatedObjectTrigger>()
                    ?? target.GetComponentInChildren<AnimatedObjectTrigger>();
                if (trigger) trigger.SetBoolOnClientOnly(isOpened);
                appliedLocks++;
            }

            reader.ReadValueSafe(out int bigCount);
            var localBig = UnityEngine.Object.FindObjectsOfType<TerminalAccessibleObject>();
            var bigByCode = new Dictionary<string, TerminalAccessibleObject>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < localBig.Length; i++)
            {
                var obj = localBig[i];
                if (obj && obj.isBigDoor && !string.IsNullOrEmpty(obj.objectCode))
                    bigByCode[obj.objectCode] = obj;
            }

            int appliedBig = 0;
            for (int i = 0; i < bigCount; i++)
            {
                reader.ReadValueSafe(out string code);
                reader.ReadValueSafe(out Vector3 pos);
                reader.ReadValueSafe(out bool isOpen);

                TerminalAccessibleObject target = null;
                if (!string.IsNullOrEmpty(code)) bigByCode.TryGetValue(code, out target);
                if (!target) target = FindNearestBigDoor(localBig, pos, 0.5f);
                if (!target) continue;

                // Pure local update; never call SetDoorLocalClient which sends a ServerRpc.
                target.SetDoorOpen(isOpen);
                appliedBig++;
            }

            Plugin.DebugLog($"world sync applied: shipClosed={hangarClosed}, doorLocks={appliedLocks}/{lockCount}, bigDoors={appliedBig}/{bigCount}");
        }

        private static DoorLock FindNearestDoorLock(DoorLock[] doors, Vector3 pos, float maxDist)
        {
            float bestSq = maxDist * maxDist;
            DoorLock best = null;
            for (int i = 0; i < doors.Length; i++)
            {
                var door = doors[i];
                if (!door) continue;
                float sq = (door.transform.position - pos).sqrMagnitude;
                if (sq <= bestSq)
                {
                    bestSq = sq;
                    best = door;
                }
            }
            return best;
        }

        private static TerminalAccessibleObject FindNearestBigDoor(TerminalAccessibleObject[] doors, Vector3 pos, float maxDist)
        {
            float bestSq = maxDist * maxDist;
            TerminalAccessibleObject best = null;
            for (int i = 0; i < doors.Length; i++)
            {
                var door = doors[i];
                if (!door || !door.isBigDoor) continue;
                float sq = (door.transform.position - pos).sqrMagnitude;
                if (sq <= bestSq)
                {
                    bestSq = sq;
                    best = door;
                }
            }
            return best;
        }
    }
}
