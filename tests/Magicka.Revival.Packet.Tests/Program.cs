using System;
using System.IO;
using Magicka.Revival.Runtime;

internal static class Program
{
    private static int assertions;

    private static void Main()
    {
        byte[] buffer = new byte[128];
        for (int i = 0; i < buffer.Length; i++) buffer[i] = (byte)(i + 1);
        using (BinaryReader reader = PacketReaderGuard.CreateReader(buffer))
        {
            Stream stream = reader.BaseStream;
            Check(stream.Length == 0, "Unprepared buffer must be unreadable.");
            End(() => reader.ReadByte());

            Check(PacketReaderGuard.PreparePacket(reader, 8), "Long packet rejected.");
            Check(reader.ReadInt64() != 0, "Long packet payload missing.");
            End(() => reader.ReadByte());

            Check(PacketReaderGuard.PreparePacket(reader, 1), "Short packet rejected.");
            Check(reader.ReadByte() == 1, "Short packet incorrect.");
            End(() => reader.ReadInt32());
            Check(stream.Position == 1 && stream.Length == 1, "Short packet exposed stale tail.");

            // Steam writes a new, longer packet before PreparePacket is called.
            // Growing a MemoryStream's Length here would erase bytes 1..63.
            for (int i = 0; i < 64; i++) buffer[i] = (byte)(128 + i);
            Check(PacketReaderGuard.PreparePacket(reader, 64), "Longer packet rejected.");
            Check(Object.ReferenceEquals(stream, reader.BaseStream), "Per-packet stream allocation.");
            End(() => reader.ReadBytes(100));
            Check(stream.Position == stream.Length, "A swallowed oversized read left payload bytes dispatchable.");
            Check(PacketReaderGuard.PreparePacket(reader, 64), "Retry fixture rejected.");
            byte[] copy = reader.ReadBytes(64);
            Check(copy.Length == 64, "Bulk read exposed bytes after packet.");
            for (int i = 0; i < copy.Length; i++) Check(copy[i] == 128 + i, "Prepare erased received bytes.");
            Check(stream.Position == 64, "Bulk read progress incorrect.");
            End(() => reader.ReadDouble());
            Check(stream.Seek(-1, SeekOrigin.End) == 63 && reader.ReadByte() == 191, "Bounded seek failed.");
            Reject<IOException>(() => stream.Seek(1, SeekOrigin.End));
            Reject<IOException>(() => stream.Seek(long.MaxValue, SeekOrigin.Current));
            Reject<IOException>(() => stream.Seek(long.MinValue, SeekOrigin.Current));
            Reject<ArgumentOutOfRangeException>(() => stream.Position = 65);
            Reject<NotSupportedException>(() => stream.SetLength(128));
            Reject<NotSupportedException>(() => stream.WriteByte(0));

            Check(PacketReaderGuard.PreparePacket(reader, 16), "Valid packet rejected.");
            reader.ReadByte();
            PacketReaderGuard.DiscardPacket(reader);
            Check(stream.Position == stream.Length, "Malformed packet was not discarded.");
            End(() => reader.ReadInt32());
            Check(!PacketReaderGuard.PreparePacket(reader, 129), "Oversized count accepted.");
            Check(stream.Position == 0 && stream.Length == 0, "Bad length retained previous packet.");
            Check(!PacketReaderGuard.PreparePacket(reader, uint.MaxValue), "Overflow count accepted.");
            Check(!PacketReaderGuard.PreparePacket(reader, 0), "Zero packet accepted.");

            // Length prefixes must be checked before allocating hostile amounts.
            buffer[0] = 255; buffer[1] = 255; buffer[2] = 255; buffer[3] = 255; buffer[4] = 7;
            Check(PacketReaderGuard.PreparePacket(reader, 5), "Length fixture rejected.");
            End(() => reader.ReadString());
            Check(stream.Position == stream.Length, "A swallowed oversized string left payload bytes dispatchable.");
            Check(PacketReaderGuard.PreparePacket(reader, 5), "Length fixture rejected.");
            End(() => reader.ReadBytes(int.MaxValue));
            Reject<FormatException>(() => reader.ReadBytes(-1));
            buffer[4] = 8;
            Check(PacketReaderGuard.PreparePacket(reader, 5), "Length fixture rejected.");
            Reject<FormatException>(() => reader.ReadString());

            // The native server catches IOException internally. Even when that
            // catch swallows truncation, remaining payload cannot become packets.
            buffer[0] = 6; buffer[1] = 46; buffer[2] = 128;
            Check(PacketReaderGuard.PreparePacket(reader, 3), "Swallowed-truncation fixture rejected.");
            try { reader.ReadString(); } catch (IOException) { }
            Check(stream.Position == 3, "String tail survived swallowed IOException.");
            End(() => reader.ReadByte());

            string[] texts = { "", "Magicka", "wizard \u2603", "\u00e9\u4e2d\ud83d\udd25" };
            foreach (string text in texts)
            {
                using (MemoryStream output = new MemoryStream(buffer, true))
                using (BinaryWriter writer = new BinaryWriter(output))
                {
                    writer.Write(text);
                    writer.Flush();
                    Check(PacketReaderGuard.PreparePacket(reader, (uint)output.Position), "String fixture rejected.");
                }
                Check(reader.ReadString() == text, "Valid UTF8 string changed.");
                End(() => reader.ReadByte());
            }
            buffer[0] = 1; buffer[1] = 0xe2;
            Check(PacketReaderGuard.PreparePacket(reader, 2), "UTF8 fixture rejected.");
            reader.ReadString();
            buffer[0] = 1; buffer[1] = (byte)'A';
            Check(PacketReaderGuard.PreparePacket(reader, 2), "UTF8 reuse fixture rejected.");
            Check(reader.ReadString() == "A", "Decoder state escaped into next packet.");

            // A varied sequence catches reuse mistakes independent of packet order.
            Random random = new Random(42910);
            for (int iteration = 0; iteration < 2000; iteration++)
            {
                int count = random.Next(1, buffer.Length + 1);
                random.NextBytes(buffer);
                byte[] expected = (byte[])buffer.Clone();
                Check(PacketReaderGuard.PreparePacket(reader, (uint)count), "Reuse rejected packet.");
                for (int i = 0; i < count; i++) Check(reader.ReadByte() == expected[i], "Reuse corrupted payload.");
                End(() => reader.ReadByte());
                Check(stream.Position == count && stream.Length == count, "Reuse boundary mismatch.");
            }
        }

        Check(!PacketReaderGuard.PreparePacket(null, 1), "Null reader accepted.");
        PacketReaderGuard.DiscardPacket(null);
        using (BinaryReader ordinary = new BinaryReader(new MemoryStream(buffer)))
        {
            Check(!PacketReaderGuard.PreparePacket(ordinary, 1), "Unbounded reader silently accepted.");
            PacketReaderGuard.DiscardPacket(ordinary);
            Check(ordinary.BaseStream.Position == 0, "Foreign reader was modified.");
        }
        BinaryReader disposed = PacketReaderGuard.CreateReader(buffer);
        disposed.Close();
        Check(!PacketReaderGuard.PreparePacket(disposed, 1), "Disposed reader accepted.");
        PacketReaderGuard.DiscardPacket(disposed);
        Console.WriteLine("Packet reader checks passed: " + assertions + " assertions. No game or Steam calls.");
    }

    private static void End(Action action) { Reject<EndOfStreamException>(action); }
    private static void Check(bool condition, string message) { assertions++; if (!condition) throw new Exception(message); }
    private static void Reject<T>(Action action) where T : Exception
    {
        assertions++;
        try { action(); } catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name + ".");
    }
}
