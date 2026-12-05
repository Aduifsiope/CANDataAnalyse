using System.Runtime.InteropServices;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Errors;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.GcUsbCan;
using CanDataAnalyse.Devices.Session;
using CanDataAnalyse.Devices.Time;

namespace CanDataAnalyse.Devices.GcUsbCan.Tests;

[TestFixture]
public sealed class GcUsbCanAdapterTests
{
    [Test]
    public void Sdk_structures_match_native_abi()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Marshal.SizeOf<GcUsbCanBoardInfoNative>(), Is.EqualTo(80));
            Assert.That(Marshal.SizeOf<GcUsbCanFrameNative>(), Is.EqualTo(24));
            Assert.That(Marshal.SizeOf<GcUsbCanInitNative>(), Is.EqualTo(16));
            Assert.That(Marshal.OffsetOf<GcUsbCanBoardInfoNative>(nameof(GcUsbCanBoardInfoNative.ChannelCount)).ToInt32(), Is.EqualTo(10));
            Assert.That(Marshal.OffsetOf<GcUsbCanFrameNative>(nameof(GcUsbCanFrameNative.DataLength)).ToInt32(), Is.EqualTo(12));
        });
    }

    [Test]
    public void Normalizes_vendor_ascii_channel_count()
    {
        Assert.Multiple(() =>
        {
            Assert.That(GcUsbCanNativeLibrary.NormalizeChannelCount((byte)'1'), Is.EqualTo(1));
            Assert.That(GcUsbCanNativeLibrary.NormalizeChannelCount((byte)'2'), Is.EqualTo(2));
            Assert.That(GcUsbCanNativeLibrary.NormalizeChannelCount(2), Is.EqualTo(2));
            Assert.That(GcUsbCanNativeLibrary.NormalizeChannelCount(50), Is.EqualTo(2));
        });
    }

    [Test]
    public void Native_frame_rejects_invalid_flags_and_length()
    {
        var frame = new GcUsbCanFrameNative { Id = 0x123, DataLength = 8 };
        Assert.That(GcUsbCanNativeLibrary.ToManagedFrame(frame).Data, Is.Empty.Or.Count.EqualTo(8));
        frame.RemoteFlag = 2;
        Assert.That(() => GcUsbCanNativeLibrary.ToManagedFrame(frame),
            Throws.TypeOf<CanDeviceOperationException>());
        frame.RemoteFlag = 0;
        frame.DataLength = 9;
        Assert.That(() => GcUsbCanNativeLibrary.ToManagedFrame(frame),
            Throws.TypeOf<CanDeviceOperationException>());
    }

    [Test]
    public void Bundled_x64_library_and_dependency_load_with_required_exports()
    {
        var path = GcUsbCanNativeLibraryLocator.GetBundledPath();
        Assert.That(File.Exists(path), Is.True, path);
        using var library = GcUsbCanNativeLibrary.Load(path);
    }

    [Test]
    public async Task Probes_both_models_without_claiming_missing_or_busy_devices()
    {
        using var native = new FakeGcNative();
        native.Add(3, 0, "GC-I", 1);
        native.Add(4, 0, "GC-II", 2);
        using var provider = new GcUsbCanDeviceProvider(native, new SystemHostClock());

        var devices = await provider.EnumerateAsync(CancellationToken.None);

        Assert.That(devices, Has.Count.EqualTo(2));
        Assert.Multiple(() =>
        {
            Assert.That(devices[0].Capabilities.ChannelCount, Is.EqualTo(1));
            Assert.That(devices[1].Capabilities.ChannelCount, Is.EqualTo(2));
            Assert.That(devices[0].DeviceInstanceId, Does.Contain(":3:0:"));
            Assert.That(devices[1].DeviceInstanceId, Does.Contain(":4:0:"));
            Assert.That(devices[1].DisplayName, Does.Contain("USBCAN-II"));
            Assert.That(devices[1].Capabilities.Protocols, Is.EqualTo(CanProtocolCapabilities.ClassicCan));
            Assert.That(devices[0].Capabilities.DeviceTimestamp.SecondsPerTick, Is.EqualTo(0.0001));
            Assert.That(devices[1].Capabilities.DeviceTimestamp.SecondsPerTick, Is.EqualTo(0.000001));
            Assert.That(devices[1].Capabilities.DeviceTimestamp.Scope, Is.EqualTo(CanDeviceTimestampScope.Unknown));
            Assert.That(devices[1].Capabilities.SoftwarePeriodicTransmit?.VerifiedMaximumJitter, Is.Null);
            Assert.That(native.Opened, Is.Empty);
        });
    }

    [Test]
    public async Task UsbCanII_session_converts_recorded_timestamp_delta_to_seconds()
    {
        using var native = new FakeGcNative();
        native.Add(4, 0, "GC-II", 2);
        const uint firstTimestamp = 2596092875;
        const uint secondTimestamp = 2596289163;
        native.Rx.Enqueue(new GcUsbCanFrame(0x301, firstTimestamp, true, false, false, 8, new byte[8]));
        native.Rx.Enqueue(new GcUsbCanFrame(0x301, secondTimestamp, true, false, false, 8, new byte[8]));
        var clock = new SystemHostClock();
        using var provider = new GcUsbCanDeviceProvider(native, clock);
        await using var manager = new CanDeviceSessionManager(new[] { provider }, clock);
        var descriptor = (await manager.EnumerateAsync()).Single();
        var opened = await manager.OpenAsync(descriptor);
        var session = opened.Session!;
        using var subscription = session.Frames.Subscribe("gc-time", 8, OnlineFrameDeliveryClass.Complete);
        Assert.That((await session.ConfigureChannelAsync(Configuration(1))).Succeeded, Is.True);
        Assert.That((await session.StartChannelAsync(1)).Succeeded, Is.True);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var first = await subscription.Reader.ReadAsync(timeout.Token);
        var second = await subscription.Reader.ReadAsync(timeout.Token);

        Assert.Multiple(() =>
        {
            Assert.That(first.DeviceTimestampRaw, Is.EqualTo(firstTimestamp));
            Assert.That(second.DeviceTimestampRaw, Is.EqualTo(secondTimestamp));
            Assert.That(second.DeviceTimestampResolutionSeconds, Is.EqualTo(0.000001));
            Assert.That(second.DeviceRelativeTimeSeconds - first.DeviceRelativeTimeSeconds, Is.EqualTo(0.196288).Within(1e-9));
            Assert.That(second.Frame.TimestampSeconds, Is.EqualTo(second.DeviceRelativeTimeSeconds));
        });
    }

    [Test]
    public async Task Receive_preserves_remote_frames_and_only_valid_device_timestamps()
    {
        using var native = new FakeGcNative();
        native.Add(4, 0, "GC-II", 2);
        using var provider = new GcUsbCanDeviceProvider(native, new SystemHostClock());
        var descriptor = (await provider.EnumerateAsync(CancellationToken.None)).Single();
        await using var connection = await provider.OpenAsync(descriptor, CancellationToken.None);
        Assert.That((await connection.ConfigureChannelAsync(
            Configuration(0), CancellationToken.None)).Succeeded, Is.True);
        Assert.That((await connection.StartChannelAsync(0, CancellationToken.None)).Succeeded, Is.True);
        native.Rx.Enqueue(new GcUsbCanFrame(0x123, 1234, true, false, false,
            2, new byte[] { 0xAB, 0xCD }));
        native.Rx.Enqueue(new GcUsbCanFrame(0x12345678, 999, false, true, true,
            4, Array.Empty<byte>()));

        var batch = await connection.ReceiveAsync(0, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(batch.Frames, Has.Count.EqualTo(2));
            Assert.That(batch.Frames[0].DeviceTimestampRaw, Is.EqualTo(1234));
            Assert.That(batch.Frames[0].Data, Is.EquivalentTo(new byte[] { 0xAB, 0xCD }));
            Assert.That(batch.Frames[1].DeviceTimestampRaw, Is.Null);
            Assert.That(batch.Frames[1].Kind, Is.EqualTo(CanFrameKind.Remote));
            Assert.That(batch.Frames[1].DlcCode, Is.EqualTo(4));
            Assert.That(batch.Frames[1].Format, Is.EqualTo(CanFrameFormat.Extended));
        });
        var empty = await connection.ReceiveAsync(0, CancellationToken.None);
        Assert.That(empty.ArrivalTime, Is.Null);
    }

    [Test]
    public async Task Configures_documented_bitrate_and_sends_classic_frame()
    {
        using var native = new FakeGcNative();
        native.Add(3, 0, "GC-I", 1);
        using var provider = new GcUsbCanDeviceProvider(native, new SystemHostClock());
        var descriptor = (await provider.EnumerateAsync(CancellationToken.None)).Single();
        await using var connection = await provider.OpenAsync(descriptor, CancellationToken.None);
        var configured = await connection.ConfigureChannelAsync(Configuration(0), CancellationToken.None);
        Assert.That(configured.Succeeded, Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(native.LastConfiguration?.Timing0, Is.EqualTo(0));
            Assert.That(native.LastConfiguration?.Timing1, Is.EqualTo(0x1C));
            Assert.That(native.LastConfiguration?.Filter, Is.EqualTo(0));
        });
        Assert.That((await connection.StartChannelAsync(0, CancellationToken.None)).Succeeded, Is.True);
        var frame = CanDeviceFrame.CreateClassicDataFrame(0x123,
            CanFrameFormat.Standard, new byte[] { 1, 2, 3 });
        HostTimeSample? reportedSubmission = null;
        var confirmation = await connection.SendAsync(new CanSendRequest(0, frame, time =>
            {
                Assert.That(native.LastTransmit, Is.Null, "Submission must be reported before calling the SDK.");
                reportedSubmission = time;
            }),
            CancellationToken.None);
        Assert.Multiple(() =>
        {
            Assert.That(confirmation.Result.Succeeded, Is.True);
            Assert.That(reportedSubmission, Is.SameAs(confirmation.SubmissionTime));
            Assert.That(confirmation.DeviceTimestampRaw, Is.Null);
            Assert.That(native.LastTransmit?.Id, Is.EqualTo(0x123));
            Assert.That(native.LastTransmit?.Data, Is.EqualTo(new byte[] { 1, 2, 3 }));
        });
        Assert.That((await connection.StopChannelAsync(0, CancellationToken.None)).Succeeded, Is.True);
    }

    [Test]
    public async Task Rejects_unsupported_filter_and_fd_before_calling_sdk()
    {
        using var native = new FakeGcNative();
        native.Add(4, 0, "GC-II", 2);
        using var provider = new GcUsbCanDeviceProvider(native, new SystemHostClock());
        var descriptor = (await provider.EnumerateAsync(CancellationToken.None)).Single();
        await using var connection = await provider.OpenAsync(descriptor, CancellationToken.None);
        var filterResult = await connection.ConfigureChannelAsync(
            Configuration(0) with
            {
                AcceptanceFilter = new CanAcceptanceFilter(0, uint.MaxValue,
                    CanAcceptanceFilterMode.StandardOnly),
            }, CancellationToken.None);
        var fdResult = await connection.ConfigureChannelAsync(
            Configuration(0) with { Protocol = CanProtocolType.CanFd, DataBitrate = 2_000_000 },
            CancellationToken.None);
        Assert.Multiple(() =>
        {
            Assert.That(filterResult.Error?.Code, Is.EqualTo(CanDeviceErrorCode.ConfigurationNotSupported));
            Assert.That(fdResult.Error?.Code, Is.EqualTo(CanDeviceErrorCode.ConfigurationNotSupported));
            Assert.That(native.LastConfiguration, Is.Null);
        });
    }

    [Test]
    public async Task Close_failure_blocks_io_and_can_be_retried()
    {
        using var native = new FakeGcNative();
        native.Add(4, 0, "GC-II", 2);
        using var provider = new GcUsbCanDeviceProvider(native, new SystemHostClock());
        var descriptor = (await provider.EnumerateAsync(CancellationToken.None)).Single();
        await using var connection = await provider.OpenAsync(descriptor, CancellationToken.None);
        native.FailNextClose = true;
        var failed = await connection.CloseAsync(CancellationToken.None);
        var status = await connection.GetStatusAsync(CancellationToken.None);
        Assert.Multiple(() =>
        {
            Assert.That(failed.Error?.Code, Is.EqualTo(CanDeviceErrorCode.CloseFailed));
            Assert.That(status.IsConnected, Is.False);
        });
        Assert.That((await connection.ConfigureChannelAsync(Configuration(0),
            CancellationToken.None)).Error?.Code, Is.EqualTo(CanDeviceErrorCode.CloseFailed));
        Assert.That((await connection.CloseAsync(CancellationToken.None)).Succeeded, Is.True);
        Assert.That(native.Opened, Is.Empty);
    }

    [Test]
    public async Task Failed_board_read_rolls_back_open_device()
    {
        using var native = new FakeGcNative();
        native.Add(3, 0, "GC-I", 1);
        using var provider = new GcUsbCanDeviceProvider(native, new SystemHostClock());
        var descriptor = (await provider.EnumerateAsync(CancellationToken.None)).Single();
        native.FailReadBoard = true;

        var exception = Assert.ThrowsAsync<CanDeviceOperationException>(async () =>
            await provider.OpenAsync(descriptor, CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(exception?.Error.AdapterErrorCode, Is.EqualTo("GC_BOARD_INFO_INVALID"));
            Assert.That(native.Opened, Is.Empty);
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ReplacedDeviceIsRejectedAndRollbackIsRetriedOnDisposal(bool failRead)
    {
        var native = new FakeGcNative();
        native.Add(4, 0, "A", 2);
        var provider = new GcUsbCanDeviceProvider(native, new SystemHostClock());
        var selected = (await provider.EnumerateAsync(CancellationToken.None)).Single();
        native.Add(4, 0, "B", 2);
        native.FailReadBoard = failRead;
        native.FailNextClose = true;
        var error = Assert.ThrowsAsync<CanDeviceOperationException>(async () => await provider.OpenAsync(selected, CancellationToken.None));
        Assert.That(error!.Error.Code, Is.EqualTo(CanDeviceErrorCode.CloseFailed));
        Assert.That(native.Opened, Has.Count.EqualTo(1));
        native.FailNextClose = true;
        Assert.Throws<CanDeviceOperationException>(() => provider.Dispose());
        provider.Dispose();
        Assert.That(native.Opened, Is.Empty);
    }

    private static CanChannelConfiguration Configuration(int channelIndex) => new(
        channelIndex, CanProtocolType.ClassicCan, 500_000, null, CanChannelMode.Normal);

    private sealed class FakeGcNative : IGcUsbCanNativeApi
    {
        private readonly Dictionary<(uint Type, int Index), GcUsbCanBoardInfo> _boards = new();
        public HashSet<(uint Type, int Index)> Opened { get; } = new();
        public Queue<GcUsbCanFrame> Rx { get; } = new();
        public GcUsbCanInitNative? LastConfiguration { get; private set; }
        public GcUsbCanFrame? LastTransmit { get; private set; }
        public bool FailNextClose { get; set; }
        public bool FailReadBoard { get; set; }

        public void Add(uint type, int index, string serial, byte channels) =>
            _boards[(type, index)] = new GcUsbCanBoardInfo(type, index, serial,
                "GC USBCAN", channels, 0x0102, 0x0103, 0x0104, 0x0105);

        public uint Open(uint deviceType, int deviceIndex) =>
            _boards.ContainsKey((deviceType, deviceIndex)) && Opened.Add((deviceType, deviceIndex))
                ? 1u : 0u;

        public uint Close(uint deviceType, int deviceIndex)
        {
            if (FailNextClose)
            {
                FailNextClose = false;
                return 0;
            }

            return Opened.Remove((deviceType, deviceIndex)) ? 1u : 0u;
        }

        public uint ReadBoard(uint deviceType, int deviceIndex, out GcUsbCanBoardInfo board)
        {
            if (!FailReadBoard && Opened.Contains((deviceType, deviceIndex)) &&
                _boards.TryGetValue((deviceType, deviceIndex), out board!))
            {
                return 1;
            }

            board = null!;
            return 0;
        }

        public uint Initialize(uint deviceType, int deviceIndex, int channelIndex,
            GcUsbCanInitNative configuration)
        {
            LastConfiguration = configuration;
            return 1;
        }

        public uint ClearBuffer(uint deviceType, int deviceIndex, int channelIndex) => 1;
        public uint Start(uint deviceType, int deviceIndex, int channelIndex) => 1;
        public uint Reset(uint deviceType, int deviceIndex, int channelIndex) => 1;
        public uint GetReceiveCount(uint deviceType, int deviceIndex, int channelIndex) =>
            checked((uint)Rx.Count);

        public GcUsbCanReceiveResult Receive(uint deviceType, int deviceIndex,
            int channelIndex, int capacity)
        {
            var frames = new List<GcUsbCanFrame>();
            while (frames.Count < capacity && Rx.Count > 0)
            {
                frames.Add(Rx.Dequeue());
            }

            return new GcUsbCanReceiveResult(checked((uint)frames.Count), frames);
        }

        public uint Transmit(uint deviceType, int deviceIndex, int channelIndex,
            GcUsbCanFrame frame)
        {
            LastTransmit = frame;
            return 1;
        }

        public void Dispose() { }
    }
}
