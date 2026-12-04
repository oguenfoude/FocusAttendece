using System.Net;
using System.Net.Sockets;
using System.Text;
using FocusPlus.Domain.Entities;
using FocusPlus.Hardware;

namespace FocusPlus.Tests;

/// <summary>
/// Regression coverage for the frames captured from a UF100Plus-S running Ver 6.60
/// (serial KMY2260600018): CMD_PREPARE_BUFFER answers with CMD_DATA carrying the whole
/// 964-byte attendance buffer, while the legacy fallback previously prepended the
/// 0x0000FFF8 hint and produced a 968-byte, unparseable buffer. User records are only
/// available through the documented CMD_DB_RRQ alternate.
/// </summary>
public sealed class LiveProtocolRegressionTests
{
    private const int AttendanceRecordCount = 24;
    private const int AttendanceRecordSize = 40;
    private const int AttendanceInnerSize = AttendanceRecordCount * AttendanceRecordSize; // 960
    private const int AttendanceChunkLength = 4 + AttendanceInnerSize; // 964
    private const int UserCount = 4;
    private const int UserRecordSize = 72;
    private const int UserInnerSize = UserCount * UserRecordSize; // 288

    [Fact]
    public void ReadBufferV2_TreatsDataReplyAsThePreparedPayload()
    {
        using var server = new ScriptedZkServer
        {
            Users = UserCount,
            Records = AttendanceRecordCount,
            AttLogPrepare = PrepareReplyMode.Data
        };
        using var client = new ZkProtocolClient(new ZkEndpoint("127.0.0.1", server.Port), udp: false, timeoutMs: 5000);
        client.Connect();

        var buffer = client.ReadBufferV2(ZkCommand.AttLogRrq, 0, 0);

        Assert.Equal(AttendanceChunkLength, buffer.Length);
        Assert.Equal(AttendanceInnerSize, ZkPacket.ReadInt32(buffer, 0));
        var punches = ZkBufferParser.ParseAttendance(buffer, AttendanceRecordCount);
        Assert.Equal(AttendanceRecordCount, punches.Count);
        Assert.All(punches, punch => Assert.StartsWith("T", punch.DevicePin, StringComparison.Ordinal));
    }

    [Fact]
    public void LegacyFallback_DoesNotPrependTheSizeHint_AndStillParsesAll24Punches()
    {
        // CMD_PREPARE_BUFFER is refused, forcing the legacy ATTLOG_RRQ path. The terminal
        // then sends PrepareData [964][0x0000FFF8] followed by a CMD_DATA body [960][records].
        // Copying the 4-byte hint into the stream produced 968 bytes (968 % 40 = 8) and zero
        // parsed punches; the reader must keep only the real 964-byte frame.
        using var server = new ScriptedZkServer
        {
            Users = UserCount,
            Records = AttendanceRecordCount,
            AttLogPrepare = PrepareReplyMode.Error,
            AttLogLegacy = true
        };
        using var client = new ZkProtocolClient(new ZkEndpoint("127.0.0.1", server.Port), udp: false, timeoutMs: 5000);
        client.Connect();

        var buffer = client.ReadBuffer(ZkCommand.AttLogRrq);

        Assert.Equal(AttendanceChunkLength, buffer.Length);
        Assert.Equal(AttendanceInnerSize, ZkPacket.ReadInt32(buffer, 0));
        Assert.NotEqual(unchecked((int)0x0000FFF8), ZkPacket.ReadInt32(buffer, 0));
        var punches = ZkBufferParser.ParseAttendance(buffer, AttendanceRecordCount);
        Assert.Equal(AttendanceRecordCount, punches.Count);
    }

