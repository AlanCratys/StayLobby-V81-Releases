using System;
using System.Collections.Generic;
using System.Reflection;
using GameNetcodeStuff;
using HarmonyLib;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

namespace StayLobby
{
    internal static partial class WorldSync
    {
        private static readonly FieldInfo screenOn = AccessTools.Field(typeof(ManualCameraRenderer), "isScreenOn");
        private static bool awaitingRound, receivedPower, initialLightCall, doorsApplied;
        private static bool powered = true;
        private static readonly HashSet<ulong> zoneRecipients = new();
        private static readonly ZoneTracker zones = new();
        private static float nextZoneCheck;

        internal static void ForgetClient(ulong id)
        {
            zoneRecipients.Remove(id);
            sentSerials.Remove(id);
        }

        internal static void ClearRound()
        {
            awaitingRound = receivedPower = initialLightCall = doorsApplied = false;
            powered = true;
            zoneRecipients.Clear();
            sentSerials.Clear();
            receipt.Stop();
            extendedHost = false;
            zones.Clear();
            nextZoneCheck = 0;
        }

        internal static bool Landed(StartOfRound r) => r && r.currentLevel && r.shipHasLanded &&
            !r.inShipPhase && !r.shipIsLeaving && !r.shipLeftAutomatically;

        private static bool LocalObserver()
        {
            var r = StartOfRound.Instance;
            return Landed(r) && !r.IsHost && Spectators.IsObserver(r.thisClientPlayerId);
        }

        // V81 waits for the entrance, sets exit IDs, turns lights off, then rolls
        // starting power six seconds later. Neither step should undo a live snapshot.
        [HarmonyPostfix, HarmonyPatch(typeof(RoundManager), "SetExitIDs")]
        private static void BeforeInitialLights()
        {
            if (!LocalObserver()) return;
            initialLightCall = receivedPower;
            // A late entrance spawn just rerolled locks and terminal codes after
            // the first reply. Refresh only doors, without rewinding live actors.
            if (doorsApplied)
            {
                doorsApplied = false;
                TrySync("refresh doors", () => RequestSnapshot(false));
            }
        }

        [HarmonyPrefix, HarmonyPatch(typeof(RoundManager), "TurnOnAllLights")]
        private static bool TrackPower(RoundManager __instance, bool __0)
        {
            bool initial = initialLightCall;
            initialLightCall = false;
            if (initial && !__0 && LocalObserver()) return false;
            if (__instance.IsHost) powered = __0;
            return true;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(RoundManager), "SetPowerOffAtStart")]
        private static bool AllowStartingPower() => !receivedPower || !LocalObserver();

        [HarmonyPostfix, HarmonyPatch(typeof(PlayerControllerB), "SetSpectatedPlayerEffects")]
        private static void RestoreOutdoorEffect(PlayerControllerB __instance, bool __0)
        {
            // A stationary remote player may never have entered a local reverb trigger.
            if (__0 || !__instance.IsOwner || !LocalObserver()) return;
            var target = __instance.spectatedPlayerScript;
            var t = TimeOfDay.Instance;
            if (!target || target.currentAudioTrigger || !t || t.effects == null) return;
            int index = (int)t.currentLevelWeather;
            if (index >= 0 && index < t.effects.Length && t.effects[index] != null)
                t.effects[index].effectEnabled = !target.isInsideFactory;
        }

        private static bool TrySync(string section, Action action)
        {
            try { action(); return true; }
            catch (Exception e) { Plugin.Log.LogWarning($"round sync {section}: {e}"); return false; }
        }

        internal static void HideOrbitSky(StartOfRound r)
        {
            if (r.currentPlanetPrefab) r.currentPlanetPrefab.SetActive(false);
            if (r.outerSpaceSunAnimator) r.outerSpaceSunAnimator.gameObject.SetActive(false);
        }

        internal static void RestoreMonitors(StartOfRound r)
        {
            TrySync("monitors", () =>
            {
                HideOrbitSky(r);
                if (r.securityCameraScreen) r.securityCameraScreen.overrideCameraForOtherUse = false;
                if (r.insideCameraScreen) r.insideCameraScreen.overrideCameraForOtherUse = false;
                if (r.mapScreen) r.SwitchMapMonitorPurpose(false);
            });
        }

