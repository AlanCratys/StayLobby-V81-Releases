using System;
using System.Collections.Generic;
using System.Linq;
using StayLobby;

static void Check(bool condition, string scenario)
{
    if (!condition)
        throw new Exception(scenario);
}

foreach (ulong signature in new[] { 0UL, 1UL, ulong.MaxValue })
{
    byte[] native = { 0, 1, 255, 44 };
    var data = native.Concat(LobbyStatus.CapabilityMarker(signature)).ToArray();
    Check(LobbyStatus.TakeCapabilities(ref data, out var parsed) && parsed == signature && native.SequenceEqual(data), "capability round trip");
    var old = native.Concat(LobbyStatus.MixedMarker).ToArray();
    Check(!LobbyStatus.TakeCapabilities(ref old, out _) && LobbyStatus.TakeMarker(ref old, out var mixedPeer) && mixedPeer, "legacy marker");
    var broken = native.Concat(LobbyStatus.CapabilityMarker(signature)).ToArray();
    broken[native.Length + 1] = 90;
    var copy = broken.ToArray();
    Check(!LobbyStatus.TakeCapabilities(ref broken, out _) && copy.SequenceEqual(broken), "malformed trailer");
}
Check(!LobbyStatus.InRound(LobbyPhase.Orbit), "orbit falls through to native approval");
Check(LobbyStatus.Occupied(0) == 1, "host occupies one slot");
Check(LobbyStatus.ReadOccupancy(LobbyStatus.Occupied(1).ToString(), 10) == 2, "two players despite a single Steam member");
Check(LobbyStatus.ReadOccupancy("10", 10) == 10, "full MoreCompany lobby");
foreach (var invalid in new[] { null, "", "0", "-1", "11", "2/10", "2147483648" })
    Check(LobbyStatus.ReadOccupancy(invalid, 10) == 0, "preserve Steam display on invalid count");
Check(LobbyStatus.ReadOccupancy("2", 0) == 0, "unknown capacity");
Check(LobbyStatus.KeepClientMembership(true, false, "1.1.0"), "StayLobby client stays listed on landing");
Check(!LobbyStatus.KeepClientMembership(false, false, "1.1.0"), "disconnected client");
Check(!LobbyStatus.KeepClientMembership(true, true, "1.1.0"), "server uses tracked host path");
foreach (string protocol in new[] { null, "", "unknown" })
    Check(!LobbyStatus.KeepClientMembership(true, false, protocol), "unrelated lobby uses vanilla leave");
int seats = LobbyStatus.Occupied(2);
Check(seats == 3 && LobbyStatus.Describe(LobbyPhase.Landed, "21 Offense", 2, seats - 1, "09:30")
    .Contains("存活人数：2/2"), "observer occupies a slot but is not crew");
foreach (var phase in Enum.GetValues<LobbyPhase>())
    Check(LobbyStatus.CanSpectate(phase, true, false, false, false, false, 1, true) == (phase == LobbyPhase.Landed), "phase " + phase);
Check(!LobbyStatus.CanSpectate(LobbyPhase.Landed, true, false, false, false, false, 1, false), "mixed installations");
Check(!LobbyStatus.CanSpectate(LobbyPhase.Landed, true, true, false, false, false, 1, true), "departure race");
Check(!LobbyStatus.CanSpectate(LobbyPhase.Landed, true, false, true, false, false, 1, true), "auto-leave midnight or wipe countdown");
Check(!LobbyStatus.CanSpectate(LobbyPhase.Landed, true, false, false, true, false, 1, true), "loading level transition");
Check(!LobbyStatus.CanSpectate(LobbyPhase.Landed, true, false, false, false, true, 0, true), "wipe");
Check(LobbyStatus.DebugEnabled(true, false) && LobbyStatus.DebugEnabled(true, true)
    && LobbyStatus.DebugEnabled(false, true) && !LobbyStatus.DebugEnabled(false, false), "debug logging matrix");
