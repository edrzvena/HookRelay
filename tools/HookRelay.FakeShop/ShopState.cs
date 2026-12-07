namespace HookRelay.FakeShop;

public sealed record ReceivedOrder(string EventId, string Type, string OrderId, string Amount, DateTime ReceivedAt);

public sealed record ShopSnapshot(ShopMode Mode, IReadOnlyList<ReceivedOrder> Orders, int DuplicatesIgnored);

/// <summary>Thread-safe in-memory state of the demo shop. Keeps a bounded list of received orders.</summary>
public sealed class ShopState
{
    public const int MaxOrders = 500;

    private readonly object gate = new();
    private readonly LinkedList<ReceivedOrder> orders = new();
    private readonly HashSet<string> seenEventIds = [];
    private readonly Queue<string> seenOrder = new();
    private ShopMode mode = ShopMode.Healthy;
    private int duplicatesIgnored;

    public ShopMode Mode
    {
        get { lock (gate) { return mode; } }
        set { lock (gate) { mode = value; } }
    }

    /// <summary>Records an order; returns false when the event id was already seen (counted as duplicate).</summary>
    public bool TryRecord(ReceivedOrder order, bool deduplicate)
    {
        lock (gate)
        {
            if (deduplicate)
            {
                if (!seenEventIds.Add(order.EventId))
                {
                    duplicatesIgnored++;
                    return false;
                }

                seenOrder.Enqueue(order.EventId);
                if (seenOrder.Count > MaxOrders * 4)
                {
                    seenEventIds.Remove(seenOrder.Dequeue());
                }
            }

            orders.AddFirst(order);
            if (orders.Count > MaxOrders)
            {
                orders.RemoveLast();
            }

            return true;
        }
    }

    public ShopSnapshot Snapshot()
    {
        lock (gate)
        {
            return new ShopSnapshot(mode, orders.ToList(), duplicatesIgnored);
        }
    }
}
