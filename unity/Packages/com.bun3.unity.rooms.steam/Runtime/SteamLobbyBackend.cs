using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using Cysharp.Threading.Tasks;
using Steamworks;

namespace Bun3.Unity.Rooms.Steam
{
    /// <summary>
    /// Rooms as invisible Steam lobbies. Room codes are searched worldwide through lobby data; friends join
    /// through the overlay invite or "Join Game", which arrive as <see cref="JoinRequested"/>. Construct after
    /// <c>SteamRuntime.Initialize</c>. While Steam is not initialized every call fails with
    /// <see cref="RoomFailure.ServiceUnavailable"/>. Main thread only.
    /// </summary>
    public sealed class SteamLobbyBackend : IRoomBackend, IDisposable
    {
        /// <summary>Lobby data key holding the room code.</summary>
        public const string CodeKey = "bun3.code";

        /// <summary>Lobby data key holding the room version string.</summary>
        public const string VersionKey = "bun3.ver";

        /// <summary>Lobby data key holding the room name.</summary>
        public const string NameKey = "bun3.name";

        /// <summary>Lobby data key the owner sets to <c>"0"</c> while the room is closed to new members.</summary>
        public const string OpenKey = "bun3.open";

        /// <summary>Member data key holding each member's join time (Steam server time).</summary>
        public const string JoinedKey = "bun3.joined";

        /// <summary>Lobby data key the owner sets to <c>"1"</c> while the room is public.</summary>
        public const string PublicKey = "bun3.public";

        /// <summary>Lobby data key holding the member count; the owner keeps it current for lobby lists.</summary>
        public const string MembersKey = "bun3.members";

        /// <summary>Lobby data key holding the capacity, for lobby lists.</summary>
        public const string MaxKey = "bun3.max";

        internal const string ConnectKey = "connect";
        internal const string ConnectCommand = "+connect_lobby";
        private const int MaxCodeAttempts = 5;
        private readonly ISteamLobbyApi _api;
        private SteamLobbyRoom _current;
        private bool _inFlight;

        /// <summary>Creates a backend on the initialized Steam client.</summary>
        public SteamLobbyBackend()
            : this(new SteamLobbyApi())
        {
        }

        internal SteamLobbyBackend(ISteamLobbyApi api)
        {
            _api = api;
            api.LobbyJoinRequested += OnLobbyJoinRequested;
            api.RichPresenceJoinRequested += OnRichPresenceJoinRequested;
            api.LobbyEntered += OnLobbyEntered;
            // Raised next frame so the creator can subscribe first.
            if (TryParseConnect(api.CommandLine, out string launchLobby))
            {
                UniTask.Post(() => JoinRequested?.Invoke(launchLobby));
            }
        }

        /// <inheritdoc/>
        public event Action<string> JoinRequested;

        /// <summary>Creates an invisible lobby with an unused code. Gives up after five code collisions.</summary>
        public async UniTask<IRoom> CreateAsync(
            RoomCreateOptions options,
            CancellationToken cancellationToken = default
        )
        {
            EnsureReady();
            _inFlight = true;
            try
            {
                RoomCode code = default;
                bool unique = false;
                for (int attempt = 0; attempt < MaxCodeAttempts && !unique; attempt++)
                {
                    code = RoomCode.Generate();
                    int found = await _api.FindLobbiesAsync(CodeFilter(code), false, 1, cancellationToken);
                    if (found < 0)
                    {
                        throw new RoomException(RoomFailure.ServiceUnavailable);
                    }

                    unique = found == 0;
                }

                if (!unique)
                {
                    throw new RoomException(RoomFailure.ServiceUnavailable);
                }

                ulong lobby = await _api.CreateLobbyAsync(options.MaxMembers, cancellationToken);
                if (lobby == 0)
                {
                    throw new RoomException(RoomFailure.ServiceUnavailable);
                }

                _api.SetLobbyData(lobby, CodeKey, code.ToString());
                _api.SetLobbyData(lobby, VersionKey, options.Version ?? string.Empty);
                _api.SetLobbyData(lobby, NameKey, options.Name ?? string.Empty);
                _api.SetLobbyData(lobby, PublicKey, "0");
                _api.SetLobbyData(lobby, MaxKey, options.MaxMembers.ToString(CultureInfo.InvariantCulture));
                _api.SetLobbyData(lobby, MembersKey, "1");
                return Enter(lobby, code);
            }
            finally
            {
                _inFlight = false;
            }
        }

