using System;
using System.Collections.Generic;
using HarmonyLib;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

namespace StayLobby
{
    internal static partial class WorldSync
    {
        private const int HeaderSize = 13;
        private static readonly SnapshotReceipt receipt = new();
        private static readonly Dictionary<ulong, uint> sentSerials = new();
        private static bool extendedHost;

        private static void WriteHeader(FastBufferWriter w, StartOfRound r, uint serial, Part part)
        {
            w.WriteValueSafe(serial);
            w.WriteValueSafe(r.currentLevelID);
            w.WriteValueSafe(r.randomMapSeed);
            w.WriteValueSafe((byte)part);
        }

        private static void WriteKind(FastBufferWriter w, StartOfRound r, uint serial, Part part, byte legacy)
        {
            w.WriteValueSafe(serial == 0 ? legacy : PartMsg);
            if (serial != 0) WriteHeader(w, r, serial, part);
        }

        private static bool ReadHeader(FastBufferReader reader, out uint serial, out Part part)
        {
            reader.ReadValueSafe(out serial);
            reader.ReadValueSafe(out int level);
            reader.ReadValueSafe(out int seed);
            reader.ReadValueSafe(out byte flags);
            part = (Part)flags;
            var r = StartOfRound.Instance;
            return serial != 0 && Landed(r) && level == r.currentLevelID && seed == r.randomMapSeed;
        }

        [HarmonyPostfix, HarmonyPatch(typeof(StartOfRound), "LateUpdate")]
        private static void CheckReceipt()
        {
            if (!receipt.Active || Time.unscaledTime < receipt.Deadline) return;
            if (!LocalObserver()) { receipt.Stop(); return; }
            if (receipt.Missing != 0 && receipt.Attempts >= 4)
            {
                Plugin.Log.LogWarning($"snapshot incomplete after {receipt.Attempts} attempts: {receipt.Missing}");
                receipt.Stop();
                awaitingRound = false;
                return;
            }
            receipt.Next(Time.unscaledTime);
            TrySync("retry", () => SendRequest(NetworkManager.Singleton));
        }

        private static void ReceivePart(FastBufferReader reader)
        {
            var r = StartOfRound.Instance;
            if (!ReadHeader(reader, out uint serial, out Part part) ||
                !receipt.Accepts(serial, r.currentLevelID, r.randomMapSeed, part)) return;
            extendedHost = true;
            bool complete = part switch
            {
                Part.Round => ReceiveRound(reader),
                Part.Doors => doorsApplied = ApplySnapshot(reader),
                Part.Crew => ApplyCrew(r, reader),
                Part.Scrap => ApplyScrap(reader),
                _ => false
            };
            if (!complete) return;
            receipt.Applied(part, Time.unscaledTime);
            if (receipt.Missing != 0) return;
            using var ack = new FastBufferWriter(1 + HeaderSize, Allocator.Temp);
            ack.WriteValueSafe(ReceiptMsg);
            WriteHeader(ack, r, serial, 0);
            NetworkManager.Singleton.CustomMessagingManager.SendNamedMessage(Channel, NetworkManager.ServerClientId, ack);
            Plugin.DebugLog($"snapshot complete serial={serial} refreshDue={receipt.RefreshDue}");
        }

        private static void SendCrew(StartOfRound r, NetworkManager net, ulong recipient, uint serial)
        {
            var map = r.mapScreen;
            ulong radar = ulong.MaxValue;
            var crew = new List<(ulong id, int health, byte flags)>();
            foreach (var pair in r.ClientPlayerList)
            {
                if (Spectators.IsObserver(pair.Value)) continue;
                var p = r.allPlayerScripts[pair.Value];
                if (map && p && map.targetedPlayer == p) radar = pair.Key;
                if (!p || !p.isPlayerControlled || p.isPlayerDead) continue;
                byte flags = (byte)((p.criticallyInjured ? 1 : 0) | (p.bleedingHeavily ? 2 : 0) |
                    (p.isCrouching ? 4 : 0) | (p.isInsideFactory ? 8 : 0));
                crew.Add((pair.Key, p.health, flags));
            }
            using var w = new FastBufferWriter(24 + crew.Count * 13, Allocator.Temp);
            WriteKind(w, r, serial, Part.Crew, 0);
            w.WriteValueSafe(radar);
            w.WriteValueSafe(map && screenOn?.GetValue(map) is true);
            w.WriteValueSafe(checked((byte)crew.Count));
            foreach (var entry in crew)
            {
                w.WriteValueSafe(entry.id);
                w.WriteValueSafe(entry.health);
                w.WriteValueSafe(entry.flags);
            }
            net.CustomMessagingManager.SendNamedMessage(Channel, recipient, w, NetworkDelivery.ReliableFragmentedSequenced);
        }

