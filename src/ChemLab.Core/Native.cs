using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ChemLab;

/// <summary>Zero-initialised, 64-byte aligned memory outside the garbage collector, with spare room for full vectors at the end.</summary>
internal sealed unsafe class Buffer<T> : IDisposable where T : unmanaged
{
    public T* Pointer { get; private set; }
    public int Length { get; private set; }

    public Buffer(int length) => Allocate(length);

    void Allocate(int length)
    {
        nuint bytes = (nuint)((long)length * sizeof(T) + 128);
        Pointer = (T*)NativeMemory.AlignedAlloc(bytes, 64);
        NativeMemory.Clear(Pointer, bytes);
        Length = length;
    }

    /// <summary>Makes room for at least <paramref name="length"/> items and keeps the first <paramref name="used"/>.</summary>
    public void Grow(int length, int used)
    {
        if (length <= Length) return;
        var old = Pointer;
        Allocate(Math.Max(length, Length + Length / 2));
        System.Buffer.MemoryCopy(old, Pointer, (long)Length * sizeof(T), (long)used * sizeof(T));
        NativeMemory.AlignedFree(old);
    }

    public Span<T> Span => new(Pointer, Length);

    public void Dispose()
    {
        if (Pointer == null) return;
        NativeMemory.AlignedFree(Pointer);
        Pointer = null;
        GC.SuppressFinalize(this);
    }

    ~Buffer() => Dispose();
}

/// <summary>
/// Random numbers computed from what they are for (seed, step, atom) instead of drawn from a sequence.
/// Results therefore do not depend on the order of evaluation or the number of threads.
/// </summary>
internal static class Noise
{
    public static ulong Mix(ulong v)
    {
        v ^= v >> 30; v *= 0xBF58476D1CE4E5B9;
        v ^= v >> 27; v *= 0x94D049BB133111EB;
        return v ^ v >> 31;
    }

    public static ulong Key(int seed, long step, uint purpose) => Mix(Mix((ulong)(uint)seed << 32 | purpose) + (ulong)step * 0x9E3779B97F4A7C15);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong Pair(ulong key, uint a, uint b) => Mix((((ulong)a << 32 | b) + 0x9E3779B97F4A7C15) ^ key);
}

/// <summary>A plain sequential generator, used only to place atoms at the start.</summary>
internal struct Sequence(ulong key)
{
    ulong counter;
    public float Next() => (Noise.Mix(key + ++counter * 0x9E3779B97F4A7C15) >> 40) * (1f / (1 << 24));

    public Vector3 Direction(int dim)
    {
        while (true)
        {
            var v = new Vector3(Next() * 2 - 1, Next() * 2 - 1, dim == 3 ? Next() * 2 - 1 : 0);
            float q = v.LengthSquared();
            if (q is < 1 and > 0.01f) return v / MathF.Sqrt(q);
        }
    }
}

/// <summary>
/// A small thread pool for very short jobs (tens of microseconds): workers spin briefly between jobs and sleep when idle.
/// Chunks are handed out one by one, which suits processors that mix fast and slow cores. A job is complete when its chunks
/// are, whether or not every worker took part, so a worker that the operating system has paused does not hold up the others.
/// </summary>
internal sealed class Workers : IDisposable
{
    const int SpinRounds = 400;
    readonly Thread[] threads;
    readonly object gate = new();
    int epoch, parked;
    int left;       // chunks not yet claimed; claiming takes one off, and at zero or below nothing is left
    int unfinished; // chunks not yet completed
    volatile bool stop;
    Action<int>? job;
    Exception? failure;

    public int ThreadCount => threads.Length + 1;

    public Workers(int threadCount)
    {
        threads = new Thread[Math.Max(0, threadCount - 1)];
        for (int i = 0; i < threads.Length; i++)
        {
            threads[i] = new Thread(Loop) { IsBackground = true, Name = $"chemlab worker {i + 1}" };
            threads[i].Start();
        }
    }

    /// <summary>Runs job(0) … job(count - 1), in any order and possibly at the same time.</summary>
    public void Run(int count, Action<int> job)
    {
        if (threads.Length == 0 || count <= 1)
        {
            for (int i = 0; i < count; i++) job(i);
            return;
        }
        // A late worker may still be asking for chunks of the previous job. It can only get one after 'left' is set,
        // and then everything else is already in place and stays so until that chunk is finished.
        this.job = job;
        unfinished = count;
        Interlocked.Exchange(ref left, count);
        Interlocked.Increment(ref epoch);
        if (Volatile.Read(ref parked) > 0) lock (gate) Monitor.PulseAll(gate);
        Drain();
        for (int round = 0; Volatile.Read(ref unfinished) != 0; round++)
            if (round < 2000) Thread.SpinWait(5); else Thread.Yield();
        if (failure is { } e)
        {
            failure = null;
            throw new InvalidOperationException("a worker thread failed: " + e.Message, e);
        }
    }

    void Drain()
    {
        while (Volatile.Read(ref left) > 0)
        {
            int chunk = Interlocked.Decrement(ref left);
            if (chunk < 0) return;
            try { job!(chunk); }
            catch (Exception e) { failure = e; }
            Interlocked.Decrement(ref unfinished);
        }
    }

    void Loop()
    {
        int seen = 0;
        while (!stop)
        {
            for (int round = 0; Volatile.Read(ref epoch) == seen && !stop; round++)
            {
                if (round < SpinRounds) { Thread.SpinWait(20); continue; }
                lock (gate)
                {
                    Interlocked.Increment(ref parked);
                    while (Volatile.Read(ref epoch) == seen && !stop) Monitor.Wait(gate);
                    Interlocked.Decrement(ref parked);
                }
            }
            seen = Volatile.Read(ref epoch);
            Drain();
        }
    }

    public void Dispose()
    {
        stop = true;
        lock (gate) Monitor.PulseAll(gate);
        foreach (var t in threads) t.Join();
    }
}
