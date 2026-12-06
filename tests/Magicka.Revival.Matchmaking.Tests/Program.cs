using System;
using System.Collections.Generic;
using Magicka.Revival.Runtime;

internal static class Program
{
    private static int assertions;

    public static int Main()
    {
        try
        {
            SteamWrapper.SteamMatchmaking.Reset();
            Equal(0, MatchmakingPolicy.SelectQuickJoinLobbyIndex(0), "empty native callback remains inert");
            Equal(0, MatchmakingPolicy.SelectQuickJoinLobbyIndex(-1), "negative count remains inert");
            Equal(0, SteamWrapper.SteamMatchmaking.Visited.Count, "empty callbacks do not touch Steam");

            SteamWrapper.SteamMatchmaking.Reset(100, 200, 300);
            Equal(0, MatchmakingPolicy.SelectQuickJoinLobbyIndex(3), "first usable Steam result retains priority");
            Equal(1, SteamWrapper.SteamMatchmaking.Visited.Count, "success stops scan immediately");

            SteamWrapper.SteamMatchmaking.Reset(0, 0, 300);
            Equal(2, MatchmakingPolicy.SelectQuickJoinLobbyIndex(3), "stale first lobbies do not hide later match");
            Equal(3, SteamWrapper.SteamMatchmaking.Visited.Count, "checks through first live server");

            SteamWrapper.SteamMatchmaking.Reset(0, 200);
            SteamWrapper.SteamMatchmaking.PublishedWithoutServer = 0;
            Equal(1, MatchmakingPolicy.SelectQuickJoinLobbyIndex(2), "successful query with zero server ID is skipped");

            SteamWrapper.SteamMatchmaking.Reset(100, 200);
            SteamWrapper.SteamMatchmaking.InvalidLobby = 0;
            Equal(1, MatchmakingPolicy.SelectQuickJoinLobbyIndex(2), "zero lobby ID is skipped");

            SteamWrapper.SteamMatchmaking.Reset(100, 200);
            SteamWrapper.SteamMatchmaking.ThrowIndex = 0;
            Equal(1, MatchmakingPolicy.SelectQuickJoinLobbyIndex(2), "disappearing candidate does not stop scan");

            SteamWrapper.SteamMatchmaking.Reset(0, 0, 0);
            Equal(0, MatchmakingPolicy.SelectQuickJoinLobbyIndex(3), "native fallback retained when no server available");
            Equal(3, SteamWrapper.SteamMatchmaking.Visited.Count, "all available candidates checked");

            SteamWrapper.SteamMatchmaking.Reset(new ulong[11]);
            SteamWrapper.SteamMatchmaking.Servers[10] = 100;
            Equal(0, MatchmakingPolicy.SelectQuickJoinLobbyIndex(Int32.MaxValue), "untrusted counts cannot expand scan");
            Equal(10, SteamWrapper.SteamMatchmaking.Visited.Count, "scan bounded by native requested result cap");

            SteamWrapper.SteamMatchmaking.Reset(0, 200);
            Equal(0, MatchmakingPolicy.SelectQuickJoinLobbyIndex(1), "does not read beyond callback count");
            Equal(1, SteamWrapper.SteamMatchmaking.Visited.Count, "one returned candidate checked once");
            Console.WriteLine("Matchmaking checks passed: " + assertions + " assertions (inert wrapper; no Steam calls).");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 1;
        }
    }

    private static void Equal(int expected, int actual, string message)
    {
        assertions++;
        if (expected != actual) throw new InvalidOperationException(message + ": expected " + expected + ", got " + actual);
    }
}

namespace SteamWrapper
{
    public struct SteamID
    {
        private readonly ulong value;
        public SteamID(ulong value) { this.value = value; }
        public ulong AsUInt64 { get { return value; } }
    }

    public static class SteamMatchmaking
    {
        public static ulong[] Servers;
        public static readonly List<int> Visited = new List<int>();
        public static int ThrowIndex;
        public static int InvalidLobby;
        public static int PublishedWithoutServer;

        public static void Reset(params ulong[] servers)
        {
            Servers = servers; Visited.Clear(); ThrowIndex = -1; InvalidLobby = -1; PublishedWithoutServer = -1;
        }

        public static SteamID GetLobbyByIndex(int index)
        {
            Visited.Add(index);
            if (index == ThrowIndex) throw new InvalidOperationException("Lobby disappeared.");
            if (index < 0 || index >= Servers.Length) throw new IndexOutOfRangeException();
            return new SteamID(index == InvalidLobby ? (ulong)0 : (ulong)(index + 1));
        }

        public static bool GetLobbyGameServer(SteamID lobby, out uint ip, out ushort port, out SteamID server)
        {
            int index = (int)lobby.AsUInt64 - 1;
            ip = 0; port = 27015; server = new SteamID(Servers[index]);
            return Servers[index] != 0 || index == PublishedWithoutServer;
        }
    }
}
