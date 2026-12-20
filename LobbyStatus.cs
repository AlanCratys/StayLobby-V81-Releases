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

        internal static bool CanSpectate(LobbyPhase phase, bool landed, bool leaving, bool leftAutomatically,
            bool loadingLevel, bool wiped, int living, bool compatible) =>
            phase == LobbyPhase.Landed && landed && !leaving && !leftAutomatically && !loadingLevel && !wiped && living > 0 && compatible;

        internal static int CrewDeaths(int missing, int observers) => Math.Max(0, missing - observers);

        internal static bool CanReplaceDenial(string reason) =>
            reason == "Game has already started!" || reason == "Ship has already landed!";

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
