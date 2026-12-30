using System.Buffers.Binary;
using NAudio.Wave;

namespace DragonTray;

// One PCM producer and one WASAPI consumer. All positions count stereo frames.
// No waiting on the network, allocations or device operations in the render callback.
internal sealed class PlaybackBuffer : IWaveProvider
{
    internal const int FramesPerMs = 48, StartFrames = 160 * FramesPerMs;
    internal const int Capacity = 320 * FramesPerMs, Fade = 5 * FramesPerMs;
    private const int FrameBytes = 4;
    private const int ListenFrames = 4000 * FramesPerMs, RingFrames = 7000 * FramesPerMs;
    private readonly byte[] ring = new byte[RingFrames * FrameBytes];
    private int target = StartFrames, limit = Capacity;
    private bool switching;
    private long lastArrival=-1, relaxAt;
    private int baseFrames=StartFrames;

    // Only the producer adjusts the target. Keep actual PCM queued and let
    // the existing drift correction converge without a playback discontinuity.
    private void ObserveDelivery(long now)
    {
        long gap=lastArrival<0 ? 0 : now-lastArrival;
        lastArrival=now;
        int floor=baseFrames/FramesPerMs;
        int ceiling=Listening ? 6000 : 480;
        int wanted=(int)Math.Clamp(gap+(Listening ? 750 : 80),floor,ceiling);
        if (wanted*FramesPerMs>target)
        {
            target=wanted*FramesPerMs;
            relaxAt=now+60000;
        }
        else if (target>baseFrames && now>=relaxAt)
        {
            target=Math.Max(wanted*FramesPerMs,target-40*FramesPerMs);
            relaxAt=now+10000;
        }
        limit=target+(Listening ? 1000*FramesPerMs : Capacity-StartFrames);
    }
    internal bool Listening { get; private set; }

    // Keep the SSH stream and output device. Refill once at the new latency.
    internal void SetListening(bool value)
    {
        lock (gate)
        {
            if (Listening == value) return;
            Listening = value;
            lastArrival=-1;
            target = baseFrames = value ? ListenFrames : StartFrames;
            limit = value ? ListenFrames+1000*FramesPerMs : Capacity;
            switching = true;
            head = size = 0;
            primed = false;
        }
    }
    private readonly object gate = new();
    private int head, size, fadeIn;
    private bool primed;
    private long reads, lastRead, underruns, starved, trimmed, trims, corrected;
    private double average = StartFrames;
    public WaveFormat WaveFormat { get; } = new(48000, 16, 2);
    internal readonly record struct Stats(int Frames, bool Primed, long Reads, long LastRead,
        long Underruns, long Starved, long Trimmed, long Trims, long Corrected, int TargetMs);
    internal Stats Snapshot()
    {
        lock (gate) return new(size, primed, reads, lastRead, underruns, starved, trimmed, trims, corrected, target/FramesPerMs);
    }

    // Never replay a previous transport session. Preserve the chosen latency.
    internal void Reset()
    {
        lock (gate) { head = size = 0; primed = false; lastArrival=-1; }
    }

    private Span<byte> Frame(int position) => ring.AsSpan((position % RingFrames) * FrameBytes, FrameBytes);
    private static void Mix(Span<byte> dst, ReadOnlySpan<byte> from, int weight)
    {
        for (int c = 0; c < FrameBytes; c += 2)
        {
            int a = from.IsEmpty ? 0 : BinaryPrimitives.ReadInt16LittleEndian(from[c..]);
            int b = BinaryPrimitives.ReadInt16LittleEndian(dst[c..]);
            BinaryPrimitives.WriteInt16LittleEndian(dst[c..], (short)((a * (Fade - weight) + b * weight) / Fade));
        }
    }

    internal void Add(ReadOnlySpan<byte> block) => Add(block,Environment.TickCount64);
    internal void Add(ReadOnlySpan<byte> block,long now)
    {
        int frames = block.Length / FrameBytes;
        if (frames > StartFrames - Fade || block.Length % FrameBytes != 0)
            throw new ArgumentException("Invalid stereo packet");
        lock (gate)
        {
            if (frames==0) return;
            ObserveDelivery(now);
            if (size + frames > limit)
            {
                // A late burst caught up after a stall. Retain the newest audio
                // and blend the old playhead into it instead of cutting to silence.
                int skip = size + frames - target;
                for (int i = 0; i < Fade; ++i)
                    Mix(Frame(head + skip + i), Frame(head + i), i);
                head = (head + skip) % RingFrames;
                size -= skip;
                average = target;
                trimmed += skip;
                trims++;
            }
            int tail = (head + size) % RingFrames * FrameBytes;
            int first = Math.Min(block.Length, ring.Length - tail);
            block[..first].CopyTo(ring.AsSpan(tail));
            block[first..].CopyTo(ring);
            size += frames;
            if (!primed && size >= target) { switching = false; primed = true; fadeIn = 0; average = target; }
        }
    }

