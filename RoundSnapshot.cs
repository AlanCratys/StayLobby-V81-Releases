using System;
using System.Collections.Generic;
using System.IO;

namespace StayLobby
{
    [Flags]
    internal enum Part : byte
    {
        Round = 1, Doors = 2, Crew = 4, Scrap = 8,
        Refresh = Doors | Crew | Scrap, All = Round | Refresh
    }

    // Client-driven receipt. Every request has a new serial, including a
    // retry, so older packets cannot replace a later local correction.
    internal sealed class SnapshotReceipt
    {
        internal uint Serial { get; private set; }
        internal Part Missing { get; private set; }
        internal bool Active { get; private set; }
        internal bool RefreshDue { get; private set; }
        internal int Attempts { get; private set; }
        internal float Deadline { get; private set; }
        private int level, seed;

        internal void Start(int moon, int mapSeed, float now, Part parts = Part.All)
        {
            level = moon;
            seed = mapSeed;
            Active = true;
            Missing = parts;
            RefreshDue = parts == Part.All;
            Attempts = 0;
            Next(now);
        }

        internal void Next(float now)
        {
            if (Missing == 0 && RefreshDue)
            {
                RefreshDue = false;
                Missing = Part.Refresh;
                Attempts = 0;
            }
            if (++Serial == 0) Serial++;
            Deadline = now + 2f + Attempts++;
        }

        internal bool Accepts(uint serial, int moon, int mapSeed, Part part) =>
            Active && serial == Serial && moon == level && mapSeed == seed &&
            (part == Part.Round || part == Part.Doors || part == Part.Crew || part == Part.Scrap) &&
            (Missing & part) != 0;

        internal void Applied(Part part, float now)
        {
            Missing &= ~part;
            if (Missing != 0) return;
            if (RefreshDue) Deadline = now + 1.5f;
            else Stop();
        }

        internal void Stop()
        {
            Active = RefreshDue = false;
            Missing = 0;
        }
    }

    // Reuse the two tables between samples. Stationary crew still need a slow
    // refresh if the observer missed a portal event or loaded the roster late.
    internal sealed class ZoneTracker
    {
        internal readonly Dictionary<ulong, bool> Current = new();
        private readonly Dictionary<ulong, bool> sent = new();
        private float refreshAt;

        internal bool ShouldSend(float now)
        {
            if (Current.Count == 0) { sent.Clear(); return false; }
            bool changed = now >= refreshAt || sent.Count != Current.Count;
            if (!changed)
                foreach (var entry in Current)
                    if (!sent.TryGetValue(entry.Key, out bool inside) || inside != entry.Value)
                    {
                        changed = true;
                        break;
                    }
            if (!changed) return false;
            sent.Clear();
            foreach (var entry in Current) sent.Add(entry.Key, entry.Value);
            refreshAt = now + 4f;
            return true;
        }

        internal void Clear()
        {
            Current.Clear();
            sent.Clear();
            refreshAt = 0;
        }
    }

    // Explicit wire layout, independent of Unity object references and local player order.
    internal sealed class RoundSnapshot
    {
        internal const byte Version = 1;
        internal const byte WithPositions = 2;
        internal const int Limit = 96 + 255 * 21;
        internal readonly Dictionary<ulong, (float x, float y, float z)> Positions = new();
        internal int Level, Seed, Weather, ShipState;
        internal int Votes, Collected, FoundValue;
        internal float TotalValue;
        internal float Global, Day, Normalized, Deadline, LeaveAt, Variable, Variable2, R, G, B, A, ShipTime;
        internal bool Started, Moving, Power, Permanent, ShipLights, Screen;
        internal ulong RadarClient = ulong.MaxValue;
        internal readonly Dictionary<ulong, byte> Zones = new();

        internal byte[] Encode()
        {
            using var stream = new MemoryStream();
            using var w = new BinaryWriter(stream);
            bool positioned = Positions.Count != 0;
            w.Write(positioned ? WithPositions : Version);
            w.Write(Level); w.Write(Seed); w.Write(Weather); w.Write(ShipState);
            w.Write(Votes); w.Write(Collected); w.Write(FoundValue); w.Write(TotalValue);
            w.Write(Global); w.Write(Day); w.Write(Normalized); w.Write(Deadline); w.Write(LeaveAt);
            w.Write(Variable); w.Write(Variable2); w.Write(R); w.Write(G); w.Write(B); w.Write(A);
            w.Write(ShipTime);
            w.Write(Started); w.Write(Moving); w.Write(Power); w.Write(Permanent);
            w.Write(ShipLights); w.Write(Screen); w.Write(RadarClient);
            w.Write(checked((byte)Zones.Count));
            foreach (var pair in Zones)
            {
                w.Write(pair.Key); w.Write(pair.Value);
                if (!positioned) continue;
                var pos = Positions[pair.Key];
                w.Write(pos.x); w.Write(pos.y); w.Write(pos.z);
            }
            return stream.ToArray();
        }

        internal static RoundSnapshot Decode(byte[] data)
        {
            if (data.Length > Limit) throw new InvalidDataException("Oversized round snapshot");
            using var stream = new MemoryStream(data);
            using var r = new BinaryReader(stream);
            byte version = r.ReadByte();
            if (version != Version && version != WithPositions) throw new InvalidDataException("Unknown round snapshot");
            float Number()
            {
                var value = r.ReadSingle();
                if (!float.IsFinite(value)) throw new InvalidDataException("Invalid round value");
                return value;
            }
            var state = new RoundSnapshot
            {
                Level = r.ReadInt32(), Seed = r.ReadInt32(), Weather = r.ReadInt32(), ShipState = r.ReadInt32(),
                Votes = r.ReadInt32(), Collected = r.ReadInt32(), FoundValue = r.ReadInt32(), TotalValue = Number(),
                Global = Number(), Day = Number(), Normalized = Number(), Deadline = Number(), LeaveAt = Number(),
                Variable = Number(), Variable2 = Number(), R = Number(), G = Number(), B = Number(), A = Number(),
                ShipTime = Number(), Started = r.ReadBoolean(), Moving = r.ReadBoolean(),
                Power = r.ReadBoolean(), Permanent = r.ReadBoolean(), ShipLights = r.ReadBoolean(),
                Screen = r.ReadBoolean(), RadarClient = r.ReadUInt64()
            };
            int count = r.ReadByte();
            if (stream.Length - stream.Position != count * (version == WithPositions ? 21 : 9)) throw new InvalidDataException("Invalid crew length");
            for (int i = 0; i < count; i++)
            {
                ulong id = r.ReadUInt64();
                byte zone = r.ReadByte();
                if (zone > 7 || !state.Zones.TryAdd(id, zone)) throw new InvalidDataException("Invalid crew zone");
                if (version == WithPositions) state.Positions.Add(id, (Number(), Number(), Number()));
            }
            return state;
        }

        internal bool Matches(int level, int seed) =>
            Level == level && Seed == seed && Weather >= -1;

        internal bool HasWeatherEffect(int effectCount) =>
            Weather >= 0 && Weather < effectCount;

        internal bool Matches(int level, int seed, int effectCount) =>
            Matches(level, seed) && (Weather == -1 || HasWeatherEffect(effectCount));
    }
}
