using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Magicka.Revival.Runtime;

namespace Magicka.Revival.Lab;

internal sealed record PeerConfig(string Role, string Scenario, Guid Session, string Token, int Port);
internal sealed record Ready(int Port, int ProcessId, Guid Session);
internal sealed class PeerResult
{
    public string Scenario { get; set; }
    public string Role { get; set; }
    public int ProcessId { get; set; } = Environment.ProcessId;
    public bool Success { get; set; }
    public bool Authenticated { get; set; }
    public int AcceptedPackets { get; set; }
    public int RejectedPackets { get; set; }
    public int Acknowledgements { get; set; }
    public string ExpectedRejection { get; set; }
    public bool ObservedDisconnect { get; set; }
    public bool SharedReaderExhausted { get; set; }
    public string Error { get; set; }
}

internal static class Peers
{
    internal static readonly string[] Scenarios = {
        "baseline", "fragmented", "delayed", "burst", "stale-tail",
        "oversized-length", "forged-sender", "wrong-session", "replayed-sequence",
        "bad-auth", "truncated-frame", "clean-disconnect"
    };

    internal static async Task<int> Run()
    {
        PeerResult result = new PeerResult();
        try
        {
            using CancellationTokenSource deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            string configuration = await Console.In.ReadLineAsync(deadline.Token) ?? throw new InvalidDataException("Missing private configuration.");
            PeerConfig config = JsonSerializer.Deserialize<PeerConfig>(configuration) ?? throw new InvalidDataException("Invalid private configuration.");
            result.Role = config.Role; result.Scenario = config.Scenario;
            byte[] token = Convert.FromBase64String(config.Token);
            if (token.Length != 32 || config.Session == Guid.Empty || Array.IndexOf(Scenarios, config.Scenario) < 0 ||
                (config.Role != "host" && config.Role != "client") || config.Port < 0 || config.Port > 65535)
                throw new InvalidDataException("Unsupported peer configuration.");
            if (config.Role == "host") await Host(config, token, result, deadline.Token);
            else await Client(config, token, result, deadline.Token);
            result.Success = true;
        }
        catch (Exception error) { result.Error = error.GetType().Name + ": " + error.Message; }
        Console.WriteLine(JsonSerializer.Serialize(result));
        return result.Success ? 0 : 1;
    }

