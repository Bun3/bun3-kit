using Bun3.Server.Abstractions;
using Bun3.Server.Players;
using Bun3.Server.Rpc;
using Bun3.Server.Tests.Helpers;
using Bun3.Server.Tests.PlayersProtocol;
using NUnit.Framework;
using static Bun3.Server.Tests.Helpers.PacketTestHelper;

namespace Bun3.Server.Tests;

[TestFixture]
public class PlayersTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    private sealed class TestPlayer : Player
    {
        public long Gold = 100;
        public readonly List<bool> AttachedReconnectFlags = new();
        public int DetachedCalls;
        public readonly TaskCompletionSource<bool> Detached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<PlayerReleaseReason> _released =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _retirementCalls;

        protected internal override ValueTask OnAttachedAsync(bool isReconnect)
        {
            AttachedReconnectFlags.Add(isReconnect);
            return default;
        }

        protected internal override ValueTask OnDetachedAsync()
        {
            DetachedCalls++;
            Detached.TrySetResult(true);
            return default;
        }

        protected internal override ValueTask OnRetiredAsync()
        {
            _retirementCalls++;
            return default;
        }

        protected internal override ValueTask OnReleasedAsync(PlayerReleaseReason reason)
        {
            _released.TrySetResult(reason);
            return default;
        }

        public async Task AssertRetiredAsync()
        {
            Assert.That(await _released.Task.WaitAsync(Timeout), Is.EqualTo(PlayerReleaseReason.Retired));
            Assert.That(_retirementCalls, Is.EqualTo(1));
        }
    }

    private sealed class TestPlayersSession : PlayerSession<TestPlayer>
    {
        public TestPlayersSession(IConnection connection)
            : base(connection)
        {
        }
    }

    private sealed class Harness
    {
        public readonly FakeTransport Transport = new();
        public readonly PlayerRegistry<TestPlayer> Registry;
        public readonly RpcServer<TestPlayersSession, PlayersRequest, PlayersResponse, PlayersUpdate> Server;
        public int LoaderCalls;

        public Harness(PlayersOptions? options = null)
        {
            Registry = new PlayerRegistry<TestPlayer>(
                key =>
                {
                    Interlocked.Increment(ref LoaderCalls);
                    return new ValueTask<TestPlayer>(new TestPlayer());
                },
                options
            );

            var config = new PlayersConfig<TestPlayersSession>();
            config.OnRequestUnauthenticated<LoginRequest, LoginResponse>(
                async (s, req) =>
                {
                    try
                    {
                        var result = await s.SignInAsync($"guest:{req.DeviceId}");
                        if (req.DeviceId == "double")
                        {
                            await s.SignInAsync($"guest:{req.DeviceId}"); // double SignIn -> throws -> status 2
                        }

                        return new LoginResponse
                        {
                            Gold = result.Player.Gold,
                            IsReconnect = result.IsReconnect
                        };
                    }
                    catch (DuplicateLoginException)
                    {
                        return Reply.Fail(-77); // for the RejectNew policy test
                    }
                }
            );
            config.OnRequest<AddGoldRequest, AddGoldResponse>(
                (s, req) =>
                {
                    s.Player!.Gold += req.Amount;
                    return new ValueTask<Reply<AddGoldResponse>>(new AddGoldResponse
                    {
                        Gold = s.Player.Gold
                    });
                }
            );
            config.OnRequest<GetGoldRequest, GetGoldResponse>(
                (s, req) => new ValueTask<Reply<GetGoldResponse>>(new GetGoldResponse
                {
                    Gold = s.Player!.Gold
                })
            );

            Server = new RpcServer<TestPlayersSession, PlayersRequest, PlayersResponse, PlayersUpdate>(
                Transport,
                Registry.Wrap(config, conn => new TestPlayersSession(conn)),
                config.Rpc
            );
        }
    }

    private static async Task<PlayersResponse> RoundtripAsync(FakeConnection conn, PlayersRequest request)
    {
        conn.ReceivePacket(Wrap(Channels.Request, request));
        await conn.SentSignal.WaitAsync(Timeout);
        Assert.That(conn.SentPackets.TryDequeue(out var packet), Is.True);
        Assert.That(packet![0], Is.EqualTo(Channels.Response));
        return PlayersResponse.Parser.ParseFrom(packet.AsSpan(1).ToArray());
    }

    private static Task<PlayersResponse> LoginAsync(FakeConnection conn, string device, long requestId = 1) =>
        RoundtripAsync(
            conn,
            new PlayersRequest
            {
                RequestId = requestId,
                Login = new LoginRequest
                {
                    DeviceId = device
                },
            }
        );

    [Test]
    public async Task New_sign_in_loads_player_once()
    {
        var h = new Harness();
        await h.Server.StartAsync();
        var conn = h.Transport.Connect(1);

        var response = await LoginAsync(conn, "a");

        Assert.That(response.Status, Is.EqualTo(RpcStatus.Ok));
        Assert.That(response.Login.Gold, Is.EqualTo(100));
        Assert.That(response.Login.IsReconnect, Is.False);
        Assert.That(h.LoaderCalls, Is.EqualTo(1));
        Assert.That(h.Registry.TryGet("guest:a"), Is.Not.Null);
        await h.Server.StopAsync();
    }

    [Test]
    public async Task Unauthenticated_request_is_gated_with_status_3()
    {
        var h = new Harness();
        await h.Server.StartAsync();
        var conn = h.Transport.Connect(1);

        var gated = await RoundtripAsync(conn, new PlayersRequest
        {
            RequestId = 1,
            GetGold = new GetGoldRequest()
        });
        Assert.That(gated.Status, Is.EqualTo(RpcStatus.Unauthenticated));
        Assert.That(conn.IsOpen, Is.True);

        await LoginAsync(conn, "a", 2);
        var afterLogin = await RoundtripAsync(
            conn,
            new PlayersRequest
            {
                RequestId = 3,
                GetGold = new GetGoldRequest()
            }
        );
        Assert.That(afterLogin.Status, Is.EqualTo(RpcStatus.Ok));
        Assert.That(afterLogin.GetGold.Gold, Is.EqualTo(100));
        await h.Server.StopAsync();
    }

    [Test]
    public async Task Grace_rebind_keeps_state_without_reloading()
    {
        var h = new Harness();
        await h.Server.StartAsync();
        var conn1 = h.Transport.Connect(1);
        await LoginAsync(conn1, "a");
        var added = await RoundtripAsync(
            conn1,
            new PlayersRequest
            {
                RequestId = 2,
                AddGold = new AddGoldRequest
                {
                    Amount = 5
                },
            }
        );
        Assert.That(added.AddGold.Gold, Is.EqualTo(105));
        var player = h.Registry.TryGet("guest:a")!;

        conn1.Close();
        await player.Detached.Task.WaitAsync(Timeout);

        var conn2 = h.Transport.Connect(2);
        var relogin = await LoginAsync(conn2, "a");

        Assert.That(relogin.Login.IsReconnect, Is.True);
        Assert.That(relogin.Login.Gold, Is.EqualTo(105));
        Assert.That(h.LoaderCalls, Is.EqualTo(1));
        Assert.That(player.AttachedReconnectFlags, Is.EqualTo(new[]
        {
            false,
            true
        }));
        Assert.That(player.DetachedCalls, Is.EqualTo(1));
        await h.Server.StopAsync();
    }

    [Test]
    public async Task Grace_expiry_retires_and_next_login_reloads()
    {
        var h = new Harness(new PlayersOptions
        {
            GracePeriod = TimeSpan.FromMilliseconds(200)
        });
        await h.Server.StartAsync();
        var conn1 = h.Transport.Connect(1);
        await LoginAsync(conn1, "a");
        var player = h.Registry.TryGet("guest:a")!;

        conn1.Close();
        await player.AssertRetiredAsync();
        Assert.That(h.Registry.TryGet("guest:a"), Is.Null);

        var conn2 = h.Transport.Connect(2);
        var relogin = await LoginAsync(conn2, "a");
        Assert.That(relogin.Login.IsReconnect, Is.False);
        Assert.That(h.LoaderCalls, Is.EqualTo(2));
        await h.Server.StopAsync();
    }

    [Test]
    public async Task Zero_grace_retires_immediately_on_disconnect()
    {
        var h = new Harness(new PlayersOptions
        {
            GracePeriod = TimeSpan.Zero
        });
        await h.Server.StartAsync();
        var conn = h.Transport.Connect(1);
        await LoginAsync(conn, "a");
        var player = h.Registry.TryGet("guest:a")!;

        conn.Close();

        await player.AssertRetiredAsync();
        Assert.That(h.Registry.TryGet("guest:a"), Is.Null);
        await h.Server.StopAsync();
    }

    [Test]
    public async Task Duplicate_login_new_wins_by_default()
    {
        var h = new Harness();
        await h.Server.StartAsync();
        var connA = h.Transport.Connect(1);
        await LoginAsync(connA, "a");
        await RoundtripAsync(
            connA,
            new PlayersRequest
            {
                RequestId = 2,
                AddGold = new AddGoldRequest
                {
                    Amount = 5
                },
            }
        );
        var player = h.Registry.TryGet("guest:a")!;
        var sessionA = h.Server.Sessions.Single();

        var connB = h.Transport.Connect(2);
        var loginB = await LoginAsync(connB, "a");

        Assert.That(loginB.Login.IsReconnect, Is.True);
        Assert.That(loginB.Login.Gold, Is.EqualTo(105)); // same Player
        Assert.That(connA.IsOpen, Is.False); // old connection kicked
        Assert.That(sessionA.Player, Is.Null); // old session deauthorized immediately — the gate blocks queued leftovers
        Assert.That(h.LoaderCalls, Is.EqualTo(1));
        Assert.That(ReferenceEquals(h.Registry.TryGet("guest:a"), player), Is.True);
        await h.Server.StopAsync();
    }

    [Test]
    public async Task Duplicate_login_reject_policy_fails_new_and_keeps_old()
    {
        var h = new Harness(new PlayersOptions
        {
            DuplicatePolicy = DuplicateLoginPolicy.RejectNew
        });
        await h.Server.StartAsync();
        var connA = h.Transport.Connect(1);
        await LoginAsync(connA, "a");

        var connB = h.Transport.Connect(2);
        var loginB = await LoginAsync(connB, "a");

        Assert.That(loginB.Status, Is.EqualTo(-77)); // handler catches DuplicateLoginException and converts it
        Assert.That(connA.IsOpen, Is.True);
        await h.Server.StopAsync();
    }

    /// <summary>Concurrent duplicate logins: loader runs once, exactly one survivor.
    /// The loser's login response may be lost to the kick (production semantics — kick reason delivery is v2).</summary>
    [Test]
    public async Task Concurrent_same_key_logins_load_exactly_once()
    {
        var h = new Harness();
        await h.Server.StartAsync();
        var connA = h.Transport.Connect(1);
        var connB = h.Transport.Connect(2);

        var taskA = TryLoginAsync(connA, "a");
        var taskB = TryLoginAsync(connB, "a");
        await Task.WhenAll(taskA, taskB).WaitAsync(Timeout);

        Assert.That(h.LoaderCalls, Is.EqualTo(1));

        // exactly one connection survives
        for (var i = 0; i < 100 && connA.IsOpen && connB.IsOpen; i++)
        {
            await Task.Delay(20);
        }

        Assert.That(connA.IsOpen ^ connB.IsOpen, Is.True);

        // the survivor works normally
        var survivor = connA.IsOpen ? connA : connB;
        var gold = await RoundtripAsync(survivor, new PlayersRequest
        {
            RequestId = 9,
            GetGold = new GetGoldRequest()
        });
        Assert.That(gold.Status, Is.EqualTo(RpcStatus.Ok));
        await h.Server.StopAsync();
    }

    /// <summary>Lenient login that ends with whichever comes first: a response, or connection close (response lost).</summary>
    private static async Task<PlayersResponse?> TryLoginAsync(FakeConnection conn, string device)
    {
        conn.ReceivePacket(
            Wrap(
                Channels.Request,
                new PlayersRequest
                {
                    RequestId = 1,
                    Login = new LoginRequest
                    {
                        DeviceId = device
                    },
                }
            )
        );
        var deadline = DateTime.UtcNow + Timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (conn.SentPackets.TryDequeue(out var packet) && packet[0] == Channels.Response)
            {
                // SendAsync calls SentSignal.Release() after Enqueue — polling the queue directly
                // without consuming the matching signal leaves one behind, and a later RoundtripAsync
                // on the same connection would return early on that leftover signal. Drain the
                // signal for the packet we just dequeued here.
                await conn.SentSignal.WaitAsync(Timeout);
                return PlayersResponse.Parser.ParseFrom(packet.AsSpan(1).ToArray());
            }

            if (!conn.IsOpen)
            {
                return null; // response lost to the kick — legal
            }

            await Task.Delay(10);
        }

        throw new TimeoutException("neither a login response nor a close arrived");
    }

    [Test]
    public async Task Double_sign_in_on_same_session_surfaces_as_status_2()
    {
        var h = new Harness();
        await h.Server.StartAsync();
        var conn = h.Transport.Connect(1);

        var response = await LoginAsync(conn, "double");

        Assert.That(response.Status, Is.EqualTo(RpcStatus.HandlerException));
        await h.Server.StopAsync();
    }

    [Test]
    public async Task RetireAll_flushes_every_player_and_clears_registry()
    {
        var h = new Harness();
        await h.Server.StartAsync();
        var connA = h.Transport.Connect(1);
        var connB = h.Transport.Connect(2);
        await LoginAsync(connA, "a");
        await LoginAsync(connB, "b");
        var playerA = h.Registry.TryGet("guest:a")!;
        var playerB = h.Registry.TryGet("guest:b")!;

        await h.Registry.RetireAllAsync();

        await playerA.AssertRetiredAsync();
        await playerB.AssertRetiredAsync();
        Assert.That(h.Registry.Players, Is.Empty);
        await h.Server.StopAsync();
    }

    [Test]
    public async Task PushUpdate_routes_to_session_when_attached_and_noops_when_detached()
    {
        var h = new Harness();
        await h.Server.StartAsync();
        var conn = h.Transport.Connect(1);
        await LoginAsync(conn, "a");
        var player = h.Registry.TryGet("guest:a")!;

        Assert.That(await player.PushUpdateAsync(new NoticeUpdate
        {
            Text = "hi"
        }), Is.True);
        await conn.SentSignal.WaitAsync(Timeout);
        Assert.That(conn.SentPackets.TryDequeue(out var packet), Is.True);
        Assert.That(packet![0], Is.EqualTo(Channels.Update));
        Assert.That(PlayersUpdate.Parser.ParseFrom(packet.AsSpan(1).ToArray()).Notice.Text, Is.EqualTo("hi"));

        conn.Close();
        await player.Detached.Task.WaitAsync(Timeout);
        Assert.That(await player.PushUpdateAsync(new NoticeUpdate
        {
            Text = "gone"
        }), Is.False);
        await h.Server.StopAsync();
    }
}
