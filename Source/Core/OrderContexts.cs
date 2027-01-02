using System;
using System.Collections.Generic;

namespace AgentBridge
{
    // Только главный поток. Не удерживаем карту и пешек после выхода из колонии.
    internal sealed class OrderContexts
    {
        internal const int ReceiptLimit = 128;
        internal const double ReceiptLifetime = 120;
        internal sealed class Entry(string owner, double expires)
        {
            internal readonly string Owner = owner;
            internal readonly double Expires = expires;
            internal readonly Dictionary<string, (WeakReference<object> actor, bool drafted)> Actors = new();
            internal int? Tick;
            internal string? Pawn;
            internal bool Target;
            internal bool Applied;

            internal void Observe(int tick, string id, object actor, bool drafted)
            {
                Tick = tick;
                Actors[id] = (new WeakReference<object>(actor), drafted);
            }

            // Метка расходуется перед записью. Исключение из setter оставляет исход неизвестным.
            internal bool Claim(int tick, string id, object actor, bool drafted, bool target)
            {
                if (Pawn != null || Tick != tick || drafted == target ||
                    !Actors.TryGetValue(id, out var seen) || seen.drafted != drafted ||
                    !seen.actor.TryGetTarget(out var original) || !ReferenceEquals(original, actor)) return false;
                Pawn = id;
                Target = target;
                return true;
            }
        }

        private readonly Dictionary<string, Entry> entries = new();
        private readonly Queue<string> order = new();
        private readonly Dictionary<string, Entry> receipts = new();
        private readonly Queue<(string key, double expires)> retention = new();
        private WeakReference<object>? game, world, map, ticks;
        private int mapId, lastTick;
        internal bool Active => order.Count != 0 || retention.Count != 0;

        internal void Clear()
        {
            entries.Clear();
            order.Clear();
            receipts.Clear();
            retention.Clear();
            game = world = map = ticks = null;
        }

        private static bool Same(WeakReference<object>? previous, object current) =>
            previous != null && previous.TryGetTarget(out var value) && ReferenceEquals(value, current);

        internal void Sync(object currentGame, object currentWorld, object currentMap, object currentTicks,
            int id, int tick, double now)
        {
            if (!Same(game, currentGame) || !Same(world, currentWorld) || !Same(map, currentMap) ||
                !Same(ticks, currentTicks) || mapId != id || tick < lastTick)
            {
                Clear();
                game = new(currentGame);
                world = new(currentWorld);
                map = new(currentMap);
                ticks = new(currentTicks);
                mapId = id;
            }
            lastTick = tick;
            while (order.Count > 0 && entries[order.Peek()].Expires <= now) entries.Remove(order.Dequeue());
            while (retention.Count > 0 && retention.Peek().expires <= now) receipts.Remove(retention.Dequeue().key);
        }

        internal string Issue(string owner, double now)
        {
            if (order.Count >= 128) entries.Remove(order.Dequeue());
            string key = Guid.NewGuid().ToString("N");
            entries.Add(key, new Entry(owner, now + 120));
            order.Enqueue(key);
            return key;
        }

        internal Entry? Find(string key, string owner)
        {
            if (!receipts.TryGetValue(key, out var entry) && !entries.TryGetValue(key, out entry)) return null;
            return entry.Owner == owner ? entry : null;
        }

        // Срок хранения начинается с попытки, даже если исходный снимок почти истёк.
        // Нельзя подтвердить доставку HTTP-ответа клиенту, поэтому чтение не освобождает место.
        internal bool Claim(string key, Entry entry, int tick, string id, object actor, bool drafted, bool target, double now)
        {
            if (entry.Expires <= now || !entries.TryGetValue(key, out var current) ||
                current != entry || entry.Pawn != null) return false;
            if (receipts.Count >= ReceiptLimit) throw new CommandError("receipt_capacity");
            if (!entry.Claim(tick, id, actor, drafted, target)) return false;
            receipts.Add(key, entry);
            retention.Enqueue((key, now + ReceiptLifetime));
            return true;
        }
    }
}