        private static void SendRound(StartOfRound r, NetworkManager net, ulong recipient, bool positions, uint serial)
        {
            var t = TimeOfDay.Instance;
            var rm = RoundManager.Instance;
            var color = t.currentWeatherVariableColor;
            var map = r.mapScreen;
            var s = new RoundSnapshot
            {
                Level = r.currentLevelID, Seed = r.randomMapSeed,
                Global = t.globalTime, Day = t.currentDayTime, Normalized = t.normalizedTimeOfDay,
                Deadline = t.timeUntilDeadline, LeaveAt = t.shipLeaveAutomaticallyTime,
                Votes = t.votesForShipToLeaveEarly, Collected = rm.scrapCollectedInLevel,
                FoundValue = rm.valueOfFoundScrapItems, TotalValue = rm.totalScrapValueInLevel,
                Started = t.currentDayTimeStarted, Moving = t.movingGlobalTimeForward,
                Weather = (int)t.currentLevelWeather, Variable = t.currentWeatherVariable,
                Variable2 = t.currentWeatherVariable2, R = color.r, G = color.g, B = color.b, A = color.a,
                Permanent = rm.powerOffPermanently, Power = powered && !rm.powerOffPermanently,
                ShipLights = r.shipRoomLights && r.shipRoomLights.areLightsOn,
                Screen = map && screenOn?.GetValue(map) is true
            };
            if (r.shipAnimator && r.shipAnimator.isActiveAndEnabled && !r.shipAnimator.IsInTransition(0))
            {
                var state = r.shipAnimator.GetCurrentAnimatorStateInfo(0);
                s.ShipState = state.fullPathHash;
                s.ShipTime = state.loop ? Mathf.Repeat(state.normalizedTime, 1f) : Mathf.Clamp01(state.normalizedTime);
            }
            foreach (var pair in r.ClientPlayerList)
            {
                if (Spectators.IsObserver(pair.Value)) continue;
                var p = r.allPlayerScripts[pair.Value];
                if (map && p && p == map.targetedPlayer) s.RadarClient = pair.Key;
                if (!p || p.isPlayerDead || !p.isPlayerControlled) continue;
                if (positions)
                {
                    var world = p.transform.position;
                    s.Positions.Add(pair.Key, (world.x, world.y, world.z));
                }
                s.Zones[pair.Key] = (byte)((p.isInsideFactory ? 1 : 0) |
                    (p.isInHangarShipRoom ? 2 : 0) | (p.isInElevator ? 4 : 0));
            }
            var bytes = s.Encode();
            using var writer = new FastBufferWriter(bytes.Length + 1 + HeaderSize, Allocator.Temp);
            WriteKind(writer, r, serial, Part.Round, RoundMsg);
            writer.WriteBytesSafe(bytes);
            net.CustomMessagingManager.SendNamedMessage(Channel, recipient, writer, NetworkDelivery.ReliableFragmentedSequenced);
            zoneRecipients.Add(recipient);
            Plugin.DebugLog($"sent round snapshot client={recipient} bytes={bytes.Length} crew={s.Zones.Count} weather={s.Weather} power={s.Power}");
        }

        // Position RPCs carry elevator and hangar state, but not facility entry.
        // Read every living player on the host, including unmodified clients.
        [HarmonyPostfix, HarmonyPatch(typeof(StartOfRound), "LateUpdate")]
        private static void UpdateZones(StartOfRound __instance)
        {
            if (zoneRecipients.Count == 0 || !__instance.IsHost || !Landed(__instance)) return;
            float now = Time.unscaledTime;
            if (now < nextZoneCheck) return;
            nextZoneCheck = now + 0.35f;
            var crew = zones.Current;
            crew.Clear();
            foreach (var pair in __instance.ClientPlayerList)
            {
                if (Spectators.IsObserver(pair.Value)) continue;
                var p = __instance.allPlayerScripts[pair.Value];
                if (p && p.isPlayerControlled && !p.isPlayerDead) crew[pair.Key] = p.isInsideFactory;
            }
            if (crew.Count > byte.MaxValue || !zones.ShouldSend(now)) return;
            try { SendZones(__instance); }
            catch (Exception e) { Plugin.Log.LogWarning($"crew zone sync failed: {e.Message}"); }
        }

