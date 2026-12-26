using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace StayLobby
{
    internal enum LobbyPhase { Orbit, Landing, Landed, Returning }
    internal enum DynamicTransition { None, Landing, Returning, Travelling, FiredCutscene }

    internal static class LobbyStatus
    {
        internal static bool DebugEnabled(bool lateJoin, bool manual) => lateJoin || manual;

        // V81 Steam payload: version,SteamId[,extension...]. Only used for the local HUD.
        internal static ulong NotificationId(byte[] payload)
        {
            if (payload == null) return 0;
            int start = Array.IndexOf(payload, (byte)',') + 1;
            if (start == 0) return 0;
            int end = Array.IndexOf(payload, (byte)',', start);
            if (end < 0) end = payload.Length;
            if (end - start != 17) return 0;
            var value = System.Text.Encoding.ASCII.GetString(payload, start, end - start);
            return ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out ulong id) ? id : 0;
        }

        internal static bool MuteObserver(bool self, bool listenerDead) => !self && !listenerDead;

        internal static readonly byte[] Marker = System.Text.Encoding.ASCII.GetBytes(",ALAN_SL110");
        internal static readonly byte[] MixedMarker = System.Text.Encoding.ASCII.GetBytes(",ALAN_SLM1");

        internal static bool SupportsJoin(bool enabled, bool compatible, bool hasVanilla, bool allowMixed, bool mixedCapable) =>
            enabled && compatible && (!hasVanilla || (allowMixed && mixedCapable));

        internal static ulong[] ObserverRecipients(IEnumerable<ulong> connected, ulong joining, Func<ulong, bool> canRead) =>
            connected.Where(canRead).Append(joining).Distinct().ToArray();

        // Only sent to a host advertising C1. Strip our complete trailer before V81 parses the request.
        private static readonly byte[] CapTag = System.Text.Encoding.ASCII.GetBytes(",ALAN_SLC1");
        internal static byte[] CapabilityMarker(ulong suits) =>
            System.Text.Encoding.ASCII.GetBytes("," + suits.ToString("X16", CultureInfo.InvariantCulture) + ",ALAN_SLC1");

        internal static bool TakeCapabilities(ref byte[] data, out ulong suits)
        {
            suits = 0;
            int start = (data?.Length ?? 0) - CapTag.Length - 17;
            if (start <= 0 || data[start] != ',' || !data.AsSpan().EndsWith(CapTag) ||
                !ulong.TryParse(System.Text.Encoding.ASCII.GetString(data, start + 1, 16),
                    NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out suits)) return false;
            Array.Resize(ref data, start);
            return true;
        }

        internal static bool TakeMarker(ref byte[] payload, out bool mixed)
        {
            mixed = payload != null && payload.Length > MixedMarker.Length && payload.AsSpan().EndsWith(MixedMarker);
            var marker = mixed ? MixedMarker : Marker;
            if (payload == null || payload.Length <= marker.Length || !payload.AsSpan().EndsWith(marker)) return false;
            Array.Resize(ref payload, payload.Length - marker.Length);
            return true;
        }

        internal const ulong Header = 0x53544C4F42425911UL;
        internal enum Slot : ulong { Empty, Alive, Dead, Observer }

        private const ulong MixedFlag = 1UL << 32;

        internal static ulong[] Pack(ulong[] ids, Slot[] slots, float time, bool mixed = false)
        {
            var packet = new ulong[ids.Length + slots.Length + 2];
            ids.CopyTo(packet, 0);
            packet[ids.Length] = Header;
            packet[ids.Length + 1] = (uint)BitConverter.SingleToInt32Bits(time) | (mixed ? MixedFlag : 0UL);
            for (int index = 0; index < slots.Length; index++) packet[ids.Length + 2 + index] = (ulong)slots[index];
            return packet;
        }

        internal static Slot[] Unpack(ref ulong[] ids, out float time, out bool mixed)
        {
            mixed = false;
            time = 0;
            if (ids == null || ids.Length < 4 || ids.Length % 2 != 0) return null;
            int count = ids.Length / 2 - 1;
            if (ids[count] != Header) return null;
            var slots = new Slot[count];
            for (int index = 0; index < count; index++)
            {
                ulong value = ids[count + 2 + index];
                if (value > (ulong)Slot.Observer) return null;
                slots[index] = (Slot)value;
            }
            time = BitConverter.Int32BitsToSingle((int)ids[count + 1]);
            mixed = (ids[count + 1] & MixedFlag) != 0;
            Array.Resize(ref ids, count);
            return slots;
        }

        internal static bool InRound(LobbyPhase phase) => phase != LobbyPhase.Orbit;

        // Occupied slots include the host, dead crew and late observers, but not queued requests.
        internal static int Occupied(int connectedWithoutHost) => connectedWithoutHost + 1;

        internal static int ReadOccupancy(string value, int capacity) =>
            int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int count)
                && count > 0 && count <= capacity ? count : 0;

        internal const string Protocol = "1.1.0";
        internal static bool KeepClientMembership(bool connected, bool server, string hostProtocol) =>
            connected && !server && hostProtocol == Protocol;

        internal static DynamicTransition ActiveTransition(
            LobbyPhase phase,
            bool inShipPhase,
            bool shipHasLanded,
            bool shipIsLeaving,
            bool shipLeftAutomatically,
            bool beganLoadingNewLevel,
            bool newGameIsLoading,
            bool travellingToNewLevel,
            bool firingCutscene,
            bool suckingOut)
        {
            if (firingCutscene || suckingOut) return DynamicTransition.FiredCutscene;
            if (phase == LobbyPhase.Returning || shipIsLeaving || shipLeftAutomatically) return DynamicTransition.Returning;
            if (phase == LobbyPhase.Landing || beganLoadingNewLevel || newGameIsLoading) return DynamicTransition.Landing;
            if (travellingToNewLevel) return DynamicTransition.Travelling;
            if (phase == LobbyPhase.Orbit && !inShipPhase) return DynamicTransition.Landing;
            if (phase == LobbyPhase.Landed && !shipHasLanded) return DynamicTransition.Returning;
            return DynamicTransition.None;
        }

        internal static string DescribeTransition(DynamicTransition transition) => transition switch
        {
            DynamicTransition.Returning => "飞船正在返回轨道，结算完成后可以加入。",
            DynamicTransition.Travelling => "飞船正在前往新星球，请稍候重试。",
            DynamicTransition.FiredCutscene => "飞船正在执行结算过场，请稍候重试。",
            _ => "飞船正在降落，请等降落完成后重试。"
        };

        internal static int RollbackConnectedPlayers(int connectedPlayers, int rosterCount) =>
            connectedPlayers > rosterCount ? connectedPlayers - 1 : connectedPlayers;

        internal static int ClampJoinTimeout(int seconds) => Math.Clamp(seconds, 10, 120);

        internal const int VanillaShipItemCapacity = 45;
        internal const int DefaultShipItemSaveLimit = 5000;
        internal static int ClampShipItemSaveLimit(int limit) => Math.Clamp(limit, VanillaShipItemCapacity, DefaultShipItemSaveLimit);
        internal static int ResolveShipItemCapacity(int current, int configuredLimit)
        {
            int target = ClampShipItemSaveLimit(configuredLimit);
            return current < target ? target : current;
        }

        private static readonly HashSet<string> SuitIndexConfigKeys = new(StringComparer.OrdinalIgnoreCase)
        {
            "Disabled Suit List",
            "Ignore !less-suits.txt",
            "Unlock All Suits",
            "Max Suits"
        };

        // Normalize More_Suits inputs independent of plugin folder layout (Gale/r2modman/manual)
        // and non-index visual settings (e.g. rack spacing or name suffix).
        internal static ulong ComputeNormalizedSuitManifest(
            IEnumerable<(string RelativePath, long Length)> suitFiles,
            IEnumerable<string> configLines)
        {
            if (suitFiles == null) return 0;
            var normalizedFiles = new SortedDictionary<string, long>(StringComparer.Ordinal);
            foreach (var item in suitFiles)
            {
                if (string.IsNullOrWhiteSpace(item.RelativePath)) continue;
                string key = item.RelativePath.Replace('\\', '/').Trim().TrimStart('/').ToLowerInvariant();
                if (key.StartsWith("./", StringComparison.Ordinal)) key = key.Substring(2);
                if (key.Length == 0) continue;
                normalizedFiles[key] = item.Length;
            }
            if (normalizedFiles.Count == 0) return 0;

            var normalizedConfig = new SortedDictionary<string, string>(StringComparer.Ordinal);
            if (configLines != null)
            {
                foreach (string raw in configLines)
                {
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    string line = raw.Trim();
                    if (line.StartsWith("#", StringComparison.Ordinal) || line.StartsWith("[", StringComparison.Ordinal))
                        continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = line.Substring(0, eq).Trim();
                    if (!SuitIndexConfigKeys.Contains(k)) continue;
                    string v = line.Substring(eq + 1).Trim().ToLowerInvariant();
                    normalizedConfig[k.ToLowerInvariant()] = v;
                }
            }

            var payload = new List<string>(normalizedFiles.Count + normalizedConfig.Count + 2) { "ms-v2" };
            foreach (var kv in normalizedFiles)
                payload.Add(kv.Key + ":" + kv.Value.ToString(CultureInfo.InvariantCulture));
            payload.Add("--");
            foreach (var kv in normalizedConfig)
                payload.Add(kv.Key + "=" + kv.Value);

            using var sha = System.Security.Cryptography.SHA256.Create();
            ulong hash = BitConverter.ToUInt64(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(string.Join("\n", payload))), 0);
            return hash == 0 ? 1UL : hash;
        }

        internal static bool SuitManifestMatches(ulong peer, ulong normalized, ulong legacy) =>
            peer != 0 && ((normalized != 0 && peer == normalized) || (legacy != 0 && peer == legacy));

        internal static ulong SelectSuitManifestForHost(bool hostSupportsNormalized, ulong normalized, ulong legacy) =>
            hostSupportsNormalized ? normalized : legacy;

        internal static string DescribeUnsupportedMoon(string moon, string detail, bool showDetails)
        {
            if (!showDetails) return "当前模组星球暂不支持降落后中途观战，请等飞船返回轨道后加入。";
            string label = string.IsNullOrWhiteSpace(moon) ? "未知" : moon;
            string reason = string.IsNullOrWhiteSpace(detail) ? "模组场景/动态资源包限制" : detail;
            return $"当前模组星球暂不支持降落后中途观战。\n星球：{label}\n原因：{reason}\n请等飞船返回轨道后加入。";
        }

        internal static bool CanSpectate(LobbyPhase phase, bool landed, bool leaving, bool leftAutomatically,
            bool loadingLevel, bool wiped, int living, bool compatible) =>
            phase == LobbyPhase.Landed && landed && !leaving && !leftAutomatically && !loadingLevel && !wiped && living > 0 && compatible;

        internal static int CrewDeaths(int missing, int observers) => Math.Max(0, missing - observers);

        internal static bool CanReplaceDenial(string reason, DynamicTransition transition = DynamicTransition.None) =>
            reason == "Game has already started!"
            || reason == "Ship has already landed!"
            || (transition != DynamicTransition.None && reason == "Lobby has been closed!");

        internal static bool IsLobbyCompatVanillaShielded(string modded, string compatJoinable, string vanillaJoinable) =>
            string.Equals(modded, "true", StringComparison.OrdinalIgnoreCase)
            && string.Equals(compatJoinable, "true", StringComparison.OrdinalIgnoreCase)
            && string.Equals(vanillaJoinable, "false", StringComparison.OrdinalIgnoreCase);

        internal static bool HasLobbyCompatJoinableKey(string modded, string compatJoinable) =>
            string.Equals(modded, "true", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrEmpty(compatJoinable);

        internal static string Describe(LobbyPhase phase, string moon, int living, int total, string clock)
        {
            switch (phase)
            {
                case LobbyPhase.Landed:
                    return $"飞船已降落，暂不可加入。\n星球：{moon}\n存活人数：{living}/{total}\n游戏时间：{clock}\n请等飞船返回轨道。";
                case LobbyPhase.Returning:
                    return "飞船正在返回轨道，结算完成后可以加入。";
                default:
                    return "飞船正在降落，请等降落完成后重试。";
            }
        }

        internal static string Clock(float normalizedTime, int dayHours)
        {
            if (dayHours <= 0 || float.IsNaN(normalizedTime) || float.IsInfinity(normalizedTime))
                return "未知";

            // The V81 HUD starts at 06:00 and caps the display at midnight.
            float elapsed = Math.Clamp(normalizedTime, 0f, 1f) * (60f * dayHours);
            int minutes = (int)Math.Min(elapsed + 360f, 1440f) % 1440;
            return string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}", minutes / 60, minutes % 60);
        }
    }
}