        /// <inheritdoc/>
        public async UniTask<IRoom> JoinByCodeAsync(
            RoomCode code,
            RoomJoinOptions options,
            CancellationToken cancellationToken = default
        )
        {
            EnsureReady();
            _inFlight = true;
            try
            {
                int found = await _api.FindLobbiesAsync(CodeFilter(code), true, 1, cancellationToken);
                if (found < 0)
                {
                    throw new RoomException(RoomFailure.ServiceUnavailable);
                }

                if (found == 0)
                {
                    throw new RoomException(RoomFailure.NotFound);
                }

                return await JoinAsync(_api.GetLobbyByIndex(0), options, cancellationToken);
            }
            finally
            {
                _inFlight = false;
            }
        }

        /// <summary>Joins by decimal lobby SteamID, as delivered by <see cref="JoinRequested"/>.</summary>
        public async UniTask<IRoom> JoinByIdAsync(
            string roomId,
            RoomJoinOptions options,
            CancellationToken cancellationToken = default
        )
        {
            EnsureReady();
            if (!ulong.TryParse(roomId, NumberStyles.None, CultureInfo.InvariantCulture, out ulong lobby) || lobby == 0)
            {
                throw new RoomException(RoomFailure.NotFound);
            }

            _inFlight = true;
            try
            {
                return await JoinAsync(lobby, options, cancellationToken);
            }
            finally
            {
                _inFlight = false;
            }
        }

        /// <summary>
        /// Lists public (or, with <see cref="RoomListOptions.IncludePrivate"/>, all) open lobbies with the same version and a
        /// free slot, worldwide. Allowed while in a room.
        /// Lobbies with an unreadable code or member count are skipped.
        /// </summary>
        public async UniTask<IReadOnlyList<RoomListing>> ListPublicAsync(
            RoomListOptions options,
            CancellationToken cancellationToken = default
        )
        {
            if (!_api.IsAvailable)
            {
                throw new RoomException(RoomFailure.ServiceUnavailable);
            }

            if (_inFlight)
            {
                throw new InvalidOperationException("Another room operation is still running.");
            }

            _inFlight = true;
            try
            {
                var version = new KeyValuePair<string, string>(VersionKey, options.Version ?? string.Empty);
                var filters = options.IncludePrivate
                    ? new[]
                    {
                        version
                    }
                    : new[]
                    {
                        new KeyValuePair<string, string>(PublicKey, "1"),
                        version
                    };
                int found = await _api.FindLobbiesAsync(filters, true, options.Count, cancellationToken);
                if (found < 0)
                {
                    throw new RoomException(RoomFailure.ServiceUnavailable);
                }

                var rooms = new List<RoomListing>(found);
                for (int i = 0; i < found; i++)
                {
                    ulong lobby = _api.GetLobbyByIndex(i);
                    if (
                        !RoomCode.TryNormalize(_api.GetLobbyData(lobby, CodeKey), out _)
                        || !int.TryParse(
                            _api.GetLobbyData(lobby, MembersKey),
                            NumberStyles.None,
                            CultureInfo.InvariantCulture,
                            out int members
                        )
                    )
                    {
                        continue;
                    }

                    int max = int.TryParse(
                        _api.GetLobbyData(lobby, MaxKey),
                        NumberStyles.None,
                        CultureInfo.InvariantCulture,
                        out int limit
                    )
                        ? limit
                        : 0;
                    Dictionary<string, string> data = null;
                    if (options.DataKeys != null)
                    {
                        data = new Dictionary<string, string>(options.DataKeys.Count, StringComparer.Ordinal);
                        for (int k = 0; k < options.DataKeys.Count; k++)
                        {
                            data[options.DataKeys[k]] = _api.GetLobbyData(lobby, options.DataKeys[k]);
                        }
                    }

                    string name = _api.GetLobbyData(lobby, NameKey);
                    rooms.Add(
                        new RoomListing(
                            lobby.ToString(CultureInfo.InvariantCulture),
                            string.IsNullOrEmpty(name) ? null : name,
                            members,
                            max,
                            data,
                            _api.GetLobbyData(lobby, PublicKey) == "1"
                        )
                    );
                }

                return rooms;
            }
            finally
            {
                _inFlight = false;
            }
        }

        /// <summary>Opens the Steam overlay invite dialog for the current room.</summary>
        public bool TryOpenInviteOverlay(IRoom room)
        {
            if (!(room is SteamLobbyRoom lobby) || lobby != _current || !_api.IsAvailable)
            {
                return false;
            }

            _api.OpenInviteDialog(lobby.Lobby);
            return true;
        }