    private static async Task Host(PeerConfig config, byte[] token, PeerResult result, CancellationToken cancellation)
    {
        TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start(1);
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            Console.WriteLine(JsonSerializer.Serialize(new Ready(port, Environment.ProcessId, config.Session)));
            using TcpClient peer = await listener.AcceptTcpClientAsync(cancellation);
            peer.NoDelay = true;
            if (peer.Client.RemoteEndPoint is not IPEndPoint remote || !IPAddress.IsLoopback(remote.Address))
                throw new InvalidDataException("Peer is not local.");
            Wire wire = new Wire(peer.GetStream(), config.Session);
            string expectedFault = ExpectedFault(config.Scenario);
            try
            {
                Frame hello = await wire.Read(2, 0, cancellation) ?? throw new WireFault("missing-hello");
                if (hello.Kind != Wire.Hello || hello.Length != token.Length ||
                    !CryptographicOperations.FixedTimeEquals(token, wire.Payload.AsSpan(0, hello.Length)))
                    throw new WireFault("authentication");
                result.Authenticated = true;
                await wire.Write(Wire.Ack, 1, 0, new byte[] { 1 }, false, cancellation);
                using BinaryReader reader = PacketReaderGuard.CreateReader(wire.Payload);
                int count = PacketCount(config.Scenario);
                for (uint sequence = 1; sequence <= count; sequence++)
                {
                    Frame? frame = await wire.Read(2, sequence, cancellation);
                    if (frame == null)
                    {
                        if (config.Scenario != "clean-disconnect") throw new WireFault("unexpected-disconnect");
                        result.ObservedDisconnect = true;
                        return;
                    }
                    if (frame.Value.Kind != Wire.Data) throw new WireFault("kind");
                    if (!PacketReaderGuard.PreparePacket(reader, (uint)frame.Value.Length)) throw new WireFault("packet-bound");
                    bool malformed = config.Scenario == "stale-tail" && sequence == 2;
                    byte acknowledgement = 1;
                    try
                    {
                        Check(reader.ReadByte() == 0x31 && reader.ReadInt32() == sequence, "Lab packet identity differs.");
                        string text = reader.ReadString();
                        int bytes = reader.ReadInt32();
                        byte[] payload = reader.ReadBytes(bytes);
                        Check(!malformed, "Truncated string consumed stale data.");
                        Check(text == Text(config.Scenario, sequence) && payload.Length == DataLength(sequence), "Packet content differs.");
                        for (int i = 0; i < payload.Length; i++) Check(payload[i] == (byte)(i ^ sequence), "Byte payload differs.");
                        Check(reader.BaseStream.Position == reader.BaseStream.Length, "Trailing bytes in lab packet.");
                        result.AcceptedPackets++;
                    }
                    catch (EndOfStreamException) when (malformed)
                    {
                        Check(reader.BaseStream.Position == reader.BaseStream.Length, "Malformed packet tail was not invalidated.");
                        result.SharedReaderExhausted = true;
                        result.RejectedPackets++;
                        acknowledgement = 2;
                    }
                    await wire.Write(Wire.Ack, 1, sequence, new byte[] { acknowledgement }, false, cancellation);
                }
                Check(expectedFault == null, "Expected frame rejection was not observed.");
            }
            catch (WireFault fault) when (fault.Reason == expectedFault)
            {
                result.ExpectedRejection = fault.Reason;
            }
        }
        finally { listener.Stop(); }
    }

    private static async Task Client(PeerConfig config, byte[] token, PeerResult result, CancellationToken cancellation)
    {
        using TcpClient peer = new TcpClient(AddressFamily.InterNetwork);
        peer.NoDelay = true;
        await peer.ConnectAsync(IPAddress.Loopback, config.Port, cancellation);
        Wire wire = new Wire(peer.GetStream(), config.Session);
        if (config.Scenario == "bad-auth") token[0] ^= 0xff;
        await wire.Write(Wire.Hello, 2, 0, token, config.Scenario == "fragmented", cancellation);
        if (config.Scenario == "bad-auth") { await ExpectDisconnect(wire, 0, result, cancellation); return; }
        Frame greeting = await wire.Read(1, 0, cancellation) ?? throw new InvalidDataException("Host disconnected before admission.");
        Check(greeting.Kind == Wire.Ack && greeting.Length == 1 && wire.Payload[0] == 1, "Invalid admission.");
        result.Authenticated = true;
        if (config.Scenario == "clean-disconnect")
        {
            peer.Client.Shutdown(SocketShutdown.Send);
            await ExpectDisconnect(wire, 1, result, cancellation);
            return;
        }

        int count = PacketCount(config.Scenario);
        for (uint sequence = 1; sequence <= count; sequence++)
        {
            byte[] packet = Packet(config.Scenario, sequence);
            if (config.Scenario == "delayed") await Task.Delay(10, cancellation);
            switch (config.Scenario)
            {
                case "oversized-length":
                    await wire.Write(Wire.Data, 2, sequence, ReadOnlyMemory<byte>.Empty, false, cancellation, lengthOverride: Wire.MaximumPayload + 1);
                    await ExpectDisconnect(wire, sequence, result, cancellation); return;
                case "forged-sender":
                    await wire.Write(Wire.Data, 3, sequence, ReadOnlyMemory<byte>.Empty, false, cancellation);
                    await ExpectDisconnect(wire, sequence, result, cancellation); return;
                case "wrong-session":
                    await wire.Write(Wire.Data, 2, sequence, ReadOnlyMemory<byte>.Empty, false, cancellation, sessionOverride: Guid.Empty);
                    await ExpectDisconnect(wire, sequence, result, cancellation); return;
                case "truncated-frame":
                    await wire.Write(Wire.Data, 2, sequence, new byte[] { 0x31, 0 }, false, cancellation, lengthOverride: 64);
                    peer.Client.Shutdown(SocketShutdown.Send);
                    await ExpectDisconnect(wire, sequence, result, cancellation); return;
                default:
                    await wire.Write(Wire.Data, 2, sequence, packet, config.Scenario == "fragmented", cancellation);
                    break;
            }
            if (config.Scenario != "burst") await ReadAcknowledgement(wire, config.Scenario, sequence, result, cancellation);
            if (config.Scenario == "replayed-sequence")
            {
                await wire.Write(Wire.Data, 2, sequence, ReadOnlyMemory<byte>.Empty, false, cancellation);
                await ExpectDisconnect(wire, sequence + 1, result, cancellation); return;
            }
        }
        if (config.Scenario == "burst")
            for (uint sequence = 1; sequence <= count; sequence++) await ReadAcknowledgement(wire, config.Scenario, sequence, result, cancellation);
    }

    private static async Task ReadAcknowledgement(Wire wire, string scenario, uint sequence, PeerResult result, CancellationToken cancellation)
    {
        Frame ack = await wire.Read(1, sequence, cancellation) ?? throw new InvalidDataException("Host disconnected before acknowledgement.");
        byte expected = scenario == "stale-tail" && sequence == 2 ? (byte)2 : (byte)1;
        Check(ack.Kind == Wire.Ack && ack.Length == 1 && wire.Payload[0] == expected, "Wrong application acknowledgement.");
        result.Acknowledgements++;
    }

    private static async Task ExpectDisconnect(Wire wire, uint sequence, PeerResult result, CancellationToken cancellation)
    {
        Check(await wire.Read(1, sequence, cancellation) == null, "Expected peer closure was not observed.");
        result.ObservedDisconnect = true;
    }

    internal static int PacketCount(string scenario) => scenario == "burst" ? 32 :
        scenario is "baseline" or "fragmented" or "delayed" or "stale-tail" ? 3 :
        scenario == "replayed-sequence" ? 2 : 1;
    internal static string ExpectedFault(string scenario) => scenario switch {
        "oversized-length" => "length", "forged-sender" => "sender", "wrong-session" => "session",
        "replayed-sequence" => "sequence", "bad-auth" => "authentication", "truncated-frame" => "truncated-frame", _ => null
    };
    private static int DataLength(uint sequence) => sequence == 3 ? 256 : 128;
    private static string Text(string scenario, uint sequence) => new string((char)('a' + sequence % 20), sequence == 3 ? 384 : 200) + " co-op λ 雪 " + scenario;
    private static byte[] Packet(string scenario, uint sequence)
    {
        using MemoryStream bytes = new MemoryStream();
        using BinaryWriter writer = new BinaryWriter(bytes, Encoding.UTF8, true);
        writer.Write((byte)0x31); writer.Write((int)sequence);
        if (scenario == "stale-tail" && sequence == 2)
        {
            // Valid lab prefix, then encoded string length 100 with only 2 bytes.
            writer.Write((byte)100); writer.Write((byte)'a'); writer.Write((byte)'b');
        }
        else
        {
            writer.Write(Text(scenario, sequence));
            writer.Write(DataLength(sequence));
            for (int i = 0; i < DataLength(sequence); i++) writer.Write((byte)(i ^ sequence));
        }
        writer.Flush();
        return bytes.ToArray();
    }
    private static void Check(bool condition, string message) { if (!condition) throw new InvalidDataException(message); }
}
