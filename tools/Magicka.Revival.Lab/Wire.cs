using System;
using System.Buffers.Binary;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace Magicka.Revival.Lab;

// A development fixture protocol, not Magicka's native wire format.
internal sealed class WireFault : IOException
{
    internal string Reason { get; }
    internal WireFault(string reason) : base(reason) { Reason = reason; }
}

internal readonly record struct Frame(byte Kind, int Length);
internal sealed class Wire
{
    internal const int MaximumPayload = 4096;
    internal const int HeaderSize = 40;
    internal const byte Hello = 0, Data = 1, Ack = 2;
    private readonly NetworkStream stream;
    private readonly Guid session;
    private readonly byte[] header = new byte[HeaderSize];
    internal byte[] Payload { get; } = new byte[MaximumPayload];

    internal Wire(NetworkStream stream, Guid session) { this.stream = stream; this.session = session; }

    internal async Task<Frame?> Read(ulong sender, uint sequence, CancellationToken cancellation)
    {
        if (!await ReadAll(header, allowCleanEof: true, cancellation)) return null;
        if (!header.AsSpan(0, 4).SequenceEqual("MOL1"u8) || header[4] != 1 || header[5] > Ack ||
            BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(6)) != 0)
            throw new WireFault("header");
        if (new Guid(header.AsSpan(8, 16)) != session) throw new WireFault("session");
        if (BinaryPrimitives.ReadUInt64LittleEndian(header.AsSpan(24)) != sender) throw new WireFault("sender");
        if (BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(32)) != sequence) throw new WireFault("sequence");
        int length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(36));
        // Validate before reading or allocating a peer-controlled payload.
        if (length < 0 || length > MaximumPayload) throw new WireFault("length");
        await ReadAll(Payload.AsMemory(0, length), allowCleanEof: false, cancellation);
        return new Frame(header[5], length);
    }

    private async Task<bool> ReadAll(Memory<byte> destination, bool allowCleanEof, CancellationToken cancellation)
    {
        int position = 0;
        while (position < destination.Length)
        {
            int read = await stream.ReadAsync(destination[position..], cancellation);
            if (read == 0)
            {
                if (allowCleanEof && position == 0) return false;
                throw new WireFault("truncated-frame");
            }
            position += read;
        }
        return true;
    }

    internal async Task Write(byte kind, ulong sender, uint sequence, ReadOnlyMemory<byte> payload,
        bool fragmented, CancellationToken cancellation, Guid? sessionOverride = null, int? lengthOverride = null)
    {
        byte[] prefix = new byte[HeaderSize];
        "MOL1"u8.CopyTo(prefix);
        prefix[4] = 1; prefix[5] = kind;
        (sessionOverride ?? session).TryWriteBytes(prefix.AsSpan(8, 16));
        BinaryPrimitives.WriteUInt64LittleEndian(prefix.AsSpan(24), sender);
        BinaryPrimitives.WriteUInt32LittleEndian(prefix.AsSpan(32), sequence);
        BinaryPrimitives.WriteInt32LittleEndian(prefix.AsSpan(36), lengthOverride ?? payload.Length);
        await WriteAll(prefix, fragmented, cancellation);
        await WriteAll(payload, fragmented, cancellation);
    }

    private async Task WriteAll(ReadOnlyMemory<byte> bytes, bool fragmented, CancellationToken cancellation)
    {
        if (!fragmented) { await stream.WriteAsync(bytes, cancellation); return; }
        // Deliberately split writes across both header and payload boundaries.
        int[] chunks = { 1, 2, 7, 31 };
        int position = 0, index = 0;
        while (position < bytes.Length)
        {
            int size = Math.Min(chunks[index++ % chunks.Length], bytes.Length - position);
            await stream.WriteAsync(bytes.Slice(position, size), cancellation);
            position += size;
            await Task.Delay(1, cancellation);
        }
    }
}
