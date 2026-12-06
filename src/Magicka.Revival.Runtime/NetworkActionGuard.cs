using System;
using System.Reflection;
using System.Threading;

namespace Magicka.Revival.Runtime
{
    /// <summary>
    /// Narrow validation for the pinned native CharacterActionMessage receive paths.
    /// This does not inspect processes, attest peers, ban users, or alter the protocol.
    /// </summary>
    public static class NetworkActionGuard
    {
        private static long malformedDrops, ownershipDrops, inspectionFailures, deferredOwnership;
        private static readonly object bindingLock = new object();
        private static AvatarBinding avatarBinding;
        private static PropertyBinding playerBinding, gamerBinding, serverBinding, idBinding;

        public static long MalformedDrops { get { return Interlocked.Read(ref malformedDrops); } }
        public static long OwnershipDrops { get { return Interlocked.Read(ref ownershipDrops); } }
        public static long InspectionFailures { get { return Interlocked.Read(ref inspectionFailures); } }
        public static long DeferredOwnership { get { return Interlocked.Read(ref deferredOwnership); } }

        /// <summary>
        /// sender is the Steam transport sender passed to native ReadMessage, not a
        /// field supplied inside CharacterActionMessage. networkInterface is its this.
        /// </summary>
        public static bool AllowIncomingAction(object networkInterface, object character, ulong sender,
            int action, int parameter0, int parameter3, double timestamp)
        {
            if (character == null || sender == 0 || action < 0 || action > 19 ||
                Double.IsNaN(timestamp) || Double.IsInfinity(timestamp) ||
                (action == 0 && !KnownConjuredElement(parameter0)) ||
                (action == 1 && (parameter0 < 0 || parameter0 > 5)))
                return DropMalformed();

            bool isAvatar = IsAvatar(character.GetType());
            // These are the handlers implemented by the pinned Character/Avatar
            // switches. Their default branches throw, including for most otherwise
            // valid Magick enum IDs (ordinary casting uses a different message).
            if (!isAvatar && (action == 1 || (action >= 4 && action <= 7) || action == 15 || action == 19))
                return DropMalformed();
            if (action == 16 && parameter3 != 5 && parameter3 != 6 && parameter3 != 23 && parameter3 != 28 &&
                !(isAvatar && parameter3 == 39)) return DropMalformed();

            if (!isAvatar) return true;
            try
            {
                AvatarBinding avatar = GetAvatarBinding(character.GetType());
                if (action == 15)
                {
                    Array equipment = avatar.Equipment.GetValue(character, null) as Array;
                    if (equipment == null || parameter0 < 0 || parameter0 >= equipment.Length) return DropMalformed();
                    object attachment = equipment.GetValue(parameter0);
                    if (attachment == null || RequiredProperty(attachment.GetType(), "Item").GetValue(attachment, null) == null)
                        return DropMalformed();
                }

                // Grip, release, entangle, movement, shields, scripted events and
                // Magick effects can legitimately target another player's avatar.
                // Preserve those paths until their individual authority is proven.
                if (!IsPlayerInput(action)) return true;
                if (networkInterface == null) return DropOwnership();
                string role = networkInterface.GetType().FullName;
                if (role != "Magicka.Network.NetworkClient" && role != "Magicka.Network.NetworkServer")
                    return DropOwnership();
                if (role == "Magicka.Network.NetworkClient")
                {
                    object server = Read(ref serverBinding, networkInterface, "ServerID");
                    if (sender == SteamId(server)) return true;
                }

                object player = avatar.Player.GetValue(character, null);
                // Native Avatar.NetworkAction queues until the avatar is attached to
                // its Player. Preserve that startup ordering; the authority check is
                // intentionally limited to attached avatars, not an attestation claim.
                if (player == null) { Interlocked.Increment(ref deferredOwnership); return true; }
                PropertyBinding fields = playerBinding;
                if (fields == null || fields.Type != player.GetType())
                    fields = GetBinding(ref playerBinding, player.GetType(), "Gamer", "IsNetworkGamer", "Avatar");
                if (!Object.ReferenceEquals(fields.Properties[2].GetValue(player, null), character)) return DropOwnership();
                if (!(bool)fields.Properties[1].GetValue(player, null)) return DropOwnership();
                object gamer = fields.Properties[0].GetValue(player, null);
                if (gamer == null) return DropOwnership();
                object client = Read(ref gamerBinding, gamer, "ClientID");
                return sender == SteamId(client) || DropOwnership();
            }
            catch (Exception)
            {
                // A failed optional reflection binding cannot escape the packet pump.
                // No per-packet file or network logging: floods stay bounded in memory.
                Interlocked.Increment(ref inspectionFailures);
                return false;
            }
        }

        private static bool KnownConjuredElement(int element)
        {
            // Includes the native Ice/Steam/Poison elements; no Endless unlock policy.
            return element > 0 && element <= 1024 && (element & (element - 1)) == 0;
        }
        private static bool IsPlayerInput(int action) { return action <= 8 || action == 15; }
        private static bool IsAvatar(Type type)
        {
            while (type != null)
            {
                if (type.FullName == "Magicka.GameLogic.Entities.Avatar") return true;
                type = type.BaseType;
            }
            return false;
        }
        private static bool DropMalformed() { Interlocked.Increment(ref malformedDrops); return false; }
        private static bool DropOwnership() { Interlocked.Increment(ref ownershipDrops); return false; }
        private static ulong SteamId(object value)
        {
            return value == null ? 0 : (ulong)Read(ref idBinding, value, "AsUInt64");
        }
        private static object Read(ref PropertyBinding cache, object value, string name)
        {
            PropertyBinding fields = cache;
            if (fields == null || fields.Type != value.GetType()) fields = GetBinding(ref cache, value.GetType(), name);
            return fields.Properties[0].GetValue(value, null);
        }
        private static PropertyBinding GetBinding(ref PropertyBinding cache, Type type, params string[] names)
        {
            lock (bindingLock)
            {
                if (cache == null || cache.Type != type) cache = new PropertyBinding(type, names);
                return cache;
            }
        }
        private static AvatarBinding GetAvatarBinding(Type type)
        {
            AvatarBinding cached = avatarBinding;
            if (cached != null && cached.Type == type) return cached;
            lock (bindingLock)
            {
                if (avatarBinding == null || avatarBinding.Type != type) avatarBinding = new AvatarBinding(type);
                return avatarBinding;
            }
        }
        private static PropertyInfo RequiredProperty(Type type, string name)
        {
            PropertyInfo result = type.GetProperty(name, BindingFlags.Instance | BindingFlags.Public);
            if (result == null || result.GetIndexParameters().Length != 0 || result.GetGetMethod() == null)
                throw new MissingMemberException(type.FullName, name);
            return result;
        }
        private sealed class AvatarBinding
        {
            public readonly Type Type;
            public readonly PropertyInfo Player, Equipment;
            public AvatarBinding(Type type)
            {
                Type = type; Player = RequiredProperty(type, "Player"); Equipment = RequiredProperty(type, "Equipment");
            }
        }
        private sealed class PropertyBinding
        {
            public readonly Type Type;
            public readonly PropertyInfo[] Properties;
            public PropertyBinding(Type type, string[] names)
            {
                Type = type; Properties = new PropertyInfo[names.Length];
                for (int i = 0; i < names.Length; i++) Properties[i] = RequiredProperty(type, names[i]);
            }
        }
    }
}
