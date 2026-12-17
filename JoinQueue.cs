using System.Collections.Generic;

namespace StayLobby
{
    internal sealed class JoinQueue<T>
    {
        internal const int Timeout = 30;
        private readonly List<(ulong Id, T Request, float Deadline)> waiting = new();
        internal ulong? Active { get; private set; }
        private float activeDeadline;
        internal bool Busy => Active.HasValue || waiting.Count != 0;

        internal bool Enqueue(ulong id, T request, float now)
        {
            if (waiting.Count >= 3 || Active == id || waiting.Exists(item => item.Id == id)) return false;
            waiting.Add((id, request, now + Timeout));
            return true;
        }

        internal bool ActiveExpired(float now) => Active.HasValue && now >= activeDeadline;

        internal bool Ready(float now) => !Active.HasValue || ActiveExpired(now)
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
                activeDeadline = now + Timeout;
            }
            return true;
        }

        internal void Remove(ulong id)
        {
            if (Active == id) Active = null;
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
            Active = null;
        }
    }
}
