using System;
using System.IO;
using System.Linq;
using StayLobby;

internal static class RoundSnapshotTests
{
    internal static void Run()
    {
        static void Assert(bool ok, string name)
        {
            if (!ok) throw new Exception("Round snapshot: " + name);
        }
        static void Reject(byte[] data)
        {
            try { RoundSnapshot.Decode(data); }
            catch (InvalidDataException) { return; }
            catch (EndOfStreamException) { return; }
            throw new Exception("Invalid snapshot accepted");
        }

        var receipt = new SnapshotReceipt();
        receipt.Start(1, 44, 0);
        uint initial = receipt.Serial;
        Assert(receipt.Missing == Part.All && receipt.Accepts(initial, 1, 44, Part.Round), "initial state");
        Assert(!receipt.Accepts(initial, 1, 45, Part.Round) && !receipt.Accepts(initial, 2, 44, Part.Round)
            && !receipt.Accepts(initial, 1, 44, Part.Refresh), "wrong round and invalid section");
        receipt.Applied(Part.Round, 0);
        receipt.Applied(Part.Crew, 0);
        receipt.Applied(Part.Doors, 0);
        Assert(!receipt.Accepts(initial, 1, 44, Part.Round) && receipt.Missing == Part.Scrap, "no duplicate replay");
        receipt.Next(2);
        Assert(!receipt.Accepts(initial, 1, 44, Part.Scrap) && receipt.Accepts(receipt.Serial, 1, 44, Part.Scrap)
            && receipt.Missing == Part.Scrap && receipt.Attempts == 2, "retry only missing section");
        receipt.Applied(Part.Scrap, 2.2f);
        Assert(receipt.RefreshDue && receipt.Active && receipt.Deadline > 3, "wait for scene initialization");
        receipt.Next(4);
        Assert(receipt.Missing == Part.Refresh && receipt.Attempts == 1 &&
            !receipt.Accepts(receipt.Serial, 1, 44, Part.Round), "late refresh cannot rewind positions");
        receipt.Applied(Part.Crew, 4);
        receipt.Applied(Part.Doors, 4);
        receipt.Applied(Part.Scrap, 4);
        Assert(!receipt.Active && receipt.Missing == 0, "refresh finished");
        receipt.Start(1, 44, 7);
        Assert(!receipt.Accepts(initial, 1, 44, Part.Round), "repeated seed");
        receipt.Stop();
        Assert(!receipt.Active && !receipt.Accepts(receipt.Serial, 1, 44, Part.Scrap), "leave cancels retry");

        // Exercise every nonempty loss combination, including a lost full reply.
        var parts = new[] { Part.Round, Part.Doors, Part.Crew, Part.Scrap };
        for (int mask = 1; mask <= (int)Part.All; mask++)
        {
            var missing = (Part)mask;
            receipt.Start(1, 44, 0);
            uint firstSerial = receipt.Serial;
            foreach (var part in parts.Reverse())
            {
                if ((missing & part) != 0) continue;
                Assert(receipt.Accepts(firstSerial, 1, 44, part), "out of order");
                receipt.Applied(part, 1);
                Assert(!receipt.Accepts(firstSerial, 1, 44, part), "duplicate");
            }
            receipt.Next(2);
            Assert(receipt.Missing == missing, "selective retry");
            foreach (var part in parts)
            {
                Assert(!receipt.Accepts(firstSerial, 1, 44, part), "stale retry");
                Assert(receipt.Accepts(receipt.Serial, 1, 44, part) == ((missing & part) != 0), "missing mask");
                if ((missing & part) != 0) receipt.Applied(part, 3);
            }
            Assert(receipt.Missing == 0 && receipt.RefreshDue, "all sections accounted for");
            receipt.Stop();
        }
        Console.WriteLine("All 15 snapshot loss combinations passed.");

        var zones = new ZoneTracker();
        Assert(!zones.ShouldSend(0), "no empty broadcast");
        zones.Current[0] = false;
        zones.Current[43] = true;
        Assert(zones.ShouldSend(1) && !zones.ShouldSend(1.35f), "stationary indoor crew");
        zones.Current[43] = false;
        Assert(zones.ShouldSend(2), "facility exit");
        zones.Current[43] = true;
        Assert(zones.ShouldSend(3) && !zones.ShouldSend(6.9f) && zones.ShouldSend(7), "entry and idle correction");
        zones.Current.Remove(43);
        zones.Current[81] = true;
        Assert(zones.ShouldSend(7.35f), "new client reusing slot");
        zones.Clear();
        Assert(!zones.ShouldSend(8), "orbit clears crew");
        zones.Current[0] = false;
        Assert(zones.ShouldSend(8.1f), "fresh round");

        var host = new RoundSnapshot
        {
            Level = 8, Seed = 12345, Weather = 3, ShipState = -95733, ShipTime = 0.93f,
            Global = 436, Day = 357, Normalized = 0.42f, Deadline = 700, LeaveAt = 0.89f,
            Votes = 2, Collected = 10, FoundValue = 450, TotalValue = 860.5f,
            Variable = 14, Variable2 = 25, R = 0.1f, G = 0.2f, B = 0.9f, A = 1,
            Started = true, Moving = true, Power = false, Permanent = true,
            Screen = true, ShipLights = false, RadarClient = 4023,
            Zones = { [0] = 1, [4023] = 6, [97] = 0 }
        };
        var bytes = host.Encode();
        var client = RoundSnapshot.Decode(bytes);
        Assert(client.Matches(8,12345,6) && !client.Matches(7,12345,6)
            && !client.Matches(8,9876,6) && !client.Matches(8,12345,3), "level, seed, weather bounds");
        Assert(client.Zones[0] == 1 && client.Zones[client.RadarClient] == 6 && client.Zones[97] == 0, "mixed crew");
        Assert(client.Started && client.Moving && !client.Power && client.Permanent && !client.ShipLights
            && client.Screen && client.Global == 436 && client.Normalized == 0.42f && client.LeaveAt == 0.89f
            && client.Variable == 14 && client.Variable2 == 25 && client.B == 0.9f && client.ShipState == -95733
            && client.Collected == 10 && client.TotalValue == 860.5f && client.Votes == 2, "host fields");
        Assert(bytes.SequenceEqual(client.Encode()), "stable format");
        for (int length = 0; length < bytes.Length; length++) Reject(bytes[..length]);
        Reject(bytes.Append((byte)0).ToArray());
        Reject(new byte[RoundSnapshot.Limit + 1]);
        bytes[0] = 99;
        Reject(bytes);
        bytes = host.Encode();
        bytes[^1] = 8;
        Reject(bytes);
        bytes = host.Encode();
        Array.Copy(bytes, bytes.Length - 18, bytes, bytes.Length - 9, 8);
        Reject(bytes);
        host.Global = float.NaN;
        Reject(host.Encode());
        var noWeather = new RoundSnapshot { Weather = -1, Power = true };
        Assert(RoundSnapshot.Decode(noWeather.Encode()).Matches(0,0,0), "clear weather without effects");
        Assert(!noWeather.HasWeatherEffect(6), "clear weather has no effect index");
        var moddedWeather = new RoundSnapshot { Level = 8, Seed = 12345, Weather = 42, Power = true };
        var decodedModWeather = RoundSnapshot.Decode(moddedWeather.Encode());
        Assert(decodedModWeather.Matches(8, 12345) && !decodedModWeather.HasWeatherEffect(6)
            && !decodedModWeather.Matches(8, 12345, 6), "extended mod weather accepted without effect overflow");
        Assert(client.HasWeatherEffect(6) && !client.HasWeatherEffect(3), "vanilla weather effect bounds");
        for (ulong i = 0; i < 255; i++) noWeather.Zones.Add(i, (byte)(i % 8));
        Assert(RoundSnapshot.Decode(noWeather.Encode()).Zones.Count == 255, "expanded lobby");
        for (ulong i = 0; i < 255; i++) noWeather.Positions.Add(i, (i, -219.5f, 65.9f));
        var full = noWeather.Encode();
        var decoded = RoundSnapshot.Decode(full);
        Assert(decoded.Positions[254] == (254f, -219.5f, 65.9f), "world position");
        Reject(full[..^1]);
        noWeather.Positions[0] = (0, float.NaN, 1);
        Reject(noWeather.Encode());
        Console.WriteLine($"Round snapshot checks passed, 3 crew = {bytes.Length} bytes, rejected all truncated packets.");
    }
}