    [Fact]
    public void ReadBufferV2_CompletesASplitDataReply_WithoutTruncating()
    {
        // A CMD_DATA reply whose inner size (960) exceeds the attached body (400 bytes)
        // must be completed through CMD_READ_BUFFER, never returned as a truncated frame
        // that ParseAttendance would silently clamp.
        using var server = new ScriptedZkServer
        {
            Users = UserCount,
            Records = AttendanceRecordCount,
            AttLogPrepare = PrepareReplyMode.Data,
            AttLogDataPrefixBytes = 400
        };
        using var client = new ZkProtocolClient(new ZkEndpoint("127.0.0.1", server.Port), udp: false, timeoutMs: 5000);
        client.Connect();

        var buffer = client.ReadBufferV2(ZkCommand.AttLogRrq, 0, 0);

        Assert.Equal(AttendanceChunkLength, buffer.Length);
        Assert.Equal(AttendanceInnerSize, ZkPacket.ReadInt32(buffer, 0));
        var punches = ZkBufferParser.ParseAttendance(buffer, AttendanceRecordCount);
        Assert.Equal(AttendanceRecordCount, punches.Count);
    }

    [Fact]
    public async Task ReadUsers_FallsBackToDbRrq_WhenUserTempReturnsEmptyAckOk()
    {
        using var server = new ScriptedZkServer
        {
            Users = UserCount,
            Records = AttendanceRecordCount,
            UserTempPrepare = PrepareReplyMode.Ok,
            DbPrepare = PrepareReplyMode.Data
        };
        var engine = new ZkNativeEngine(timeoutMs: 1000);

        var result = await engine.ReadUsersAsync(new ZkEndpoint("127.0.0.1", server.Port));

        Assert.True(result.Success, result.Message);
        var users = Assert.IsAssignableFrom<IReadOnlyList<DeviceUser>>(result.Value);
        Assert.Equal(UserCount, users.Count);
        Assert.All(users, user => Assert.False(string.IsNullOrWhiteSpace(user.UserId)));
    }

