namespace Diduny.Win.Native.Input.Typing;

/// <summary>
/// The bounded single-producer, single-consumer channel from the hook thread to the typing worker (spec 13 section 2.1).
/// A preallocated array of structs with two counters: no lock, no allocation per item. The producer is the hook thread
/// (keyboard and mouse hooks share it); the consumer is the worker. A full ring drops the item and reports it.
/// </summary>
public sealed class TypingInputRing
{
    private readonly TypingKeyEvent[] items;
    private readonly int mask;
    private long head;
    private long tail;

    /// <param name="capacity">A power of two.</param>
    public TypingInputRing(int capacity = 1024)
    {
        if (capacity <= 0 || (capacity & (capacity - 1)) != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity), "A power of two.");
        }

        items = new TypingKeyEvent[capacity];
        mask = capacity - 1;
    }

    public int Capacity => items.Length;

    /// <summary>Items written and not yet read. Exact on either side; approximate from a third thread.</summary>
    public int Count => (int)(Volatile.Read(ref head) - Volatile.Read(ref tail));

    /// <summary>Producer only. False when full (the item is dropped).</summary>
    public bool TryWrite(in TypingKeyEvent item)
    {
        var h = head;
        if (h - Volatile.Read(ref tail) >= items.Length)
        {
            return false;
        }

        items[h & mask] = item;
        Volatile.Write(ref head, h + 1);
        return true;
    }

    /// <summary>Consumer only.</summary>
    public bool TryRead(out TypingKeyEvent item)
    {
        var t = tail;
        if (t >= Volatile.Read(ref head))
        {
            item = default;
            return false;
        }

        item = items[t & mask];
        Volatile.Write(ref tail, t + 1);
        return true;
    }
}