Check(LobbyStatus.ActiveTransition(LobbyPhase.Orbit, true, false, false, false, false, false, false, false, false) == DynamicTransition.None, "stable orbit");
Check(LobbyStatus.ActiveTransition(LobbyPhase.Orbit, false, false, false, false, false, false, false, false, false) == DynamicTransition.Landing, "orbit left ship phase");
Check(LobbyStatus.ActiveTransition(LobbyPhase.Orbit, true, false, false, false, false, false, true, false, false) == DynamicTransition.Travelling, "orbit routing to moon");
Check(LobbyStatus.ActiveTransition(LobbyPhase.Orbit, true, false, false, false, true, false, false, false, false) == DynamicTransition.Landing, "began loading level");
Check(LobbyStatus.ActiveTransition(LobbyPhase.Orbit, true, false, false, false, false, true, false, false, false) == DynamicTransition.Landing, "new game loading");
Check(LobbyStatus.ActiveTransition(LobbyPhase.Landing, false, false, false, false, false, false, false, false, false) == DynamicTransition.Landing, "landing phase");
Check(LobbyStatus.ActiveTransition(LobbyPhase.Landed, false, true, false, false, false, false, false, false, false) == DynamicTransition.None, "stable landed");
Check(LobbyStatus.ActiveTransition(LobbyPhase.Landed, false, false, false, false, false, false, false, false, false) == DynamicTransition.Returning, "landed flag cleared on takeoff request");
Check(LobbyStatus.ActiveTransition(LobbyPhase.Landed, false, true, true, false, false, false, false, false, false) == DynamicTransition.Returning, "shipIsLeaving");
Check(LobbyStatus.ActiveTransition(LobbyPhase.Landed, false, true, false, true, false, false, false, false, false) == DynamicTransition.Returning, "shipLeftAutomatically");
Check(LobbyStatus.ActiveTransition(LobbyPhase.Returning, false, false, true, false, false, false, false, false, false) == DynamicTransition.Returning, "returning phase");
Check(LobbyStatus.ActiveTransition(LobbyPhase.Orbit, true, false, false, false, false, false, false, true, false) == DynamicTransition.FiredCutscene, "firing cutscene");
Check(LobbyStatus.ActiveTransition(LobbyPhase.Orbit, true, false, false, false, false, false, false, false, true) == DynamicTransition.FiredCutscene, "sucking out cutscene");
Check(LobbyStatus.DescribeTransition(DynamicTransition.Landing).Contains("降落"), "landing message");
Check(LobbyStatus.DescribeTransition(DynamicTransition.Returning).Contains("返回轨道"), "returning message");
Check(LobbyStatus.DescribeTransition(DynamicTransition.Travelling).Contains("新星球"), "travelling message");
Check(LobbyStatus.DescribeTransition(DynamicTransition.FiredCutscene).Contains("过场"), "fired cutscene message");
Check(LobbyStatus.RollbackConnectedPlayers(6, 5) == 5, "rollback leaked connectedPlayers after arrival reject");
Check(LobbyStatus.RollbackConnectedPlayers(5, 5) == 5, "do not drop below roster count");
Check(LobbyStatus.RollbackConnectedPlayers(4, 5) == 4, "preserve lower count without negative drift");
Check(LobbyStatus.RollbackConnectedPlayers(7, 5) == 6 && LobbyStatus.RollbackConnectedPlayers(6, 5) == 5, "sequential arrival rejections");
Check(LobbyStatus.NotificationId(System.Text.Encoding.ASCII.GetBytes("81,76561198000000000,extra")) == 76561198000000000UL, "join notice id");
Check(LobbyStatus.NotificationId(null) == 0 && LobbyStatus.NotificationId(new byte[] { 44 }) == 0, "missing notice identity");
byte[] original = { 56, 49, 44, 49, 50 };
var payload = original.Concat(LobbyStatus.Marker).ToArray();
Check(LobbyStatus.TakeMarker(ref payload, out bool mixed) && !mixed && payload.SequenceEqual(original), "legacy payload");
Check(!LobbyStatus.TakeMarker(ref payload, out _), "vanilla payload");
payload = original.Concat(LobbyStatus.MixedMarker).ToArray();
Check(LobbyStatus.TakeMarker(ref payload, out mixed) && mixed && payload.SequenceEqual(original), "mixed handshake");
Check(LobbyStatus.SupportsJoin(true, true, true, true, true), "mixed observer");
Check(!LobbyStatus.SupportsJoin(false, true, false, true, true), "late join disabled");
Check(!LobbyStatus.SupportsJoin(true, true, true, false, true), "mixed disabled");
Check(!LobbyStatus.SupportsJoin(true, true, true, true, false), "legacy observer in mixed lobby");
Check(!LobbyStatus.SupportsJoin(true, false, true, true, false), "vanilla cannot spectate");
Check(LobbyStatus.SupportsJoin(true, true, false, false, false), "legacy room");
ulong[] members = { 0, 8, 21, 33 };
Check(LobbyStatus.ObserverRecipients(members, 42, id => id == 0 || id == 21).SequenceEqual(new ulong[] { 0, 21, 42 }),
    "exclude vanilla peers from extended roster");
