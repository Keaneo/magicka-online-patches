using System;
using Magicka.Revival.Runtime;
using Magicka.GameLogic.Entities;

internal static class Program
{
    private static int assertions;
    private static void Main()
    {
        var host = new Magicka.Network.NetworkServer();
        var client = new Magicka.Network.NetworkClient { ServerID = new SteamWrapper.SteamID(900) };
        var player = new Magicka.GameLogic.Player { IsNetworkGamer = true,
            Gamer = new Magicka.Gamers.NetworkGamer { ClientID = new SteamWrapper.SteamID(11) } };
        var avatar = new Avatar { Player = player, Equipment = new[] { new Attachment(), new Attachment() } };
        player.Avatar = avatar;
        for (int action = 0; action <= 8; action++)
        {
            int parameter = action == 0 ? 1 : 0;
            Check(Allow(host, avatar, 11, action, parameter, 0), "owner input " + action);
            Check(!Allow(host, avatar, 12, action, parameter, 0), "forged owner " + action);
            Check(!Allow(client, avatar, 12, action, parameter, 0), "mesh forged owner " + action);
            Check(Allow(client, avatar, 11, action, parameter, 0), "mesh owner " + action);
            Check(Allow(client, avatar, 900, action, parameter, 0), "host relay " + action);
        }
        Check(Allow(host, avatar, 11, 15, 1, 0), "staff index");
        Check(!Allow(host, avatar, 12, 15, 1, 0), "forged staff input");
        Check(!Allow(host, avatar, 11, 15, -1, 0), "negative item index");
        Check(!Allow(client, avatar, 900, 15, 2, 0), "bad host item index");
        avatar.Equipment[1].Item = null;
        Check(!Allow(host, avatar, 11, 15, 1, 0), "missing equipment item");
        avatar.Equipment[1] = null;
        Check(!Allow(host, avatar, 11, 15, 1, 0), "missing attachment");
        avatar.Equipment = null;
        Check(!Allow(host, avatar, 11, 15, 0, 0), "missing equipment array");
        avatar.Equipment = new[] { new Attachment(), new Attachment() };
        foreach (int effect in new[] { 9, 10, 11, 12, 13, 14, 16, 17, 18, 19 })
            Check(Allow(host, avatar, 12, effect, 0, effect == 16 ? 6 : 0), "replicated effect " + effect);
        Check(Allow(client, avatar, 900, 16, 0, 39), "host polymorph");
        Check(Allow(host, new Character(), 11, 16, 0, 6), "native NPC effects preserved");
        foreach (int action in new[] { 1, 4, 5, 6, 7, 15, 19 })
            Check(!Allow(host, new Character(), 11, action, 0, 0), "unimplemented NPC handler " + action);
        foreach (int effect in new[] { 5, 6, 23, 28 })
            Check(Allow(host, new Character(), 11, 16, 0, effect), "implemented NPC effect " + effect);
        foreach (int effect in new[] { 0, 1, 3, 35, 38, 40, 50 })
            Check(!Allow(host, avatar, 11, 16, 0, effect), "unimplemented avatar effect " + effect);
        Check(!Allow(host, new Character(), 11, 16, 0, 39), "polymorph handler only on avatar");
        Check(Allow(host, new DerivedAvatar { Player = player, Equipment = avatar.Equipment }, 11, 16, 0, 6), "derived avatar effect");
        foreach (int element in new[] { 1, 2, 4, 8, 16, 32, 64, 128, 256, 512, 1024 })
            Check(Allow(host, avatar, 11, 0, element, 0), "known element " + element);
        foreach (int element in new[] { 0, -1, 3, 65535, 2048 })
            Check(!Allow(host, avatar, 11, 0, element, 0), "bad element " + element);
        for (int cast = 0; cast <= 5; cast++) Check(Allow(host, avatar, 11, 1, cast, 0), "cast enum " + cast);
        Check(!Allow(host, avatar, 11, 1, 6, 0), "bad cast enum");
        Check(!Allow(host, avatar, 11, 1, -1, 0), "negative cast enum");
        Check(!Allow(host, avatar, 11, -1, 0, 0), "negative action");
        Check(!Allow(host, avatar, 11, 20, 0, 0), "unknown action");
        Check(!Allow(host, avatar, 11, 16, 0, 51), "unknown Magick enum");
        Check(!Allow(host, avatar, 11, 16, 0, -1), "negative Magick enum");
        foreach (double time in new[] { Double.NaN, Double.PositiveInfinity, Double.NegativeInfinity })
            Check(!NetworkActionGuard.AllowIncomingAction(host, avatar, 11, 0, 1, 0, time), "nonfinite timestamp");
        Check(NetworkActionGuard.AllowIncomingAction(host, avatar, 11, 0, 1, 0, -1000), "no guessed timestamp window");
        Check(!Allow(host, avatar, 0, 0, 1, 0), "zero transport sender");
        Check(!Allow(host, null, 11, 0, 1, 0), "missing actor");
        Check(!Allow(null, avatar, 11, 0, 1, 0), "missing transport interface");
        Check(!Allow(new object(), avatar, 11, 0, 1, 0), "unknown transport role");
        player.IsNetworkGamer = false;
        Check(!Allow(host, avatar, 11, 0, 1, 0), "remote controls host local avatar");
        Check(Allow(client, avatar, 900, 0, 1, 0), "server controls local peer view");
        player.IsNetworkGamer = true; player.Avatar = new Avatar();
        Check(!Allow(host, avatar, 11, 0, 1, 0), "stale avatar input");
        player.Avatar = avatar; player.Gamer = null;
        Check(!Allow(host, avatar, 11, 0, 1, 0), "missing gamer");
        player.Gamer = new object();
        Check(!Allow(host, avatar, 11, 0, 1, 0), "unavailable native identity binding");
        avatar.Player = null;
        Check(Allow(host, avatar, 12, 0, 1, 0), "pre-attachment native queue preserved");
        Check(NetworkActionGuard.DeferredOwnership > 0, "deferred ownership visible");
        Check(NetworkActionGuard.MalformedDrops > 0 && NetworkActionGuard.OwnershipDrops > 0 && NetworkActionGuard.InspectionFailures > 0, "bounded diagnostic counters");
        Console.WriteLine("Revival action guard: " + assertions + " assertions passed (authored fixtures; no game or Steam loaded).");
    }
    private static bool Allow(object network, object character, ulong sender, int action, int p0, int p3)
    { return NetworkActionGuard.AllowIncomingAction(network, character, sender, action, p0, p3, 0); }
    private static void Check(bool value, string label)
    { assertions++; if (!value) throw new Exception("Failed: " + label); }
}
namespace SteamWrapper
{
    public struct SteamID
    {
        private readonly ulong value;
        public SteamID(ulong value) { this.value = value; }
        public ulong AsUInt64 { get { return value; } }
    }
}
namespace Magicka.Network
{
    public sealed class NetworkServer { }
    public sealed class NetworkClient { public SteamWrapper.SteamID ServerID { get; set; } }
}
namespace Magicka.Gamers
{
    public sealed class NetworkGamer { public SteamWrapper.SteamID ClientID { get; set; } }
}
namespace Magicka.GameLogic
{
    public sealed class Player
    {
        public object Gamer { get; set; }
        public bool IsNetworkGamer { get; set; }
        public Entities.Avatar Avatar { get; set; }
    }
}
namespace Magicka.GameLogic.Entities
{
    public class Character { }
    public class Avatar : Character
    {
        public Magicka.GameLogic.Player Player { get; set; }
        public Attachment[] Equipment { get; set; }
    }
    public sealed class DerivedAvatar : Avatar { }
    public sealed class Attachment
    {
        public Attachment() { Item = new object(); }
        public object Item { get; set; }
    }
}
