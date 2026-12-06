using System;
using System.IO;
using System.Text;

namespace Magicka.Revival.Runtime
{
    /// <summary>
    /// Reuses the native receive buffer while exposing only the current packet.
    /// Unlike MemoryStream.SetLength, increasing the readable length never clears
    /// bytes that Steam has already written into that shared buffer.
    /// </summary>
    public static class PacketReaderGuard
    {
        public static BinaryReader CreateReader(byte[] receiveBuffer)
        {
            if (receiveBuffer == null) throw new ArgumentNullException("receiveBuffer");
            return new PacketReader(new PacketStream(receiveBuffer));
        }

        // The native caller skips decoding when this returns false. Invalid
        // lengths invalidate the old packet rather than exposing its stale tail.
        public static bool PreparePacket(BinaryReader reader, uint receivedBytes)
        {
            if (reader == null) return false;
            PacketStream stream;
            try { stream = reader.BaseStream as PacketStream; }
            catch (ObjectDisposedException) { return false; }
            return stream != null && stream.Begin(receivedBytes);
        }

        // Used by the injected narrow truncation handler and no-progress guard.
        // It discards this packet, leaving later queued packets to native polling.
        public static void DiscardPacket(BinaryReader reader)
        {
            if (reader == null) return;
            PacketStream stream;
            try { stream = reader.BaseStream as PacketStream; }
            catch (ObjectDisposedException) { return; }
            if (stream != null) stream.Discard();
        }

        private sealed class PacketReader : BinaryReader
        {
            private readonly PacketStream packet;
            internal PacketReader(PacketStream stream) : base(stream) { packet = stream; }

            public override byte[] ReadBytes(int count)
            {
                if (count < 0) { packet.Discard(); throw new FormatException("Negative byte count in packet."); }
                if (count > packet.Length - packet.Position) { packet.Discard(); throw new EndOfStreamException(); }
                return base.ReadBytes(count);
            }

            public override string ReadString()
            {
                // Validate the entire encoded length before asking the framework to
                // allocate. Decode each string independently, so an incomplete UTF8
                // sequence cannot leak decoder state into the next network packet.
                uint count = 0;
                for (int shift = 0; shift < 35; shift += 7)
                {
                    byte value = ReadByte();
                    if (shift == 28 && value > 7) { packet.Discard(); throw new FormatException("Invalid string length in packet."); }
                    count |= (uint)(value & 127) << shift;
                    if ((value & 128) == 0)
                    {
                        if (count > packet.Length - packet.Position) { packet.Discard(); throw new EndOfStreamException(); }
                        return packet.ReadUtf8String((int)count);
                    }
                }
                packet.Discard(); throw new FormatException("Invalid string length in packet.");
            }
        }

        private sealed class PacketStream : Stream
        {
            private readonly byte[] buffer;
            private int length;
            private int position;
            private bool disposed;

            internal PacketStream(byte[] receiveBuffer) { buffer = receiveBuffer; }

            internal bool Begin(uint receivedBytes)
            {
                length = 0;
                position = 0;
                if (disposed || receivedBytes == 0 || receivedBytes > (uint)buffer.Length) return false;
                length = (int)receivedBytes;
                return true;
            }

            internal void Discard() { position = length; }

            internal string ReadUtf8String(int count)
            {
                EnsureOpen();
                string text = Encoding.UTF8.GetString(buffer, position, count);
                position += count;
                return text;
            }

            public override bool CanRead { get { return !disposed; } }
            public override bool CanSeek { get { return !disposed; } }
            public override bool CanWrite { get { return false; } }
            public override long Length { get { EnsureOpen(); return length; } }
            public override long Position
            {
                get { EnsureOpen(); return position; }
                set
                {
                    EnsureOpen();
                    if (value < 0 || value > length) throw new ArgumentOutOfRangeException("value");
                    position = (int)value;
                }
            }

            public override int Read(byte[] destination, int offset, int count)
            {
                EnsureOpen();
                if (destination == null) throw new ArgumentNullException("destination");
                if (offset < 0 || count < 0 || offset > destination.Length - count)
                    throw new ArgumentOutOfRangeException("offset");
                int available = Math.Min(count, length - position);
                if (available > 0) Buffer.BlockCopy(buffer, position, destination, offset, available);
                position += available;
                return available;
            }

            public override int ReadByte()
            {
                EnsureOpen();
                return position < length ? buffer[position++] : -1;
            }

            public override long Seek(long offset, SeekOrigin origin)
            {
                EnsureOpen();
                long basis;
                if (origin == SeekOrigin.Begin) basis = 0;
                else if (origin == SeekOrigin.Current) basis = position;
                else if (origin == SeekOrigin.End) basis = length;
                else throw new ArgumentOutOfRangeException("origin");
                if (offset < -basis || offset > length - basis) throw new IOException("Seek exceeds current packet bounds.");
                position = (int)(basis + offset);
                return position;
            }

            public override void Flush() { EnsureOpen(); }
            public override void SetLength(long value) { throw new NotSupportedException("Receive packets are read-only."); }
            public override void Write(byte[] source, int offset, int count) { throw new NotSupportedException("Receive packets are read-only."); }
            protected override void Dispose(bool disposing) { disposed = true; length = 0; position = 0; base.Dispose(disposing); }
            private void EnsureOpen() { if (disposed) throw new ObjectDisposedException("PacketStream"); }
        }
    }
}