    [Fact]
    public async Task ReadUsers_EmptyAckOk_IsAnExplicitUnsupportedFailure()
    {
        // Both documented user reads answer ACK_OK with zero bytes while the terminal
        // reports 4 users: this must surface as a hardware failure, never as success/0.
        using var server = new ScriptedZkServer
        {
            Users = UserCount,
            Records = AttendanceRecordCount,
            UserTempPrepare = PrepareReplyMode.Ok,
            DbPrepare = PrepareReplyMode.Ok
        };
        var engine = new ZkNativeEngine(timeoutMs: 400);

        var result = await engine.ReadUsersAsync(new ZkEndpoint("127.0.0.1", server.Port));

        Assert.False(result.Success);
        Assert.Null(result.Value);
        Assert.Contains("unsupported by firmware", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ReadUsers_ZeroUsers_ReturnsSuccessEmpty()
    {
        // A successful GetFreeSizes with zero users is a genuine empty roster: success
        // with an empty list, not the unsupported-firmware failure.
        using var server = new ScriptedZkServer
        {
            Users = 0,
            Records = 0,
            UserTempPrepare = PrepareReplyMode.Ok,
            DbPrepare = PrepareReplyMode.Ok
        };
        var engine = new ZkNativeEngine(timeoutMs: 400);

        var result = await engine.ReadUsersAsync(new ZkEndpoint("127.0.0.1", server.Port));

        Assert.True(result.Success, result.Message);
        var users = Assert.IsAssignableFrom<IReadOnlyList<DeviceUser>>(result.Value);
        Assert.Empty(users);
    }

    [Fact]
    public async Task ReadUsers_CodeLessReadFailure_IsNotReportedAsUnsupported()
    {
        // GetFreeSizes succeeds, then the terminal drops the connection during the read.
        // That is a transport failure, not a firmware limitation.
        using var server = new ScriptedZkServer
        {
            Users = UserCount,
            Records = AttendanceRecordCount,
            DropAfterSizes = true
        };
        var engine = new ZkNativeEngine(timeoutMs: 400);

        var result = await engine.ReadUsersAsync(new ZkEndpoint("127.0.0.1", server.Port));

        Assert.False(result.Success);
        Assert.DoesNotContain("unsupported by firmware", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ReadUsers_PartialRoster_TriesTheNextPathAndUsesTheCompleteRead()
    {
        using var server = new ScriptedZkServer
        {
            Users = UserCount,
            Records = AttendanceRecordCount,
            UserTempPrepare = PrepareReplyMode.Data,
            UserTempDataCount = 2,
            DbPrepare = PrepareReplyMode.Data,
            DbDataCount = UserCount
        };
        var engine = new ZkNativeEngine(timeoutMs: 1000);

        var result = await engine.ReadUsersAsync(new ZkEndpoint("127.0.0.1", server.Port));

        Assert.True(result.Success, result.Message);
        var users = Assert.IsAssignableFrom<IReadOnlyList<DeviceUser>>(result.Value);
        Assert.Equal(UserCount, users.Count);
    }

    [Fact]
    public async Task ReadUsers_PartialRosterOnBothPaths_IsAnExplicitFailure()
    {
        using var server = new ScriptedZkServer
        {
            Users = UserCount,
            Records = AttendanceRecordCount,
            UserTempPrepare = PrepareReplyMode.Data,
            UserTempDataCount = 2,
            DbPrepare = PrepareReplyMode.Data,
            DbDataCount = 3
        };
        var engine = new ZkNativeEngine(timeoutMs: 1000);

        var result = await engine.ReadUsersAsync(new ZkEndpoint("127.0.0.1", server.Port));

        Assert.False(result.Success);
        Assert.Null(result.Value);
        Assert.Contains("unsupported by firmware", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains($"{ZkCommand.UserTempRrq}: 2", result.Message, StringComparison.Ordinal);
        Assert.Contains($"{ZkCommand.DbRrq}: 3", result.Message, StringComparison.Ordinal);
    }

    private static byte[] AttendancePayload()
    {
        var records = new byte[AttendanceRecordCount * AttendanceRecordSize];
        for (var i = 0; i < AttendanceRecordCount; i++)
        {
            var offset = i * AttendanceRecordSize;
            ZkPacket.WriteUInt16(records, offset, (ushort)((i % UserCount) + 1));
            Encoding.ASCII.GetBytes($"T{i:000}").CopyTo(records, offset + 2);
            records[offset + 26] = 1;
            ZkPacket.WriteUInt32(
                records,
                offset + 27,
                ZkPacket.EncodeTime(new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Unspecified).AddMinutes(i)));
            records[offset + 31] = (byte)(i % 2);
        }

        return records;
    }

    private static byte[] AttendanceFrame() => Prefix(AttendancePayload());

    private static byte[] UserPayload(int count)
    {
        var records = new byte[count * UserRecordSize];
        for (var i = 0; i < count; i++)
        {
            var user = new DeviceUser
            {
                Uid = (ushort)(i + 1),
                UserId = (1001 + i).ToString(),
                Name = $"USER{i + 1}",
                Privilege = 0
            };
            ZkBufferParser.BuildUserRecord(user).CopyTo(records, i * UserRecordSize);
        }

        return records;
    }

    private static byte[] UserFrame(int count) => Prefix(UserPayload(count));

    /// <summary>Frames a payload exactly like the prepared buffers on the live terminal.</summary>
    private static byte[] Prefix(byte[] payload)
    {
        var buffer = new byte[4 + payload.Length];
        ZkPacket.WriteInt32(buffer, 0, payload.Length);
        payload.CopyTo(buffer, 4);
        return buffer;
    }

    private enum PrepareReplyMode
    {
        Ok,
        Error,
        Data
    }

    /// <summary>
    /// Minimal scripted terminal for the captured frames. Runs accept/serve on dedicated
    /// threads so a parallel xunit burst cannot starve the handshake.
    /// </summary>
    private sealed class ScriptedZkServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly Thread _acceptThread;
        private readonly object _clientsLock = new();
        private readonly List<TcpClient> _clients = [];

        public ScriptedZkServer()
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _acceptThread = new Thread(AcceptLoop) { IsBackground = true, Name = nameof(ScriptedZkServer) };
            _acceptThread.Start();
        }

        public int Port { get; }
        public int Users { get; init; } = UserCount;
        public int Records { get; init; } = AttendanceRecordCount;
        public PrepareReplyMode AttLogPrepare { get; init; } = PrepareReplyMode.Data;
        public PrepareReplyMode UserTempPrepare { get; init; } = PrepareReplyMode.Ok;
        public PrepareReplyMode DbPrepare { get; init; } = PrepareReplyMode.Ok;
        public bool AttLogLegacy { get; init; }
        public int? AttLogDataPrefixBytes { get; init; }
        public int UserTempDataCount { get; init; } = UserCount;
        public int DbDataCount { get; init; } = UserCount;
        public bool DropAfterSizes { get; init; }

        private void AcceptLoop()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = _listener.AcceptTcpClient();
                }
                catch (Exception ex) when (ex is ObjectDisposedException or SocketException or InvalidOperationException)
                {
                    return;
                }

                lock (_clientsLock)
                {
                    _clients.Add(client);
                }

                var serve = new Thread(() => Serve(client)) { IsBackground = true };
                serve.Start();
            }
        }

