# Native local-test integration contract

Static investigation on 6 December 2026 used Community Patch 0.0.60, executable SHA-256 `f9457611b5407f40a21548c979c7856d8bc4ef43c9fddcf5c4570494029e347d`. These are inspected hook requirements, not implemented or validated game integration. No game, Steam or native wrapper was executed.

The next development milestone is an explicit, default-off local transport branch on the existing native NetworkServer/NetworkClient. Preserve their concrete types: NetworkManager.get_State and loading/world/menu code recognize those types. Retaining native serialization, batching, synchronization and bounded ReadMessage dispatch is narrower than replacing the abstract interface or overriding every method in a subclass.

## Construction and packet I/O

Preserve Program.Main's normal Steam startup, restart/AppID checks and license handling. This milestone changes only the development session transport and local peer/admission handling. It does not claim Steam-free game boot or prove that two normal Steam initializations can coexist.

The server constructor's Steam game-server initialization/subscription region occupies original IL 0208–02df; native buffers initialize from 02e0. The client constructor sends its first ConnectRequestMessage after setting up its connections/readers/writers, so the local adapter must be ready before that first send.

Inspection found fifteen native SendP2PPacket/ReadP2PPacket/IsP2PPacketAvailable call sites: eight in server methods and seven in client methods. Method families include Update, FlushMessageBuffers, direct SendMessage overloads, targeted SendUdpMessage/SendRaw and FlushUDPBatch. Two session-state queries gate normal queued-send flushing, and two more occur during admission. All need explicit local-mode behavior with unchanged production branches.

Native receive/write buffers are 1,048,576 bytes; per-connection UDP batching uses 4,400 bytes and the MTU constant is 1,100. The current process fixture's 4,096-byte frame limit is intentionally smaller and is not a native transport contract. Preserve actual byte count and sender identity through any bridge. Keep SteamWrapper/Magicka type conversions in injected in-assembly thunks, leaving a separate net35 helper free of game compile-time references.

## Admission and identity

Redirecting packet I/O alone cannot complete native admission:

- Client ReadMessage's ConnectReply branch creates a Steam ticket at original IL 05e9–0628.
- Server ReadMessage queues PendingUser, then submits Steam authentication at 050a.
- The genuine approval callback constructs a connection, timer, writer and sync-point list, and sends game settings/player roster.

Factor common connection setup into a native method that accepts an already admitted peer. The genuine Steam callback must continue to reach it only after normal approval. An independent development handshake may reach it only after validating a local run token, unique peer identity, version, capacity and session rules. Do not impersonate a Steam approval callback or weaken production authentication.

Local identity escapes the network classes. Review NetworkServer.get_ServerID, the server ConnectReply ID, client-connected identity, Player.Join's SteamUser.GetSteamID call at 006b and Player.ServerPlayerJoin's SteamGameServer.GetSteamID call at 00af. Two local endpoints alone do not prevent gamer ID collisions.

## Side effects and shutdown

Local sessions need explicit handling of UpdateGameTags, UpdateLevel, SendUpdatedGameDataToSteam, playing/joinable setters, lobby privacy, lobby-info messages, callback pumping, both Dispose paths and peer CloseConnection. Preserve in-memory playing, readiness and availability changes. Native friend-name/avatar lookups cannot be assumed to recognize development IDs.

Profile/settings isolation is also required: Main resets its working directory and SaveData paths are relative to the game root. The current launcher fixture does not touch any of those files. Steam auto-cloud effects and graphics/audio multi-instance behavior remain unassessed.

## First evidence gate

Before a game launch, build and test the net35 bridge ABI and exact Cecil hook contracts. Require default-off behavior, untouched production paths, CLR 2/I386/reference preservation, stack/readback validation, bounded frames, unique IDs, token rejection, reconnect and cleanup. Inspect upstream again before introducing overlapping fixes.

The first approved in-game test should establish only that two isolated profiles boot normally, adopt native host/client roles, pass local admission and reach the same character-selection roster. Level loading, casting, synchronization, repeated sessions and real Steam matchmaking are later gates. A passing loopback fixture does not satisfy this gate.
