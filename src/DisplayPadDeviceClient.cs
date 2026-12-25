using System.Threading.Channels;
using HidSharp;
using LibUsbDotNet;
using LibUsbDotNet.LibUsb;
using LibUsbDotNet.Main;

namespace OpenDeck.DisplayPad;

internal sealed class DisplayPadDeviceClient : IAsyncDisposable
{
    private const string WindowsCommandInterfacePathToken = "mi_03";
    private readonly HidStream _commands;
    private readonly UsbContext _usbContext;
    private readonly IUsbDevice _usbDevice;
    private readonly UsbEndpointWriter _display;
    private readonly SemaphoreSlim _transactionLock = new(1, 1);
    private readonly CancellationTokenSource _readCancellation = new();
    private readonly Channel<byte[]> _responses = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions
    {
        SingleReader = true,
        SingleWriter = true,
    });
    private readonly Task _readTask;
    private bool _interfaceClaimed;
    private ushort _buttons;

    private DisplayPadDeviceClient(HidStream commands, UsbContext usbContext, IUsbDevice usbDevice, UsbEndpointWriter display, string stableId)
    {
        _commands = commands;
        _usbContext = usbContext;
        _usbDevice = usbDevice;
        _display = display;
        StableId = stableId;
        _interfaceClaimed = true;
        _readTask = Task.Run(() => ReadLoopAsync(_readCancellation.Token));
    }

    public string StableId { get; }
    public event EventHandler<ButtonEventArgs>? ButtonChanged;

    public static Task<DisplayPadDeviceClient> ConnectFirstAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Log.Info($"Enumerating HID devices for {DisplayPadProtocol.VendorId:x4}:{DisplayPadProtocol.ProductId:x4} ...");
        var candidates = DeviceList.Local.GetHidDevices(DisplayPadProtocol.VendorId, DisplayPadProtocol.ProductId).ToArray();
        Log.Info($"HID enumeration returned {candidates.Length} interface candidate(s).");
        foreach (var candidate in candidates)
            Log.Info($"HID candidate path={candidate.DevicePath} input={candidate.GetMaxInputReportLength()} output={candidate.GetMaxOutputReportLength()} feature={candidate.GetMaxFeatureReportLength()}");

        var hid = candidates
            .Where(device => device.GetMaxInputReportLength() >= DisplayPadProtocol.DeviceReportLength &&
                             device.GetMaxOutputReportLength() >= DisplayPadProtocol.DeviceReportLength)
            .OrderByDescending(device => device.DevicePath.Contains(WindowsCommandInterfacePathToken, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(device => device.GetMaxInputReportLength())
            .FirstOrDefault()
            ?? throw new IOException($"MOUNTAIN DisplayPad command interface was not found. Expected interface {DisplayPadProtocol.CommandInterfaceNumber} with {DisplayPadProtocol.DeviceReportLength}-byte input and output reports.");

        Log.Info($"Opening DisplayPad command interface: {hid.DevicePath}");
        if (!hid.TryOpen(out var commands))
            throw new IOException($"Unable to open the DisplayPad command interface '{hid.DevicePath}'. It may be owned by Base Camp or another process.");
        commands.ReadTimeout = PluginSettings.HidReadTimeoutMs;

        UsbContext? context = null;
        IUsbDevice? usb = null;
        var claimed = false;
        try
        {
            Log.Info($"Creating libusb context for display endpoint 0x{DisplayPadProtocol.DisplayEndpointAddress:x2} ...");
            context = new UsbContext();
            usb = context.Find(new UsbDeviceFinder(DisplayPadProtocol.VendorId, DisplayPadProtocol.ProductId))
                ?? throw new IOException("MOUNTAIN DisplayPad was visible through HID but not through libusb. Check the Windows interface driver binding.");
            Log.Info($"libusb found {usb.VendorId:x4}:{usb.ProductId:x4}; opening device ...");
            usb.Open();
            Log.Info($"Claiming display interface {DisplayPadProtocol.DisplayInterfaceNumber} ...");
            if (!usb.ClaimInterface(DisplayPadProtocol.DisplayInterfaceNumber))
                throw new IOException($"libusb could not claim DisplayPad interface {DisplayPadProtocol.DisplayInterfaceNumber}. Close Base Camp and verify that this interface has a WinUSB/libusb-compatible driver.");
            claimed = true;
            Log.Info($"Opening interrupt OUT endpoint 0x{DisplayPadProtocol.DisplayEndpointAddress:x2} ...");
            var display = usb.OpenEndpointWriter(WriteEndpointID.Ep02);
            var stableId = Math.Abs(hid.DevicePath.GetHashCode(StringComparison.Ordinal)).ToString("x8");
            Log.Info($"DisplayPad transport opened successfully; stable id {stableId}.");
            return Task.FromResult(new DisplayPadDeviceClient(commands, context, usb, display, stableId));
        }
        catch
        {
            Log.Error("DisplayPad transport setup failed; releasing partially opened resources.");
            if (claimed && usb is not null)
            {
                try { usb.ReleaseInterface(DisplayPadProtocol.DisplayInterfaceNumber); } catch { }
            }
            try { usb?.Close(); } catch { }
            context?.Dispose();
            commands.Dispose();
            throw;
        }
    }

    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        Log.Info("Sending DisplayPad initialization command 11 80 00 00 01 ...");
        await _transactionLock.WaitAsync(cancellationToken);
        try
        {
            DrainResponses();
            await SendCommandCoreAsync(DisplayPadProtocol.CreateInitializationCommand(), cancellationToken);
            var response = await WaitForResponseAsync(static report => DisplayPadProtocol.IsInitializationAcknowledgment(report),
                "initialization echo", cancellationToken);
            Log.Info($"DisplayPad initialization acknowledged: {FormatPacketPrefix(response, PluginSettings.UnexpectedResponseTraceByteCount)}");
            await Task.Delay(PluginSettings.PostInitializationSettleMs, cancellationToken);
        }
        finally { _transactionLock.Release(); }
    }

    public async Task SetBrightnessAsync(double brightness, CancellationToken cancellationToken)
    {
        var percent = DisplayPadProtocol.ToBrightnessPercentage(brightness);
        Log.Info($"Setting DisplayPad brightness to {percent}%.");
        await _transactionLock.WaitAsync(cancellationToken);
        try { await SendCommandCoreAsync(DisplayPadProtocol.CreateBrightnessCommand(brightness), cancellationToken); }
        finally { _transactionLock.Release(); }
    }

    public async Task SetKeyImageAsync(int key, byte[] bgrPixels, CancellationToken cancellationToken)
    {
        Log.Info($"Beginning image transfer for key {key}: {bgrPixels.Length} BGR bytes.");
        await _transactionLock.WaitAsync(cancellationToken);
        try
        {
            DrainResponses();
            await SendCommandCoreAsync(DisplayPadProtocol.CreateImageCommand(key), cancellationToken);
            await WaitForResponseAsync(static report => DisplayPadProtocol.IsImageReadyAcknowledgment(report),
                $"key {key} ready", cancellationToken);

            var transfer = DisplayPadProtocol.CreateImageTransfer(bgrPixels);
            for (var offset = 0; offset < transfer.Length; offset += DisplayPadProtocol.DisplayTransferChunkSize)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var chunk = transfer.AsSpan(offset, DisplayPadProtocol.DisplayTransferChunkSize).ToArray();
                var error = _display.Write(chunk, PluginSettings.UsbWriteTimeoutMs, out var written);
                if (error != Error.Success || written < chunk.Length)
                    throw new IOException($"Display transfer for key {key} failed at offset {offset}: {error} ({written}/{chunk.Length}).");

                // On this device's Windows WinUSB binding, LibUsbDotNet reports one byte more
                // than the supplied interrupt-transfer buffer. Error.Success and at least the
                // requested byte count mean the complete chunk reached the endpoint; rejecting
                // the harmless surplus aborted every image after its first chunk.
                if (written > chunk.Length && offset == 0)
                    Log.Info($"Display endpoint reported {written} transferred bytes for a {chunk.Length}-byte chunk; accepting the complete transfer.");
            }

            await WaitForResponseAsync(static report => DisplayPadProtocol.IsImageCompleteAcknowledgment(report),
                $"key {key} completion", cancellationToken);
            Log.Info($"Image transfer for key {key} completed and was acknowledged.");
        }
        finally { _transactionLock.Release(); }
    }

    private async Task SendCommandCoreAsync(byte[] report, CancellationToken cancellationToken)
    {
        if (PluginSettings.TracePackets)
            Log.Info($"hid tx {FormatPacketPrefix(report.AsSpan(DisplayPadProtocol.ReportIdPrefixLength), PluginSettings.PacketTraceByteCount)}");
        await _commands.WriteAsync(report, 0, report.Length, cancellationToken);
        await _commands.FlushAsync(cancellationToken);
    }

    private async Task<byte[]> WaitForResponseAsync(Func<byte[], bool> predicate, string description, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMilliseconds(PluginSettings.CommandTimeoutMs));
        try
        {
            while (await _responses.Reader.WaitToReadAsync(timeout.Token))
            {
                while (_responses.Reader.TryRead(out var response))
                {
                    if (predicate(response)) return response;
                    Log.Info($"Ignoring unexpected HID response while waiting for {description}: {FormatPacketPrefix(response, PluginSettings.UnexpectedResponseTraceByteCount)}");
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"Timed out after {PluginSettings.CommandTimeoutMs} ms waiting for DisplayPad {description}.");
        }
        throw new IOException($"DisplayPad response channel closed while waiting for {description}.");
    }

    private void DrainResponses()
    {
        var count = 0;
        while (_responses.Reader.TryRead(out _)) count++;
        if (count > 0) Log.Info($"Discarded {count} stale HID response(s) before transaction.");
    }

    private async Task ReadLoopAsync(CancellationToken cancellationToken)
    {
        Log.Info("DisplayPad HID read loop started.");
        var buffer = new byte[DisplayPadProtocol.HostReportLength];
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    var read = await _commands.ReadAsync(buffer, 0, buffer.Length, cancellationToken);
                    if (read <= 0) continue;
                    var payload = DisplayPadProtocol.NormalizeInputReport(buffer.AsSpan(0, read));
                    if (PluginSettings.TracePackets)
                        Log.Info($"hid rx {FormatPacketPrefix(payload, PluginSettings.PacketTraceByteCount)}");
                    if (DisplayPadProtocol.IsButtonStateReport(payload))
                        ProcessButtons(payload);
                    else
                        await _responses.Writer.WriteAsync(payload, cancellationToken);
                }
                catch (TimeoutException) { }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Log.Error($"DisplayPad HID read loop stopped: {ex}");
            _responses.Writer.TryComplete(ex);
            return;
        }
        _responses.Writer.TryComplete();
        Log.Info("DisplayPad HID read loop stopped.");
    }

    private void ProcessButtons(byte[] payload)
    {
        var next = DisplayPadProtocol.ReadButtons(payload);
        var changed = (ushort)(_buttons ^ next);
        for (var key = 0; key < DisplayPadProtocol.KeyCount; key++)
            if ((changed & (1 << key)) != 0)
                ButtonChanged?.Invoke(this, new ButtonEventArgs(key, (next & (1 << key)) != 0));
        _buttons = next;
    }

    private static string FormatPacketPrefix(ReadOnlySpan<byte> packet, int byteCount)
        => Convert.ToHexString(packet[..Math.Min(byteCount, packet.Length)]);

    public async ValueTask DisposeAsync()
    {
        Log.Info("Closing DisplayPad transport.");
        _readCancellation.Cancel();
        try { await _readTask.WaitAsync(TimeSpan.FromMilliseconds(PluginSettings.ReadLoopShutdownTimeoutMs)); } catch { }
        _commands.Dispose();
        if (_interfaceClaimed)
        {
            try { _usbDevice.ReleaseInterface(DisplayPadProtocol.DisplayInterfaceNumber); }
            catch (Exception ex) { Log.Error($"Release interface {DisplayPadProtocol.DisplayInterfaceNumber} failed: {ex.Message}"); }
            _interfaceClaimed = false;
        }
        try { _usbDevice.Close(); } catch (Exception ex) { Log.Error($"USB close failed: {ex.Message}"); }
        _usbContext.Dispose();
        _transactionLock.Dispose();
        _readCancellation.Dispose();
        Log.Info("DisplayPad transport closed.");
    }
}