        private void Serve(TcpClient client)
        {
            using var _ = client;
            using var stream = client.GetStream();
            ushort session = 0;
            try
            {
                while (!_cts.IsCancellationRequested)
                {
                    var packet = ZkFrameReader.ReadFrame(stream);
                    var command = ZkPacket.ReadUInt16(packet, 0);
                    session = ZkPacket.ReadUInt16(packet, 4);
                    var replyId = ZkPacket.ReadUInt16(packet, 6);
                    var payload = packet.Length > 8 ? packet[8..] : [];

                    switch (command)
                    {
                        case ZkCommand.Connect:
                            session = 0x2222;
                            Reply(stream, ZkCommand.AckOk, session, replyId);
                            break;

                        case ZkCommand.Auth:
                            Reply(stream, ZkCommand.AckOk, session, replyId);
                            break;

                        case ZkCommand.GetFreeSizes:
                            var sizes = new byte[92];
                            ZkPacket.WriteInt32(sizes, 4 * 4, Users);
                            ZkPacket.WriteInt32(sizes, 8 * 4, Records);
                            Reply(stream, ZkCommand.AckOk, session, replyId, sizes);
                            if (DropAfterSizes)
                            {
                                return;
                            }

                            break;

                        case ZkCommand.PrepareBuffer:
                            HandlePrepare(stream, payload, session, replyId);
                            break;

                        case ZkCommand.AttLogRrq when AttLogLegacy:
                            var chunk = AttendanceFrame();
                            Reply(stream, ZkCommand.PrepareData, session, replyId, LegacyHint(chunk.Length));
                            Reply(stream, ZkCommand.Data, session, replyId, chunk);
                            break;

                        case ZkCommand.UserTempRrq:
                        case ZkCommand.DbRrq:
                            // Legacy user read on this firmware: ACK_OK with no payload.
                            Reply(stream, ZkCommand.AckOk, session, replyId);
                            break;

                        case ZkCommand.ReadBuffer:
                            if (AttLogDataPrefixBytes is not null)
                            {
                                var offset = payload.Length >= 8 ? ZkPacket.ReadInt32(payload, 0) : 0;
                                var requested = payload.Length >= 8 ? ZkPacket.ReadInt32(payload, 4) : 0;
                                var payloadBytes = AttendancePayload();
                                var available = Math.Clamp(payloadBytes.Length - offset, 0, Math.Max(0, requested));
                                Reply(
                                    stream,
                                    ZkCommand.AckData,
                                    session,
                                    replyId,
                                    payloadBytes.AsSpan(offset, available).ToArray());
                            }
                            else
                            {
                                Reply(stream, ZkCommand.AckError, session, replyId);
                            }

                            break;

                        case ZkCommand.FreeData:
                            Reply(stream, ZkCommand.AckOk, session, replyId);
                            break;

                        case ZkCommand.Exit:
                            Reply(stream, ZkCommand.AckOk, session, replyId);
                            return;

                        default:
                            Reply(stream, ZkCommand.AckOk, session, replyId);
                            break;
                    }
                }
            }
            catch (Exception ex) when (ex is ZkException or IOException or ObjectDisposedException or SocketException)
            {
                // Client disconnected.
            }
        }