        private static bool ApplyCrew(StartOfRound r, FastBufferReader reader)
        {
            reader.ReadValueSafe(out ulong radar);
            reader.ReadValueSafe(out bool screen);
            reader.ReadValueSafe(out byte count);
            if (reader.Length - reader.Position != count * 13) return false;
            int applied = 0;
            for (int i = 0; i < count; i++)
            {
                reader.ReadValueSafe(out ulong id);
                reader.ReadValueSafe(out int health);
                reader.ReadValueSafe(out byte flags);
                if (!r.ClientPlayerList.TryGetValue(id, out int slot) || Spectators.IsObserver(slot)) continue;
                var p = r.allPlayerScripts[slot];
                if (!p || p.IsOwner || p.isPlayerDead || !p.isPlayerControlled) continue;
                p.health = health;
                p.criticallyInjured = (flags & 1) != 0;
                p.bleedingHeavily = (flags & 2) != 0;
                p.isCrouching = (flags & 4) != 0;
                bool inside = (flags & 8) != 0;
                if (inside != p.isInsideFactory)
                {
                    p.isInsideFactory = inside;
                    var local = r.localPlayerController;
                    if (local && local.spectatedPlayerScript == p) local.SetSpectatedPlayerEffects(false);
                }
                applied++;
            }
            ApplyRadar(r, new RoundSnapshot { RadarClient = radar, Screen = screen });
            var map = r.mapScreen;
            bool ready = map && !map.overrideCameraForOtherUse &&
                (radar == ulong.MaxValue || (map.targetedPlayer && map.targetedPlayer.actualClientId == radar));
            Plugin.DebugLog($"crew sync applied={applied}/{count} radar={radar} ready={ready}");
            return applied == count && ready;
        }

        private static void SendScrap(StartOfRound r, NetworkManager net, ulong recipient, uint serial)
        {
            var entries = new List<GrabbableObject>();
            foreach (var item in UnityEngine.Object.FindObjectsByType<GrabbableObject>(FindObjectsSortMode.None))
                if (item && item.itemProperties && item.itemProperties.isScrap && item.IsSpawned &&
                    item.NetworkObject.IsNetworkVisibleTo(recipient)) entries.Add(item);
            if (entries.Count > 5000) throw new InvalidOperationException("Scrap snapshot exceeds 5000 items");
            var rm = RoundManager.Instance;
            using var w = new FastBufferWriter(30 + entries.Count * 12, Allocator.Temp);
            WriteKind(w, r, serial, Part.Scrap, 0);
            w.WriteValueSafe(rm.scrapCollectedInLevel);
            w.WriteValueSafe(rm.valueOfFoundScrapItems);
            w.WriteValueSafe(rm.totalScrapValueInLevel);
            w.WriteValueSafe(entries.Count);
            foreach (var item in entries)
            {
                w.WriteValueSafe(item.NetworkObjectId);
                w.WriteValueSafe(item.scrapValue);
            }
            net.CustomMessagingManager.SendNamedMessage(Channel, recipient, w, NetworkDelivery.ReliableFragmentedSequenced);
        }

        private static bool ApplyScrap(FastBufferReader reader)
        {
            var rm = RoundManager.Instance;
            var spawn = NetworkManager.Singleton.SpawnManager;
            if (!rm || spawn == null) return false;
            reader.ReadValueSafe(out int collected);
            reader.ReadValueSafe(out int found);
            reader.ReadValueSafe(out float total);
            reader.ReadValueSafe(out int count);
            if (!float.IsFinite(total) || count < 0 || count > 5000 || reader.Length - reader.Position != count * 12) return false;
            rm.scrapCollectedInLevel = collected;
            rm.valueOfFoundScrapItems = found;
            rm.totalScrapValueInLevel = total;
            int applied = 0, changed = 0;
            for (int i = 0; i < count; i++)
            {
                reader.ReadValueSafe(out ulong id);
                reader.ReadValueSafe(out int value);
                if (!spawn.SpawnedObjects.TryGetValue(id, out var obj) || !obj ||
                    !obj.TryGetComponent<GrabbableObject>(out var item) || !item.itemProperties || !item.itemProperties.isScrap) continue;
                applied++;
                var node = item.GetComponentInChildren<ScanNodeProperties>();
                if (item.scrapValue == value && (!node || node.scrapValue == value)) continue;
                if (node) item.SetScrapValue(value);
                else item.scrapValue = value;
                changed++;
            }
            Plugin.DebugLog($"scrap sync applied={applied}/{count} corrected={changed} total={total}");
            return applied == count;
        }
    }
}
