using System;
using System.Collections.Generic;

namespace StayLobby
{
    [Flags]
    internal enum SyncStage : byte
    {
        None = 0,
        HeldObjects = 1,
        PlayerLevels = 2,
        PlayerValues = 4,
        OrbitLan = HeldObjects | PlayerLevels,
        OrbitSteam = HeldObjects | PlayerLevels | PlayerValues
    }

    internal sealed class JoinQueue<T>
    {
        internal const int Timeout = 30;
        internal const float OptionalStageGrace = 5f;
        private readonly List<(ulong Id, T Request, float Deadline)> waiting = new();
        private int timeoutSeconds = Timeout;

        internal int TimeoutSeconds
        {
            get => timeoutSeconds;
            set => timeoutSeconds = LobbyStatus.ClampJoinTimeout(value);
        }

        internal ulong? Active { get; private set; }
        internal SyncStage ActiveStages { get; private set; }
        internal SyncStage RequiredStages { get; private set; }
        internal SyncStage CoreStages { get; private set; }
        private float activeDeadline;
        private float coreGraceDeadline;
        internal bool Busy => Active.HasValue || waiting.Count != 0;

        internal bool Enqueue(ulong id, T request, float now)
        {
            if (waiting.Count >= 3 || Active == id || waiting.Exists(item => item.Id == id)) return false;
            waiting.Add((id, request, now + timeoutSeconds));
            return true;
        }

        internal bool ActiveExpired(float now) => Active.HasValue && now >= activeDeadline;

        internal bool ActiveCoreGraceExpired(float now) =>
            Active.HasValue && coreGraceDeadline > 0f && now >= coreGraceDeadline;

        internal bool Ready(float now) => !Active.HasValue || ActiveExpired(now) || ActiveCoreGraceExpired(now)
            || (waiting.Count > 0 && now >= waiting[0].Deadline);

        internal bool TryTake(float now, out ulong id, out T request, out bool expired)
        {
            id = default;
            request = default;
            expired = false;
            if (waiting.Count == 0) return false;
            var head = waiting[0];
            expired = now >= head.Deadline;
            if (Active.HasValue && !expired) return false;
            waiting.RemoveAt(0);
            id = head.Id;
            request = head.Request;
            if (!expired)
            {
                Active = id;
                ActiveStages = SyncStage.None;
                RequiredStages = SyncStage.HeldObjects;
                CoreStages = SyncStage.HeldObjects;
                activeDeadline = now + timeoutSeconds;
                coreGraceDeadline = 0f;
            }
            return true;
        }

        internal void SetActiveRequiredStages(ulong id, SyncStage required, SyncStage core = SyncStage.None)
        {
            if (Active != id) return;
            RequiredStages = required == SyncStage.None ? SyncStage.HeldObjects : required;
            CoreStages = core == SyncStage.None ? RequiredStages : (core & RequiredStages);
            if (CoreStages == SyncStage.None) CoreStages = RequiredStages;
            if ((ActiveStages & RequiredStages) == RequiredStages)
                ClearActive();
        }

        internal bool MarkStage(ulong id, SyncStage stage, float now = 0f)
        {
            if (Active != id || stage == SyncStage.None) return false;
            ActiveStages |= stage;
            if ((ActiveStages & RequiredStages) == RequiredStages)
            {
                ClearActive();
                return true;
            }
            if (coreGraceDeadline <= 0f && CoreStages != RequiredStages
                && (ActiveStages & CoreStages) == CoreStages)
            {
                coreGraceDeadline = now + OptionalStageGrace;
            }
            return false;
        }

        internal bool TryCompleteCoreGrace(float now, out ulong id)
        {
            if (!ActiveCoreGraceExpired(now))
            {
                id = default;
                return false;
            }
            id = Active.Value;
            ClearActive();
            return true;
        }

        internal void Remove(ulong id)
        {
            if (Active == id) ClearActive();
            waiting.RemoveAll(item => item.Id == id);
        }

        internal void DrainWaiting(List<(ulong Id, T Request)> removed)
        {
            if (waiting.Count == 0) return;
            for (int i = 0; i < waiting.Count; i++)
                removed.Add((waiting[i].Id, waiting[i].Request));
            waiting.Clear();
        }

        internal void Clear()
        {
            waiting.Clear();
            ClearActive();
        }

        private void ClearActive()
        {
            Active = null;
            ActiveStages = SyncStage.None;
            RequiredStages = SyncStage.None;
            CoreStages = SyncStage.None;
            coreGraceDeadline = 0f;
        }
    }
}
