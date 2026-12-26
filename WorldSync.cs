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
    internal static partial class WorldSync
    {
        private const string Channel = "ALAN_StayLobby.WorldSync.V1";
        private const byte RequestSnapshotMsg = 1;
        private const byte SnapshotMsg = 2;
        private const byte RoundMsg = 3;
        private const byte ZoneMsg = 4;
        private const byte PartMsg = 5;
        private const byte ReceiptMsg = 6;
        private const byte VoiceMsg = 7;
        private const byte OrbitSyncMsg = 8;

        internal static void SyncOrbitJoin(StartOfRound round, int slot, ulong owner)
        {
            if (!round || !round.IsHost || !round.inShipPhase || Spectators.IsObserver(slot)) return;
            StandaloneNetworkHardening.ResetOrbitSlot(round, slot, owner == NetworkManager.ServerClientId);
            try { round.mapScreen?.SyncOrderOfRadarBoostersInList(); }
            catch (Exception e) { Plugin.Log.LogWarning($"orbit radar sync skipped: {e.Message}"); }

            EnsureRegistered();
            var net = NetworkManager.Singleton;
            if (registeredManager == null || net?.CustomMessagingManager == null) return;
            using var writer = new FastBufferWriter(24, Allocator.Temp);
            writer.WriteValueSafe(OrbitSyncMsg);
            writer.WriteValueSafe(slot);
            writer.WriteValueSafe(owner);
            foreach (var id in round.ClientPlayerList.Keys)
            {
                if (id == NetworkManager.ServerClientId || !LobbyPatches.CanReadRoster(id)) continue;
                net.CustomMessagingManager.SendNamedMessage(Channel, id, writer, NetworkDelivery.ReliableSequenced);
            }
            Plugin.DebugLog($"sent orbit join sync slot={slot}, owner={owner}");
        }

        internal static void PublishVoice(StartOfRound round, int slot, ulong owner, string name)
        {
            EnsureRegistered();
            if (!round.IsHost || registeredManager == null || NetworkManager.Singleton?.CustomMessagingManager == null) return;
            using var writer = new FastBufferWriter(160, Allocator.Temp);
            writer.WriteValueSafe(VoiceMsg);
            writer.WriteValueSafe(slot);
            writer.WriteValueSafe(owner);
            writer.WriteValueSafe(new FixedString128Bytes(name));
            foreach (var id in round.ClientPlayerList.Keys)
            {
                if (id == NetworkManager.ServerClientId || id == owner || !LobbyPatches.CanReadVoice(id)) continue;
                NetworkManager.Singleton.CustomMessagingManager.SendNamedMessage(Channel, id, writer, NetworkDelivery.ReliableSequenced);
            }
        }
        private static readonly FieldInfo doorLockOpenedField = AccessTools.Field(typeof(DoorLock), "isDoorOpened");
        private static readonly FieldInfo bigDoorOpenField = AccessTools.Field(typeof(TerminalAccessibleObject), "isDoorOpen");
        private static CustomMessagingManager registeredManager;

        [HarmonyPostfix, HarmonyPatch(typeof(NetworkManager), "Initialize")]
        private static void OnNetworkInit() => EnsureRegistered();

        [HarmonyPostfix, HarmonyPatch(typeof(StartOfRound), "Start")]
        private static void OnRoundStart() => EnsureRegistered();

        [HarmonyPrefix, HarmonyPatch(typeof(GameNetworkManager), "SetInstanceValuesBackToDefault")]
        private static void OnSessionReset() => Reset();

        internal static void EnsureRegistered()
        {
            var messaging = NetworkManager.Singleton?.CustomMessagingManager;
            if (messaging == null || ReferenceEquals(registeredManager, messaging)) return;
            messaging.RegisterNamedMessageHandler(Channel, OnMessage);
            registeredManager = messaging;
            Plugin.DebugLog("world sync channel registered");
        }

        internal static void Reset()
        {
            ClearRound();
            var previous = registeredManager;
            registeredManager = null;
            if (previous == null) return;
            try
            {
                previous.UnregisterNamedMessageHandler(Channel);
            }
            catch
            {
                // NetworkManager may already be tearing down.
            }
        }

        internal static void RequestSnapshot(bool includeRound = true)
        {
            var manager = NetworkManager.Singleton;
            if (manager == null || manager.IsHost || !manager.IsClient) return;
            EnsureRegistered();
            if (registeredManager == null) return;
            if (includeRound)
            {
                var r = StartOfRound.Instance;
                receipt.Start(r.currentLevelID, r.randomMapSeed, Time.unscaledTime);
                awaitingRound = true;
            }
            else if (receipt.Active || extendedHost)
            {
                // SetExitIDs can run while initial packets are in flight.
                if (receipt.Active && (receipt.Missing & Part.Doors) != 0) return;
                var r = StartOfRound.Instance;
                receipt.Start(r.currentLevelID, r.randomMapSeed, Time.unscaledTime,
                    receipt.Missing | (receipt.RefreshDue ? Part.Refresh : Part.Doors));
            }
            SendRequest(manager);
        }

        private static void SendRequest(NetworkManager manager)
        {
            using var writer = new FastBufferWriter(24, Allocator.Temp);
            writer.WriteValueSafe(RequestSnapshotMsg);
            // Legacy hosts ignore trailing bytes. Legacy clients never receive kind 3.
            if (receipt.Active)
            {
                writer.WriteValueSafe(RoundSnapshot.Version);
                writer.WriteValueSafe(RoundSnapshot.WithPositions);
                WriteHeader(writer, StartOfRound.Instance, receipt.Serial, receipt.Missing);
            }
            manager.CustomMessagingManager.SendNamedMessage(Channel, NetworkManager.ServerClientId, writer, NetworkDelivery.ReliableSequenced);
            Plugin.DebugLog($"requested snapshot serial={receipt.Serial} missing={receipt.Missing}");
        }

        private static void OnMessage(ulong senderClientId, FastBufferReader reader)
        {
            try
            {
                if (!reader.TryBeginRead(1)) return;
                reader.ReadValue(out byte kind);
                if (kind == VoiceMsg)
                {
                    if (senderClientId != NetworkManager.ServerClientId || NetworkManager.Singleton.IsServer) return;
                    reader.ReadValueSafe(out int slot);
                    reader.ReadValueSafe(out ulong owner);
                    reader.ReadValueSafe(out FixedString128Bytes name);
                    Spectators.ReceiveVoice(slot, owner, name.ToString());
                }
                else if (kind == OrbitSyncMsg)
                {
                    if (senderClientId != NetworkManager.ServerClientId || NetworkManager.Singleton.IsServer) return;
                    reader.ReadValueSafe(out int slot);
                    reader.ReadValueSafe(out ulong owner);
                    var r = StartOfRound.Instance;
                    if (!r || !r.inShipPhase || Spectators.IsObserver(slot)) return;
                    if (r.ClientPlayerList.TryGetValue(owner, out int current) && current == slot)
                    {
                        bool isLocal = owner == NetworkManager.Singleton.LocalClientId;
                        StandaloneNetworkHardening.ResetOrbitSlot(r, slot, isLocal);
                    }
                    try { r.mapScreen?.SyncOrderOfRadarBoostersInList(); }
                    catch (Exception e) { Plugin.Log.LogWarning($"client orbit radar sync skipped: {e.Message}"); }
                    Plugin.DebugLog($"applied orbit join sync slot={slot}, owner={owner}");
                }
                else if (kind == RequestSnapshotMsg)
                {
                    byte version = 0;
                    if (reader.TryBeginRead(1)) reader.ReadValue(out version);
                    byte extension = 0;
                    if (reader.TryBeginRead(1)) reader.ReadValue(out extension);
                    if (version == RoundSnapshot.Version && extension == RoundSnapshot.WithPositions &&
                        reader.Length - reader.Position == HeaderSize)
                    {
                        if (ReadHeader(reader, out uint serial, out Part parts) && parts != 0 && (parts & ~Part.All) == 0)
                            HandleRequest(senderClientId, version, true, serial, parts);
                    }
                    else HandleRequest(senderClientId, version, extension == RoundSnapshot.WithPositions);
                }
                else if (kind == ReceiptMsg)
                {
                    if (ReadHeader(reader, out uint serial, out Part missing) && sentSerials.TryGetValue(senderClientId, out uint sent)
                        && sent == serial && missing == 0)
                    {
                        sentSerials.Remove(senderClientId);
                        Spectators.RefreshPublishedVoices(StartOfRound.Instance);
                        Plugin.DebugLog($"snapshot confirmed client={senderClientId} serial={serial}");
                    }
                }
                else if (senderClientId == NetworkManager.ServerClientId && LocalObserver())
                {
                    if (kind == PartMsg) ReceivePart(reader);
                    else if (kind == SnapshotMsg && !extendedHost)
                    {
                        receipt.Stop();
                        doorsApplied = ApplySnapshot(reader);
                    }
                    else if (kind == RoundMsg && awaitingRound && !extendedHost)
                    {
                        receipt.Stop();
                        ReceiveRound(reader);
                    }
                    else if (kind == ZoneMsg && !awaitingRound) ReceiveZones(reader);
                }
            }
            catch (Exception error)
            {
                Plugin.Log.LogWarning($"world sync failed: {error.Message}");
            }
        }

        private static void HandleRequest(ulong senderClientId, byte version, bool positions, uint serial = 0, Part parts = Part.Round | Part.Doors)
        {
            var round = StartOfRound.Instance;
            var manager = NetworkManager.Singleton;
            if (!round || !round.IsHost || manager == null ||
                !round.ClientPlayerList.TryGetValue(senderClientId, out int slot)) return;
            if (!Landed(round) || !Spectators.IsObserver(slot)) return;
            StandaloneLobby.CompleteIfActive(senderClientId);
            LobbyControlAdapter.CompleteObserverCheckpoints(senderClientId);
            if (serial != 0) sentSerials[senderClientId] = serial;
            if (version == RoundSnapshot.Version && (parts & Part.Round) != 0)
                TrySync("send round", () => SendRound(round, manager, senderClientId, positions, serial));
            if ((parts & Part.Crew) != 0) TrySync("send crew", () => SendCrew(round, manager, senderClientId, serial));
            if ((parts & Part.Scrap) != 0) TrySync("send scrap", () => SendScrap(round, manager, senderClientId, serial));
            if ((parts & Part.Doors) == 0) return;
            var shipDoor = UnityEngine.Object.FindFirstObjectByType<HangarShipDoor>();
            bool hangarClosed = round.hangarDoorsClosed;
            float doorPower = shipDoor ? shipDoor.doorPower : 1f;

            var allLocks = UnityEngine.Object.FindObjectsByType<DoorLock>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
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

            var allBig = UnityEngine.Object.FindObjectsByType<TerminalAccessibleObject>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
            var bigEntries = new List<(string code, Vector3 pos, bool open)>();
            for (int i = 0; i < allBig.Length; i++)
            {
                var obj = allBig[i];
                if (!obj || !obj.isBigDoor) continue;
                bool open = bigDoorOpenField != null && (bool)bigDoorOpenField.GetValue(obj);
                bigEntries.Add((obj.objectCode ?? string.Empty, obj.transform.position, open));
            }

            int initialCapacity = 64 + lockEntries.Count * 24 + bigEntries.Count * 32;
            using var writer = new FastBufferWriter(initialCapacity, Allocator.Temp, 1048576);
            WriteKind(writer, round, serial, Part.Doors, SnapshotMsg);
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

        private static bool ApplySnapshot(FastBufferReader reader)
        {
            var round = StartOfRound.Instance;
            if (!round || round.IsHost) return false;

            reader.ReadValueSafe(out bool hangarClosed);
            reader.ReadValueSafe(out float doorPower);

            round.hangarDoorsClosed = hangarClosed;
            var shipDoor = UnityEngine.Object.FindFirstObjectByType<HangarShipDoor>();
            if (shipDoor)
            {
                shipDoor.doorPower = doorPower;
                if (shipDoor.shipDoorsAnimator) shipDoor.shipDoorsAnimator.SetBool("Closed", hangarClosed);
            }

            reader.ReadValueSafe(out int lockCount);
            var localLocks = UnityEngine.Object.FindObjectsByType<DoorLock>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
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

                if (doorLockOpenedField?.GetValue(target) is bool current && current == isOpened && doorsApplied)
                {
                    appliedLocks++;
                    continue;
                }
                target.SetDoorAsOpen(isOpened);
                var trigger = target.GetComponent<AnimatedObjectTrigger>()
                    ?? target.GetComponentInParent<AnimatedObjectTrigger>()
                    ?? target.GetComponentInChildren<AnimatedObjectTrigger>();
                if (trigger) trigger.SetBoolOnClientOnly(isOpened);
                appliedLocks++;
            }

            reader.ReadValueSafe(out int bigCount);
            var localBig = UnityEngine.Object.FindObjectsByType<TerminalAccessibleObject>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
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

                // Codes are randomized locally during generation and can repeat.
                var target = FindNearestBigDoor(localBig, pos, 0.5f);
                if (!target && !string.IsNullOrEmpty(code)) bigByCode.TryGetValue(code, out target);
                if (!target) continue;

                // Pure local update; never call SetDoorLocalClient which sends a ServerRpc.
                var codes = RoundManager.Instance.possibleCodesForBigDoors;
                int index = codes == null ? -1 : Array.IndexOf(codes, code);
                if (target.objectCode != code && index >= 0) target.SetCodeTo(index);
                if (bigDoorOpenField == null || (bool)bigDoorOpenField.GetValue(target) != isOpen)
                    target.SetDoorOpen(isOpen);
                appliedBig++;
            }

            Plugin.DebugLog($"world sync applied: shipClosed={hangarClosed}, doorLocks={appliedLocks}/{lockCount}, bigDoors={appliedBig}/{bigCount}");
            return appliedLocks == lockCount && appliedBig == bigCount && shipDoor;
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