ulong[] ids = { 0, 999, 12, 15, 16, 21 };
var roles = new[] { LobbyStatus.Slot.Alive, LobbyStatus.Slot.Empty, LobbyStatus.Slot.Dead,
    LobbyStatus.Slot.Observer, LobbyStatus.Slot.Observer, LobbyStatus.Slot.Alive };
var packet = LobbyStatus.Pack(ids, roles, 431.5f);
var decoded = LobbyStatus.Unpack(ref packet, out float time, out mixed);
Check(!mixed, "legacy voice");
Check(packet.SequenceEqual(ids) && decoded.SequenceEqual(roles) && time == 431.5f, "second observer after disconnect");
Check(LobbyStatus.Unpack(ref packet, out _, out _) == null, "ordinary roster");
packet = LobbyStatus.Pack(ids, roles, 123.5f, true);
decoded = LobbyStatus.Unpack(ref packet, out time, out mixed);
Check(mixed && time == 123.5f && decoded.SequenceEqual(roles) && packet.SequenceEqual(ids), "mixed voice and roster");
Check(LobbyStatus.CrewDeaths(3, 2) == 1 && LobbyStatus.CrewDeaths(2, 2) == 0, "observer penalty exclusion");
Check(LobbyStatus.CanReplaceDenial("Game has already started!"), "V81 phase denial");
Check(LobbyStatus.CanReplaceDenial("Ship has already landed!"), "alternate phase denial");
foreach (var reason in new[] { null, "", "Lobby is full!", "Game version mismatch!", "You cannot rejoin after being kicked.", "The host was not accepting connections." })
    Check(!LobbyStatus.CanReplaceDenial(reason), "preserve native or mod refusal: " + reason);