        private void HandlePrepare(Stream stream, byte[] payload, ushort session, ushort replyId)
        {
            var innerCommand = payload.Length >= 3 ? ZkPacket.ReadUInt16(payload, 1) : (ushort)0;
            var fct = payload.Length >= 7 ? ZkPacket.ReadInt32(payload, 3) : 0;

            switch (innerCommand)
            {
                case ZkCommand.AttLogRrq:
                    if (AttLogDataPrefixBytes is int prefix)
                    {
                        var payloadBytes = AttendancePayload();
                        var attached = Math.Clamp(prefix, 0, payloadBytes.Length);
                        var partial = new byte[4 + attached];
                        ZkPacket.WriteInt32(partial, 0, payloadBytes.Length);
                        payloadBytes.AsSpan(0, attached).CopyTo(partial.AsSpan(4));
                        Reply(stream, ZkCommand.Data, session, replyId, partial);
                    }
                    else
                    {
                        ReplyForMode(stream, AttLogPrepare, session, replyId, AttendanceFrame());
                    }

                    break;

                case ZkCommand.UserTempRrq when fct == ZkCommand.FctUser:
                    ReplyForMode(stream, UserTempPrepare, session, replyId, UserFrame(UserTempDataCount));
                    break;

                case ZkCommand.DbRrq when fct == ZkCommand.FctUser:
                    ReplyForMode(stream, DbPrepare, session, replyId, UserFrame(DbDataCount));
                    break;

                default:
                    Reply(stream, ZkCommand.AckOk, session, replyId);
                    break;
            }
        }

        private static void ReplyForMode(Stream stream, PrepareReplyMode mode, ushort session, ushort replyId, byte[] frame)
        {
            switch (mode)
            {
                case PrepareReplyMode.Data:
                    // Live firmware: CMD_DATA reply with the whole prepared buffer attached.
                    Reply(stream, ZkCommand.Data, session, replyId, frame);
                    break;

                case PrepareReplyMode.Error:
                    Reply(stream, ZkCommand.AckError, session, replyId);
                    break;

                default:
                    Reply(stream, ZkCommand.AckOk, session, replyId);
                    break;
            }
        }

        /// <summary>The 8-byte legacy hint: total size followed by 0x0000FFF8.</summary>
        private static byte[] LegacyHint(int total)
        {
            var hint = new byte[8];
            ZkPacket.WriteInt32(hint, 0, total);
            ZkPacket.WriteInt32(hint, 4, unchecked((int)0x0000FFF8));
            return hint;
        }

        private static void Reply(Stream stream, ushort code, ushort session, ushort replyId, byte[]? payload = null)
        {
            var packet = ZkPacket.Build(code, session, replyId, payload ?? []);
            stream.Write(ZkPacket.FrameTcp(packet));
            stream.Flush();
        }

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
            lock (_clientsLock)
            {
                foreach (var client in _clients)
                {
                    client.Dispose();
                }

                _clients.Clear();
            }

            _acceptThread.Join(TimeSpan.FromSeconds(2));
            _cts.Dispose();
        }
    }
}