        /// <summary>
        /// Stops listening for Steam callbacks. It does not leave the current room or clear rich presence (Steam clears
        /// both when the API shuts down); call <c>LeaveAsync</c> on the room first.
        /// </summary>
        public void Dispose()
        {
            _api.LobbyJoinRequested -= OnLobbyJoinRequested;
            _api.RichPresenceJoinRequested -= OnRichPresenceJoinRequested;
            _api.LobbyEntered -= OnLobbyEntered;
            (_api as IDisposable)?.Dispose();
        }

        internal static bool TryParseConnect(string text, out string lobbyId)
        {
            lobbyId = null;
            if (string.IsNullOrEmpty(text))
            {
                return false;
            }

            int start = text.IndexOf(ConnectCommand, StringComparison.Ordinal);
            if (start < 0)
            {
                return false;
            }

            start += ConnectCommand.Length;
            while (start < text.Length && text[start] == ' ')
            {
                start++;
            }

            int end = start;
            while (end < text.Length && text[end] >= '0' && text[end] <= '9')
            {
                end++;
            }

            if (
                end == start
                || !ulong.TryParse(
                    text.Substring(start, end - start),
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out ulong lobby
                )
                || lobby == 0
            )
            {
                return false;
            }

            lobbyId = lobby.ToString(CultureInfo.InvariantCulture);
            return true;
        }

        internal void Release(SteamLobbyRoom room)
        {
            if (_current == room)
            {
                _current = null;
            }
        }

        private async UniTask<IRoom> JoinAsync(
            ulong lobby,
            RoomJoinOptions options,
            CancellationToken cancellationToken
        )
        {
            uint response = await _api.JoinLobbyAsync(lobby, cancellationToken);
            if (response != (uint)EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess)
            {
                throw new RoomException(
                    response == (uint)EChatRoomEnterResponse.k_EChatRoomEnterResponseFull ? RoomFailure.Full
                    : response == (uint)EChatRoomEnterResponse.k_EChatRoomEnterResponseError
                        ? RoomFailure.ServiceUnavailable
                    : RoomFailure.NotFound
                );
            }

            if (
                !string.Equals(
                    _api.GetLobbyData(lobby, VersionKey),
                    options.Version ?? string.Empty,
                    StringComparison.Ordinal
                )
            )
            {
                _api.LeaveLobby(lobby);
                throw new RoomException(RoomFailure.VersionMismatch);
            }

            if (!RoomCode.TryNormalize(_api.GetLobbyData(lobby, CodeKey), out RoomCode code))
            {
                _api.LeaveLobby(lobby);
                throw new RoomException(RoomFailure.NotFound);
            }

            return Enter(lobby, code);
        }

        private IRoom Enter(ulong lobby, RoomCode code)
        {
            _api.SetMemberData(lobby, JoinedKey, _api.ServerRealTime.ToString(CultureInfo.InvariantCulture));
            _current = new SteamLobbyRoom(this, _api, lobby, code);
            return _current;
        }

        private void EnsureReady()
        {
            if (!_api.IsAvailable)
            {
                throw new RoomException(RoomFailure.ServiceUnavailable);
            }

            if (_current != null)
            {
                throw new InvalidOperationException("Leave the current room first.");
            }

            if (_inFlight)
            {
                throw new InvalidOperationException("Another room operation is still running.");
            }
        }

        // Steam enters a lobby even after its request was abandoned; leave it so no orphan lobby or ghost member remains.
        // Ceiling: a late enter that arrives while a NEW operation is in flight is not left.
        private void OnLobbyEntered(ulong lobby)
        {
            if (!_inFlight && (_current == null || _current.Lobby != lobby))
            {
                _api.LeaveLobby(lobby);
            }
        }

        private void OnLobbyJoinRequested(ulong lobby) =>
            JoinRequested?.Invoke(lobby.ToString(CultureInfo.InvariantCulture));

        private void OnRichPresenceJoinRequested(string connect)
        {
            if (TryParseConnect(connect, out string lobby))
            {
                JoinRequested?.Invoke(lobby);
            }
        }

        private static KeyValuePair<string, string>[] CodeFilter(RoomCode code) =>
            new[]
            {
                new KeyValuePair<string, string>(CodeKey, code.ToString())
            };
    }
}
