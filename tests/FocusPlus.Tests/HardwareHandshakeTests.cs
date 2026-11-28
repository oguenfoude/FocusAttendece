using System.Net;
using System.Net.Sockets;
using FocusPlus.Application;
using FocusPlus.Application.ViewModels;
using FocusPlus.Domain;
using FocusPlus.Hardware;

namespace FocusPlus.Tests;

public sealed class HardwareHandshakeTests
{
    [Fact]
    public void ZkFrameReader_HandlesFragmentedTcpReads()
    {
        var payload = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 };
        var packet = ZkPacket.Build(ZkCommand.AckOk, 0x1234, 0x4321, payload);
        var frame = ZkPacket.FrameTcp(packet);

        using var trickle = new TrickleStream(frame, 1);
        var read = ZkFrameReader.ReadFrame(trickle);

        Assert.Equal(packet, read);
        Assert.Equal(0x1234, ZkPacket.ReadUInt16(read, 4));
        Assert.Equal(payload, read[8..]);
    }

    [Fact]
    public void ZkFrameReader_RejectsInvalidMagic()
    {
        using var stream = new MemoryStream([9, 9, 9, 9, 8, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8]);
        Assert.Throws<ZkException>(() => ZkFrameReader.ReadFrame(stream));
    }

    [Fact]
    public void Client_SendsIncrementedReplyId_OnFirstConnect()
    {
        // Real terminals ignore packets whose transmitted reply id is stale.
        // zkemsdk computes the checksum with 65534 but sends 0 (fold at 65535).
        using var server = new FakeZkServer(requireCommKey: false);
        using var client = new ZkProtocolClient(
            new ZkEndpoint("127.0.0.1", server.Port), udp: false, timeoutMs: 5000);

        client.Connect();

        Assert.Equal((ushort?)0, server.FirstConnectReplyId);
    }

    [Fact]
    public void Client_Authenticates_WhenServerRepliesAckUnauth()
    {
        using var server = new FakeZkServer(requireCommKey: true);
        using var client = new ZkProtocolClient(new ZkEndpoint("127.0.0.1", server.Port, 12345), udp: false, timeoutMs: 5000);

        client.Connect();
        var serial = client.ReadOption("~SerialNumber");

        Assert.True(server.ReceivedAuth, "the client must send CMD_AUTH after CMD_ACK_UNAUTH");
        Assert.Equal("FAKE-SN-001", serial);
    }

    [Fact]
    public void Client_AttemptsAuth_WithZeroCommKey()
    {
        // Zero is the factory default on many terminals. It must still be sent to CMD_AUTH.
        using var server = new FakeZkServer(requireCommKey: true, expectedKey: 0);
        using var client = new ZkProtocolClient(new ZkEndpoint("127.0.0.1", server.Port, 0), udp: false, timeoutMs: 5000);

        client.Connect();

        Assert.True(server.ReceivedAuth);
        Assert.Equal("FAKE-SN-001", client.ReadOption("~SerialNumber"));
    }

    [Fact]
    public void Client_ReadBufferV2_RejectsAShortChunk()
    {
        // A terminal that answers fewer bytes than requested must abort the read: a fixed
        // stride would leave a zero-filled tail that parses as fake attendance records.
        using var server = new FakeZkServer(requireCommKey: false, bufferedSize: 10_000, shortChunkBytes: 100);
        using var client = new ZkProtocolClient(new ZkEndpoint("127.0.0.1", server.Port), udp: false, timeoutMs: 5000);
        client.Connect();

        var error = Assert.Throws<ZkException>(() => client.ReadBufferV2(ZkCommand.AttLogRrq, 0, 0));

        Assert.Contains("Short buffered chunk", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(67_108_865)] // 64 MiB + 1
    public void Client_ReadBufferV2_RejectsAnOutOfRangeSize(int bufferedSize)
    {
        Assert.Equal(67_108_864, ZkProtocolClient.MaxBufferSize);

        using var server = new FakeZkServer(requireCommKey: false, bufferedSize: bufferedSize);
        using var client = new ZkProtocolClient(new ZkEndpoint("127.0.0.1", server.Port), udp: false, timeoutMs: 5000);
        client.Connect();

        var error = Assert.Throws<ZkException>(() => client.ReadBufferV2(ZkCommand.AttLogRrq, 0, 0));

        Assert.Contains("Rejected buffered read", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Client_ReadBufferV2_AssemblesEveryChunkWithoutAZeroFilledTail()
    {
        const int size = 100_000; // two chunks: 65472 then 34528
        using var server = new FakeZkServer(requireCommKey: false, bufferedSize: size);
        using var client = new ZkProtocolClient(new ZkEndpoint("127.0.0.1", server.Port), udp: false, timeoutMs: 10_000);
        client.Connect();

        var buffer = client.ReadBufferV2(ZkCommand.AttLogRrq, 0, 0);

        Assert.Equal(size, buffer.Length);
        for (var i = 0; i < size; i += 101)
        {
            Assert.Equal((byte)(i % 251), buffer[i]);
        }

        Assert.Equal((byte)(65_471 % 251), buffer[65_471]);
        Assert.Equal((byte)(65_472 % 251), buffer[65_472]);
        Assert.Equal((byte)((size - 1) % 251), buffer[size - 1]);
    }

    [Fact]
    public async Task Engine_ReturnsAFailedResult_WhenTheTransportThrowsSocketException()
    {
        var engine = new ZkNativeEngine(250, (_, _, _) => throw new SocketException((int)SocketError.NetworkUnreachable));

        var result = await engine.ReadSnapshotAsync(new ZkEndpoint("127.0.0.1", 4370));

        Assert.False(result.Success);
        Assert.Contains("TCP:", result.Message, StringComparison.Ordinal);
        Assert.Contains("UDP:", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Scan_ClassifiesCommKeyProtectedTerminal()
    {
        using var server = new FakeZkServer(requireCommKey: true);
        await server.WaitUntilReadyAsync();
        var scanner = new LanScanner(perSubnetLimit: 1, probeTimeoutMs: 2500);

        var result = await scanner.ProbeAsync("127.0.0.1", server.Port, 0);

        Assert.True(result.PortOpen);
        Assert.False(result.Responded);
        Assert.Equal(DiscoveryStatus.CommKeyRequired, result.Status);
    }

    [Fact]
    public async Task Scan_VerifiesAnUnprotectedTerminal()
    {
        using var server = new FakeZkServer(requireCommKey: false);
        await server.WaitUntilReadyAsync();
        var scanner = new LanScanner(perSubnetLimit: 1, probeTimeoutMs: 2500);

        var result = await scanner.ProbeAsync("127.0.0.1", server.Port, 0);

        Assert.True(result.Responded);
        Assert.Equal(DiscoveryStatus.Verified, result.Status);
        Assert.Equal("FAKE-SN-001", result.SerialNumber);
        Assert.Equal("FakeZK-1000", result.Snapshot?.ModelName);
    }

    [Fact]
    public void BuildHostRange_ProducesExpectedCount()
    {
        var hosts = LanScanner.BuildHostRange("192.168.1.10", "192.168.1.14");
        Assert.Equal(5, hosts.Count);
        Assert.Equal("192.168.1.10", hosts[0].ToString());
        Assert.Equal("192.168.1.14", hosts[^1].ToString());
    }

    [Fact]
    public void LocalNetworks_AreEnumeratedWithCidr()
    {
        var networks = LanScanner.GetLocalNetworks();

        Assert.NotNull(networks);
        Assert.All(networks, n => Assert.Contains("/", n.Cidr, StringComparison.Ordinal));
        Assert.All(networks.Where(n => n.PrefixLength < 32), n => Assert.True(n.HostCount > 0));
    }

    [Fact]
    public async Task TcpOpenButUnverifiedHost_CanBeRegistered()
    {
        await using var context = new TestHost();

        var discovered = new DiscoveredDevice
        {
            IpAddress = "192.168.1.201",
            Port = 4370,
            PortOpen = true,
            Responded = false,
            Status = DiscoveryStatus.PortOpenUnverified,
            Error = "Port 4370 reachable but ZK handshake failed."
        };

        var (result, device) = context.Host.Devices.AddFromScan(discovered, "Reception (unverified)", 0, "tester");

        Assert.True(result.Success);
        Assert.NotNull(device);
        Assert.Null(device.SerialNumber);
        Assert.Equal("192.168.1.201", device.IpAddress);
        Assert.Contains("open", device.Note ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(DeviceConnectivity.Unknown, context.Host.Devices.GetStatus(device.Id).Connectivity);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task UnverifiedDeviceVm_CanAdd_ButUnreachableCannot()
    {
        await using var context = new TestHost();

        var vm = new DevicesViewModel(context.Host, new NullMessenger());
        var reachable = new DiscoveredDeviceVm(
            new DiscoveredDevice
            {
                IpAddress = "192.168.1.202",
                PortOpen = true,
                Responded = false,
                Status = DiscoveryStatus.PortOpenUnverified
            },
            alreadyRegistered: false,
            arabic: false);
        var unreachable = new DiscoveredDeviceVm(
            new DiscoveredDevice { IpAddress = "10.0.0.9", PortOpen = false, Status = DiscoveryStatus.Unreachable },
            alreadyRegistered: false,
            arabic: false);

        Assert.True(reachable.CanAdd);
        Assert.False(unreachable.CanAdd);
        Assert.True(reachable.StateText.Contains("Port", StringComparison.OrdinalIgnoreCase));
        await Task.CompletedTask;
    }

    private sealed class TrickleStream(byte[] data, int chunkSize) : Stream
    {
        private int _offset;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => data.Length;

        public override long Position
        {
            get => _offset;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var available = Math.Min(Math.Min(chunkSize, count), data.Length - _offset);
            if (available <= 0)
            {
                return 0;
            }

            Array.Copy(data, _offset, buffer, offset, available);
            _offset += available;
            return available;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>
    /// Minimal ZKTeco server used to validate the handshake sequence. Accept and serve run on
    /// dedicated threads, not the thread pool: under an xunit parallel burst a pool-starved
    /// server would accept the TCP connect (kernel backlog) but never run the handshake, which
    /// makes ProbeAsync report an unverified port. <see cref="WaitUntilReadyAsync"/> is a real
    /// readiness gate: it completes only after the accept loop has actually accepted a socket.
    /// </summary>
    private sealed class FakeZkServer : IDisposable
    {
        private static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(10);

        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly bool _requireCommKey;
        private readonly int _expectedKey;
        private readonly int? _bufferedSize;
        private readonly int? _shortChunkBytes;
        private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Thread _acceptThread;
        private readonly object _clientsLock = new();
        private readonly List<TcpClient> _clients = [];

        public FakeZkServer(bool requireCommKey, int expectedKey = 12345, int? bufferedSize = null, int? shortChunkBytes = null)
        {
            _requireCommKey = requireCommKey;
            _expectedKey = expectedKey;
            _bufferedSize = bufferedSize;
            _shortChunkBytes = shortChunkBytes;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _acceptThread = new Thread(AcceptLoop) { IsBackground = true, Name = nameof(FakeZkServer) };
            _acceptThread.Start();
            Prime();
        }

        public int Port { get; }

        public bool ReceivedAuth { get; private set; }

        public ushort? FirstConnectReplyId { get; private set; }

        /// <summary>Completes once the accept loop has accepted a connection and is serving.</summary>
        public Task WaitUntilReadyAsync() => _ready.Task;

        /// <summary>Blocks until the accept loop proves liveness, so no test races the server start.</summary>
        private void Prime()
        {
            using var socket = new TcpClient();
            socket.Connect(IPAddress.Loopback, Port);
            if (!_ready.Task.Wait(ReadyTimeout))
            {
                throw new InvalidOperationException("FakeZkServer accepted no connection within the readiness timeout.");
            }
        }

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

                // The listener has accepted a real connection: the server is reachable and serving.
                _ready.TrySetResult();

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
                            FirstConnectReplyId ??= replyId;
                            session = 0x2222;
                            Reply(stream, _requireCommKey ? ZkCommand.AckUnauth : ZkCommand.AckOk, session, replyId);
                            break;

                        case ZkCommand.Auth:
                            var expected = ZkPacket.MakeCommKey(_expectedKey, session);
                            var accepted = payload.SequenceEqual(expected);
                            if (accepted)
                            {
                                ReceivedAuth = true;
                            }
                            Reply(stream, accepted ? ZkCommand.AckOk : ZkCommand.AckError, session, replyId);
                            break;

                        case ZkCommand.OptionsRrq:
                            var option = System.Text.Encoding.ASCII.GetString(payload).TrimEnd('\0');
                            var value = option switch
                            {
                                "~SerialNumber" => "FAKE-SN-001",
                                "~DeviceName" => "FakeZK-1000",
                                "~Platform" => "ZEM-FAKE",
                                "MAC" => "00:11:22:33:44:55",
                                _ => string.Empty
                            };
                            Reply(stream, ZkCommand.AckOk, session, replyId,
                                System.Text.Encoding.ASCII.GetBytes(option + "=" + value + "\0"));
                            break;

                        case ZkCommand.GetVersion:
                            Reply(stream, ZkCommand.AckOk, session, replyId,
                                System.Text.Encoding.ASCII.GetBytes("6.60.0-fake\0"));
                            break;

                        case ZkCommand.GetTime:
                            var time = new byte[4];
                            ZkPacket.WriteUInt32(time, 0, ZkPacket.EncodeTime(DateTime.Now));
                            Reply(stream, ZkCommand.AckOk, session, replyId, time);
                            break;

                        case ZkCommand.GetFreeSizes:
                            var sizes = new byte[92];
                            ZkPacket.WriteInt32(sizes, 16, 12);
                            ZkPacket.WriteInt32(sizes, 24, 30);
                            ZkPacket.WriteInt32(sizes, 32, 420);
                            ZkPacket.WriteInt32(sizes, 60, 1000);
                            ZkPacket.WriteInt32(sizes, 64, 2000);
                            Reply(stream, ZkCommand.AckOk, session, replyId, sizes);
                            break;

                        case ZkCommand.PrepareBuffer:
                            if (_bufferedSize is null)
                            {
                                Reply(stream, ZkCommand.AckError, session, replyId);
                                break;
                            }

                            var prepared = new byte[5];
                            prepared[0] = 1;
                            ZkPacket.WriteInt32(prepared, 1, _bufferedSize.Value);
                            Reply(stream, ZkCommand.PrepareData, session, replyId, prepared);
                            break;

                        case ZkCommand.ReadBuffer:
                            var chunkOffset = payload.Length >= 8 ? ZkPacket.ReadInt32(payload, 0) : 0;
                            var requested = payload.Length >= 8 ? ZkPacket.ReadInt32(payload, 4) : 0;
                            var available = _bufferedSize is null
                                ? 0
                                : Math.Clamp(_bufferedSize.Value - chunkOffset, 0, Math.Max(0, requested));
                            var delivered = _shortChunkBytes is null
                                ? available
                                : Math.Min(available, _shortChunkBytes.Value);
                            Reply(stream, ZkCommand.AckData, session, replyId, BufferContent(chunkOffset, delivered));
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

        private static void Reply(Stream stream, ushort code, ushort session, ushort replyId, byte[]? payload = null)
        {
            var packet = ZkPacket.Build(code, session, replyId, payload ?? []);
            stream.Write(ZkPacket.FrameTcp(packet));
            stream.Flush();
        }

        /// <summary>Deterministic, position-dependent bytes: a zero-filled tail can never pass a content check.</summary>
        private static byte[] BufferContent(int start, int count)
        {
            var data = new byte[Math.Max(0, count)];
            for (var i = 0; i < data.Length; i++)
            {
                data[i] = (byte)((start + i) % 251);
            }

            return data;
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