    // Correct sustained clock drift and late bursts gently. A one-second
    // average leaves ordinary packet jitter alone. Consume at most one extra
    // (or one fewer) source frame per 240 output frames, with cubic interpolation
    // at the same fractional position in both channels. At normal depth the
    // fast copy below leaves the samples untouched.
    private int Correction(int frames)
    {
        average += (size - average) * Math.Min(1.0, frames / 48000.0);
        if (frames < 240 || size < frames + frames / 240 + 3) return 0;
        if (average > target + 45 * FramesPerMs && size > target + 20 * FramesPerMs) return frames / 240;
        if (average < target - 60 * FramesPerMs && size < target - 20 * FramesPerMs) return -frames / 240;
        return 0;
    }

    private short Sample(int pos, int channel) => BinaryPrimitives.ReadInt16LittleEndian(Frame(head + pos)[channel..]);
    private void Resample(Span<byte> output, int frames, int adjustment)
    {
        for (int i = 0; i < frames; ++i)
        {
            double x = i * (double)(frames + adjustment) / frames;
            int p = (int)x;
            double t = x - p;
            for (int c = 0; c < FrameBytes; c += 2)
            {
                int a = Sample(Math.Max(0, p - 1), c), b = Sample(p, c);
                int d = Sample(p + 1, c), e = Sample(p + 2, c);
                double v = b + 0.5 * t * (d - a + t * (2*a - 5*b + 4*d - e + t * (3*(b-d) + e-a)));
                BinaryPrimitives.WriteInt16LittleEndian(output[(i * FrameBytes + c)..],
                    (short)Math.Clamp(Math.Round(v), short.MinValue, short.MaxValue));
            }
        }
    }

    private int volume=100;
    internal void SetVolume(int percent) => Volatile.Write(ref volume,Math.Clamp(percent,0,100));

    // Apply gain at the speaker end so even a full listening reserve mutes immediately.
    public int Read(byte[] dst, int offset, int count)
    {
        int bytes=Render(dst,offset,count);
        int level=Volatile.Read(ref volume);
        if (level==100) return bytes;
        var samples=dst.AsSpan(offset,bytes);
        if (level==0) samples.Clear();
        else for(int i=0;i<bytes;i+=2)
        {
            int sample=BinaryPrimitives.ReadInt16LittleEndian(samples[i..]);
            BinaryPrimitives.WriteInt16LittleEndian(samples[i..],(short)(sample*level/100));
        }
        return bytes;
    }

    private int Render(byte[] dst, int offset, int count)
    {
        if (count % FrameBytes != 0) throw new ArgumentException("Expected stereo frames");
        Span<byte> output = dst.AsSpan(offset, count);
        lock (gate)
        {
            reads++;
            lastRead = Environment.TickCount64;
            int frames = count / FrameBytes;
            int adjustment = primed ? Correction(frames) : 0;
            if (adjustment != 0)
            {
                Resample(output, frames, adjustment);
                corrected += adjustment;
                head = (head + frames + adjustment) % RingFrames;
                size -= frames + adjustment;
                return count;
            }
            int take = primed ? Math.Min(size, frames) : 0;
            int bytes = take * FrameBytes;
            int first = Math.Min(bytes, ring.Length - head * FrameBytes);
            ring.AsSpan(head * FrameBytes, first).CopyTo(output);
            ring.AsSpan(0, bytes - first).CopyTo(output[first..]);
            output[bytes..].Clear();
            for (int i = 0; i < take && fadeIn < Fade; ++i)
                Mix(output[(i * FrameBytes)..], default, ++fadeIn);
            // Fade even when the final packet ends exactly at the callback boundary.
            if (primed && take == size)
            {
                for (int i = 0; i < Math.Min(take, Fade); ++i)
                    Mix(output[((take - i - 1) * FrameBytes)..], default, i);
                underruns++;
                primed = false;
            }
            head = (head + take) % RingFrames;
            size -= take;
            if (!switching) starved += frames - take;
            return count;
        }
    }
}