        private static void SendZones(StartOfRound r)
        {
            var crew = zones.Current;
            using var writer = new FastBufferWriter(10 + crew.Count * 9, Allocator.Temp);
            writer.WriteValueSafe(ZoneMsg);
            writer.WriteValueSafe(r.currentLevelID);
            writer.WriteValueSafe(r.randomMapSeed);
            writer.WriteValueSafe((byte)crew.Count);
            foreach (var pair in crew)
            {
                writer.WriteValueSafe(pair.Key);
                writer.WriteValueSafe((byte)(pair.Value ? 1 : 0));
            }
            foreach (ulong id in zoneRecipients)
                if (r.ClientPlayerList.TryGetValue(id, out var slot) && Spectators.IsObserver(slot))
                    NetworkManager.Singleton.CustomMessagingManager.SendNamedMessage(Channel, id, writer,
                        NetworkDelivery.ReliableFragmentedSequenced);
        }

        private static void ReceiveZones(FastBufferReader reader)
        {
            var r = StartOfRound.Instance;
            reader.ReadValueSafe(out int level);
            reader.ReadValueSafe(out int seed);
            reader.ReadValueSafe(out byte count);
            if (level != r.currentLevelID || seed != r.randomMapSeed || reader.Length - reader.Position != count * 9) return;
            var local = r.localPlayerController;
            bool refresh = false;
            for (int i = 0; i < count; i++)
            {
                reader.ReadValueSafe(out ulong id);
                reader.ReadValueSafe(out byte flag);
                if (flag > 1 || !r.ClientPlayerList.TryGetValue(id, out int slot) || Spectators.IsObserver(slot)) continue;
                var p = r.allPlayerScripts[slot];
                if (!p || p.IsOwner || p.isPlayerDead || !p.isPlayerControlled || p.isInsideFactory == (flag == 1)) continue;
                p.isInsideFactory = flag == 1;
                refresh |= local && local.spectatedPlayerScript == p;
                Plugin.DebugLog($"observer corrected crew zone slot={slot} inside={p.isInsideFactory}");
            }
            if (refresh) local.SetSpectatedPlayerEffects(false);
        }

        private static bool ReceiveRound(FastBufferReader reader)
        {
            var r = StartOfRound.Instance;
            var t = TimeOfDay.Instance;
            int size = reader.Length - reader.Position;
            if (size <= 0 || size > RoundSnapshot.Limit || !t || !RoundManager.Instance || !r.localPlayerController) return false;
            var bytes = new byte[size];
            reader.ReadBytesSafe(ref bytes, size);
            var s = RoundSnapshot.Decode(bytes);
            if (!s.Matches(r.currentLevelID, r.randomMapSeed))
            {
                Plugin.Log.LogWarning("ignored mismatched round snapshot");
                return false;
            }
            bool initial = awaitingRound;
            awaitingRound = false;
            foreach (var pair in s.Zones)
            {
                if (!r.ClientPlayerList.TryGetValue(pair.Key, out int slot) || Spectators.IsObserver(slot)) continue;
                var p = r.allPlayerScripts[slot];
                // V81's roster populates ClientPlayerList before individual player metadata.
                if (!p || p.IsOwner || p.isPlayerDead) continue;
                bool inside = (pair.Value & 1) != 0;
                Plugin.DebugLog($"observer initial crew zone slot={slot} local={p.isInsideFactory} host={inside}");
                p.isInsideFactory = inside;
                p.isInHangarShipRoom = (pair.Value & 2) != 0;
                p.isInElevator = (pair.Value & 4) != 0;
                // Stationary players may send no movement after the roster spawns them
                // in the ship. Seed V81's parent-local interpolation only on arrival.
                if (!initial || !s.Positions.TryGetValue(pair.Key, out var pos)) continue;
                var parent = p.isInElevator ? r.elevatorTransform : r.playersContainer;
                if (!parent) continue;
                p.transform.SetParent(parent, true);
                p.parentedToElevatorLastFrame = p.isInElevator;
                p.transform.position = new Vector3(pos.x, pos.y, pos.z);
                p.oldPlayerPosition = p.serverPlayerPosition = p.transform.localPosition;
            }

            var manager = RoundManager.Instance;
            manager.scrapCollectedInLevel = s.Collected;
            manager.valueOfFoundScrapItems = s.FoundValue;
            manager.totalScrapValueInLevel = s.TotalValue;
            bool ready = TrySync("weather", () => ApplyWeather(r, t, s));
            ready &= TrySync("facility power", () =>
            {
                var rm = RoundManager.Instance;
                if (receivedPower && powered == s.Power && rm.powerOffPermanently == s.Permanent) return;
                rm.powerOffPermanently = s.Permanent;
                rm.TurnOnAllLights(s.Power);
                powered = s.Power;
                receivedPower = true;
                rm.onPowerSwitch?.Invoke(s.Power);
            });
            ready &= TrySync("ship lights", () =>
            {
                if (r.shipRoomLights && r.shipRoomLights.areLightsOn != s.ShipLights)
                    r.shipRoomLights.SetShipLightsOnLocalClientOnly(s.ShipLights);
            });
            if (initial) TrySync("ship animator", () =>
            {
                var animator = r.shipAnimator;
                if (s.ShipState != 0 && animator && animator.isActiveAndEnabled && animator.HasState(0, s.ShipState))
                    animator.Play(s.ShipState, 0, s.ShipTime);
            });
            TrySync("radar", () => ApplyRadar(r, s));
            if (initial) TrySync("clock event", () => t.onTimeSync?.Invoke());
            Plugin.DebugLog($"applied round snapshot level={s.Level} time={s.Global} weather={s.Weather} power={s.Power} crew={s.Zones.Count} radar={s.RadarClient} shipState={s.ShipState}");
            return ready;
        }

