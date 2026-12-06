using System;
using System.Reflection;

namespace Magicka.Revival.Runtime
{
    // Quick Join asks Steam for ten ordered matches, but the native callback only
    // examines index zero. A lobby can be returned before it publishes a server.
    // Keep Steam's ordering and native connection handling, skipping such entries.
    public static class MatchmakingPolicy
    {
        public const int MaximumCandidates = 10;
        private static readonly object BindingLock = new object();
        private static SteamMatchmakingBinding binding;

        public static int SelectQuickJoinLobbyIndex(int count)
        {
            if (count <= 0) return 0;
            SteamMatchmakingBinding current;
            try
            {
                lock (BindingLock)
                {
                    if (binding == null) binding = BindLoadedWrapper();
                    current = binding;
                }
            }
            catch (Exception) { return 0; }
            if (current == null) return 0;

            int limit = Math.Min(count, MaximumCandidates);
            for (int index = 0; index < limit; index++)
            {
                try
                {
                    if (current.HasPublishedServer(index)) return index;
                }
                catch (Exception)
                {
                    // A disappearing lobby must not hide a later valid match.
                    // The native callback rechecks the selected server as well.
                }
            }
            // Preserve the native fallback (including its LAN query) when none
            // have a server, or when the wrapper could not be bound safely.
            return 0;
        }

        private static SteamMatchmakingBinding BindLoadedWrapper()
        {
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
                if (assembly.GetName().Name == "SteamWrapper")
                    return new SteamMatchmakingBinding(assembly);
            return null;
        }

        private sealed class SteamMatchmakingBinding
        {
            private readonly Type steamId;
            private readonly PropertyInfo idValue;
            private readonly MethodInfo getLobby;
            private readonly MethodInfo getServer;

            public SteamMatchmakingBinding(Assembly assembly)
            {
                // Never load the mixed-mode Steam wrapper or initialize Steam.
                steamId = assembly.GetType("SteamWrapper.SteamID", true);
                Type matchmaking = assembly.GetType("SteamWrapper.SteamMatchmaking", true);
                if (!steamId.IsValueType) throw new InvalidOperationException("Unsupported SteamID type.");
                idValue = steamId.GetProperty("AsUInt64", BindingFlags.Public | BindingFlags.Instance);
                if (idValue == null || idValue.PropertyType != typeof(ulong) ||
                    idValue.GetGetMethod() == null || idValue.GetIndexParameters().Length != 0)
                    throw new InvalidOperationException("Unsupported SteamID value accessor.");
                getLobby = matchmaking.GetMethod("GetLobbyByIndex", BindingFlags.Public | BindingFlags.Static,
                    null, new Type[] { typeof(int) }, null);
                getServer = matchmaking.GetMethod("GetLobbyGameServer", BindingFlags.Public | BindingFlags.Static,
                    null, new Type[] { steamId, typeof(uint).MakeByRefType(), typeof(ushort).MakeByRefType(),
                        steamId.MakeByRefType() }, null);
                if (getLobby == null || getLobby.ReturnType != steamId ||
                    getServer == null || getServer.ReturnType != typeof(bool))
                    throw new InvalidOperationException("Unsupported Steam matchmaking methods.");
            }

            public bool HasPublishedServer(int index)
            {
                object lobby = getLobby.Invoke(null, new object[] { index });
                if ((ulong)idValue.GetValue(lobby, null) == 0) return false;
                object[] arguments = new object[] { lobby, (uint)0, (ushort)0, Activator.CreateInstance(steamId) };
                return (bool)getServer.Invoke(null, arguments) &&
                    (ulong)idValue.GetValue(arguments[3], null) != 0;
            }
        }
    }
}