Check(LobbyStatus.Clock(0f, 18) == "06:00", "clock start");
Check(LobbyStatus.Clock(0.25f, 18) == "10:30", "morning");
Check(LobbyStatus.Clock(0.5f, 18) == "15:00", "afternoon");
Check(LobbyStatus.Clock(1f, 18) == "00:00", "midnight rollover");
Check(LobbyStatus.Clock(float.NaN, 18) == "未知", "invalid clock");
Check(LobbyStatus.Clock(0f, 0) == "未知", "invalid day length");
string landed = LobbyStatus.Describe(LobbyPhase.Landed, "41 Experimentation", 2, 3, "15:00");
Check(landed.Contains("41 Experimentation") && landed.Contains("2/3") && landed.Contains("15:00"), "landed status fields");
Check(LobbyStatus.Describe(LobbyPhase.Returning, "", 0, 0, "").Contains("结算完成"), "settlement status");
Check(LobbyStatus.MuteObserver(false, false), "living listener cannot hear observer");
Check(!LobbyStatus.MuteObserver(false, true) && !LobbyStatus.MuteObserver(true, false), "spectator channel and self");
var queue = new JoinQueue<string>();
Check(queue.Enqueue(1, "one", 0) && !queue.Enqueue(1, "duplicate", 0), "unique queue entry");
Check(queue.Enqueue(2, "two", 1) && queue.Enqueue(3, "three", 2) && !queue.Enqueue(4, "four", 2), "queue limit");
Check(queue.TryTake(3, out var first, out var request, out var expired) && first == 1 && request == "one" && !expired, "FIFO");
Check(!queue.Ready(4) && !queue.TryTake(4, out _, out _, out _) && queue.Busy, "wait for sync");
queue.Remove(2);
queue.Remove(1);
Check(queue.Ready(5), "admission resumes on disconnect");
Check(queue.TryTake(5, out var third, out _, out _) && third == 3, "skip disconnected client");
Check(queue.ActiveExpired(35), "sync timeout");
queue.Clear();
Check(!queue.Busy && queue.Enqueue(5, "five", 0) && queue.Enqueue(6, "six", 0), "fresh room");
Check(queue.TryTake(1, out _, out _, out _) && queue.Ready(30) && queue.TryTake(30, out var sixth, out _, out expired)
    && expired && sixth == 6 && queue.Active == 5, "expired waiter keeps active join");
queue.Remove(5);
Check(!queue.Busy, "lever available again");
Check(queue.Enqueue(10, "ten", 0) && queue.Enqueue(11, "eleven", 0) && queue.Enqueue(12, "twelve", 0), "fill queue for drain");
Check(queue.TryTake(1, out var ten, out _, out _) && ten == 10 && queue.Active == 10, "activate head before drain");
var drained = new List<(ulong Id, string Request)>();
queue.DrainWaiting(drained);
Check(drained.Count == 2 && drained[0].Id == 11 && drained[1].Id == 12, "drain extracts waiting entries in order");
Check(queue.Active == 10 && queue.Busy, "drain preserves active slot until sync or cancel");
queue.Remove(10);
Check(!queue.Busy, "cancel active clears queue");
// Two observers reconnect on the same frame. A stale callback from the first must
// neither release the second slot nor re-admit a duplicate while it is active.
Check(queue.Enqueue(4, "advanced", 40) && queue.Enqueue(5, "enhanced", 40), "dual reconnect");
Check(queue.TryTake(40, out var a, out _, out _) && a == 4 && !queue.Enqueue(4, "again", 41), "first active once");
Check(!queue.TryTake(41, out _, out _, out _) && queue.Active == 4, "serialize observers");
queue.Remove(4);
Check(queue.TryTake(42, out var b, out _, out _) && b == 5, "second starts after first");
queue.Remove(4);
Check(queue.Active == 5 && queue.Busy, "late first callback cannot free second");
queue.Remove(5);
Check(!queue.Busy, "both observers ready");
// Replay the six-instance slow-loading case. A third peer is still queued
// beyond NGO's default ten seconds and must get the next free slot.
foreach (ulong id in new ulong[] { 3, 4, 5 })
    Check(queue.Enqueue(id, "observer", 50), "triple join");
Check(queue.TryTake(50, out var firstId, out _, out _) && firstId == 3, "triple first");
queue.Remove(3);
Check(queue.TryTake(57, out var secondId, out _, out _) && secondId == 4, "triple second");
Check(!queue.TryTake(61, out _, out _, out _), "slow client remains queued");
queue.Remove(4);
Check(queue.TryTake(68, out var thirdId, out _, out var stale) && thirdId == 5 && !stale, "third admitted at 18s");
queue.Remove(5);
Check(!queue.Busy, "triple complete");
Check(LobbyStatus.CrewDeaths(6, 3) == 3 && LobbyStatus.CrewDeaths(5, 3) == 2 &&
    LobbyStatus.CrewDeaths(3, 3) == 0, "observer exclusions on wipe, partial loss and safe return");
RoundSnapshotTests.Run();
Console.WriteLine("StayLobby offline smoke checks passed.");