        private static void ApplyRadar(StartOfRound r, RoundSnapshot s)
        {
            var map = r.mapScreen;
            if (!map) return;
            if (screenOn?.GetValue(map) is bool on && on != s.Screen) map.SwitchScreenOn(s.Screen);
            if (r.ClientPlayerList.TryGetValue(s.RadarClient, out int slot) && !Spectators.IsObserver(slot))
            {
                var target = r.allPlayerScripts[slot];
                int index = map.radarTargets.FindIndex(x => x != null && target && x.transform == target.transform);
                if (index >= 0)
                {
                    map.targetTransformIndex = index;
                    map.targetedPlayer = target;
                }
            }
            r.SwitchMapMonitorPurpose(false);
        }

        private static void ApplyWeather(StartOfRound r, TimeOfDay t, RoundSnapshot s)
        {
            t.currentLevel = r.currentLevel;
            t.globalTime = s.Global;
            t.currentDayTime = s.Day;
            t.normalizedTimeOfDay = s.Normalized;
            t.timeUntilDeadline = s.Deadline;
            t.shipLeaveAutomaticallyTime = s.LeaveAt;
            t.votesForShipToLeaveEarly = s.Votes;
            t.currentDayTimeStarted = s.Started;
            t.movingGlobalTimeForward = s.Moving;
            t.currentLevelWeather = r.currentLevel.currentWeather = (LevelWeatherType)s.Weather;
            t.currentWeatherVariable = s.Variable;
            t.currentWeatherVariable2 = s.Variable2;
            t.currentWeatherVariableColor = new Color(s.R, s.G, s.B, s.A);
            var local = r.localPlayerController;
            var target = local.spectatedPlayerScript;
            if (s.Weather >= 0)
            {
                var definitions = r.currentLevel.randomWeathers;
                var definition = definitions == null ? null : Array.Find(definitions, x => x != null && x.weatherType == t.currentLevelWeather);
                if (definition != null) t.SetWeatherBasedOnVariables(definition);
                if (t.effects != null && s.HasWeatherEffect(t.effects.Length))
                {
                    var effect = t.effects[s.Weather];
                    if (effect != null)
                    {
                        effect.effectEnabled = !target || !target.isInsideFactory;
                        if (effect.effectPermanentObject) effect.effectPermanentObject.SetActive(true);
                    }
                }
            }
            if (target) local.SetSpectatedPlayerEffects(false);
        }
    }
}
