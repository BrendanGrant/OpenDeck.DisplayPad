using System.Threading.Channels;

namespace OpenDeck.DisplayPad;

internal sealed class PluginHost : IAsyncDisposable
{
    private readonly OpenActionConnection? _openAction;
    private readonly CancellationTokenSource _runCancellation = new();
    // OpenDeck keys profiles by device ID. We expose one DisplayPad, so keep
    // its ID independent of USB ports and process-specific string hashes.
    private const string DeviceId = PluginSettings.DeviceNamespace + "-DisplayPad";
    private double _brightness = PluginSettings.InitialBrightness;

    public PluginHost(OpenActionConnection? openAction) => _openAction = openAction;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _runCancellation.Token);
        var runToken = linked.Token;
        Log.Info("OpenDeck DisplayPad plugin");
        Log.Info($"Plugin log file: {Log.FilePath ?? "<disabled>"}");

        if (_openAction is not null)
        {
            Log.Info($"Connecting to OpenDeck at {_openAction.Uri} ...");
            using var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(runToken);
            connectTimeout.CancelAfter(TimeSpan.FromSeconds(PluginSettings.OpenDeckConnectTimeoutSeconds));
            try
            {
                await _openAction.ConnectAsync(connectTimeout.Token);
            }
            catch (OperationCanceledException) when (!runToken.IsCancellationRequested)
            {
                throw new TimeoutException($"Timed out after {PluginSettings.OpenDeckConnectTimeoutSeconds} seconds connecting to OpenDeck at {_openAction.Uri}.");
            }
            Log.Info("Connected and registered with OpenDeck.");
            _openAction.Closed += (_, _) => _runCancellation.Cancel();
            _ = Task.Run(() => _openAction.ReceiveLoopAsync(runToken), runToken);
        }

        // The OpenDeck socket belongs to the plugin. USB handles belong to one
        // attachment only, even if the same unit returns on the same port.
        string? lastError = null;
        while (!runToken.IsCancellationRequested)
        {
            try
            {
                await using var device = await DisplayPadDeviceClient.ConnectFirstAsync(runToken);
                await device.InitializeAsync(runToken);
                await device.SetBrightnessAsync(_brightness, runToken);
                lastError = null;
                await RunAttachmentAsync(device, runToken);
            }
            catch (Exception ex) when (!runToken.IsCancellationRequested && ex is not System.Net.WebSockets.WebSocketException)
            {
                if (ex.Message != lastError)
                    Log.Error($"Waiting for DisplayPad. Retrying automatically: {ex.Message}");
                lastError = ex.Message;
            }
            await Task.Delay(PluginSettings.DeviceConnectRetryDelayMs, runToken);
        }
    }

    private async Task RunAttachmentAsync(DisplayPadDeviceClient device, CancellationToken token)
    {
        if (_openAction is null)
        {
            await device.ReaderStopped.WaitAsync(token);
            return;
        }

        // A single writer drains updates for this attachment. Never let an old
        // frame cross a reconnect or release the USB interface during a write.
        using var session = CancellationTokenSource.CreateLinkedTokenSource(token);
        var updates = Channel.CreateUnbounded<Func<Task>>(new() { SingleReader = true });
        void Image(object? sender, SetImageRequest request)
        {
            if (request.DeviceId != DeviceId || request.Position is < 0 or >= DisplayPadProtocol.KeyCount) return;
            updates.Writer.TryWrite(() =>
            {
                byte[] pixels;
                try { pixels = ImagePayloadDecoder.DecodeToBgr24(request.Image, DisplayPadProtocol.IconSize, DisplayPadProtocol.IconSize); }
                catch (Exception ex) when (ex is FormatException or InvalidOperationException)
                {
                    Log.Error($"Invalid image for key {request.Position}: {ex.Message}");
                    return Task.CompletedTask;
                }
                return device.SetKeyImageAsync(request.Position, pixels, session.Token);
            });
        }

        void Brightness(object? sender, SetBrightnessRequest request)
        {
            if (request.DeviceId != DeviceId) return;
            updates.Writer.TryWrite(() =>
            {
                _brightness = request.Brightness;
                return device.SetBrightnessAsync(_brightness, session.Token);
            });
        }

        async Task WriteUpdatesAsync()
        {
            await foreach (var update in updates.Reader.ReadAllAsync(session.Token))
            {
                session.Token.ThrowIfCancellationRequested();
                await update();
            }
        }

        _openAction.SetImageRequested += Image;
        _openAction.SetBrightnessRequested += Brightness;
        var registered = false;
        var writer = WriteUpdatesAsync();
        try
        {
            await _openAction.RegisterDeviceAsync(DeviceId, DeviceProfile.MountainDisplayPad, token);
            registered = true;
            device.ButtonChanged += OnButtonChanged;
            Log.Info($"Registered MOUNTAIN DisplayPad as OpenDeck device {DeviceId}.");
            await _openAction.RerenderImagesAsync(DeviceId, token);
            await Task.WhenAny(device.ReaderStopped, writer).WaitAsync(token);
        }
        finally
        {
            device.ButtonChanged -= OnButtonChanged;
            _openAction.SetImageRequested -= Image;
            _openAction.SetBrightnessRequested -= Brightness;
            updates.Writer.TryComplete();
            session.Cancel();
            try
            {
                await writer;
            }
            catch (OperationCanceledException) when (session.IsCancellationRequested) { }
            finally
            {
                if (registered && !token.IsCancellationRequested)
                {
                    // OpenDeck flushes pending profile changes on deregistration.
                    await _openAction.UnregisterDeviceAsync(DeviceId, token);
                    Log.Info($"Deregistered {DeviceId}. Waiting for reconnection.");
                }
            }
        }
    }

    private void OnButtonChanged(object? sender, ButtonEventArgs e) => _ = RunEventHandlerAsync(async () =>
    {
        Log.Info($"button {e.Button} {(e.IsDown ? "down" : "up")}");
        if (_openAction is null) return;
        if (e.IsDown) await _openAction.KeyDownAsync(DeviceId, e.Button, CancellationToken.None);
        else await _openAction.KeyUpAsync(DeviceId, e.Button, CancellationToken.None);
    }, "button forward failed");

    private static async Task RunEventHandlerAsync(Func<Task> action, string errorPrefix)
    {
        try { await action(); } catch (Exception ex) { Log.Error($"{errorPrefix}: {ex.Message}"); }
    }

    public async ValueTask DisposeAsync()
    {
        if (_openAction is not null) await _openAction.DisposeAsync();
        _runCancellation.Dispose();
    }
}

internal sealed record ButtonEventArgs(int Button, bool IsDown);
