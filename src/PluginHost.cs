namespace OpenDeck.DisplayPad;

internal sealed class PluginHost : IAsyncDisposable
{
    private readonly OpenActionConnection? _openAction;
    private readonly CancellationTokenSource _runCancellation = new();
    private DisplayPadDeviceClient? _device;
    private string _deviceId = "";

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
            _openAction.SetImageRequested += OnSetImageRequested;
            _openAction.SetBrightnessRequested += OnSetBrightnessRequested;
            _openAction.DeviceDidConnect += (_, _) => _ = RequestRerenderAsync();
            _ = Task.Run(() => _openAction.ReceiveLoopAsync(runToken), runToken);
        }

        _device = await ConnectDeviceWithRetriesAsync(runToken);
        _deviceId = $"{PluginSettings.DeviceNamespace}-{_device.StableId}";
        _device.ButtonChanged += OnButtonChanged;
        Log.Info("Initializing DisplayPad ...");
        await _device.InitializeAsync(runToken);
        await _device.SetBrightnessAsync(PluginSettings.InitialBrightness, runToken);
        Log.Info("DisplayPad initialization complete.");

        if (_openAction is not null)
        {
            await _openAction.RegisterDeviceAsync(_deviceId, DeviceProfile.MountainDisplayPad, runToken);
            Log.Info($"Registered MOUNTAIN DisplayPad as OpenDeck device {_deviceId}.");
            await RequestRerenderAsync();
            Log.Info("Requested initial image rerender from OpenDeck.");
        }
        await Task.Delay(Timeout.Infinite, runToken);
    }

    private void OnSetImageRequested(object? sender, SetImageRequest request) => _ = RunEventHandlerAsync(async () =>
    {
        if (_device is null || request.Position is < 0 or >= DisplayPadProtocol.KeyCount) return;
        var pixels = ImagePayloadDecoder.DecodeToBgr24(request.Image, DisplayPadProtocol.IconSize, DisplayPadProtocol.IconSize);
        await _device.SetKeyImageAsync(request.Position, pixels, CancellationToken.None);
    }, $"setImage failed for position {request.Position}");

    private void OnSetBrightnessRequested(object? sender, SetBrightnessRequest request)
        => _ = RunEventHandlerAsync(() => _device?.SetBrightnessAsync(request.Brightness, CancellationToken.None) ?? Task.CompletedTask, "setBrightness failed");

    private void OnButtonChanged(object? sender, ButtonEventArgs e) => _ = RunEventHandlerAsync(async () =>
    {
        Log.Info($"button {e.Button} {(e.IsDown ? "down" : "up")}");
        if (_openAction is null) return;
        if (e.IsDown) await _openAction.KeyDownAsync(_deviceId, e.Button, CancellationToken.None);
        else await _openAction.KeyUpAsync(_deviceId, e.Button, CancellationToken.None);
    }, "button forward failed");

    private Task RequestRerenderAsync() => _openAction is null || string.IsNullOrEmpty(_deviceId)
        ? Task.CompletedTask : _openAction.RerenderImagesAsync(_deviceId, CancellationToken.None);

    private static async Task<DisplayPadDeviceClient> ConnectDeviceWithRetriesAsync(CancellationToken cancellationToken)
    {
        Exception? lastError = null;
        for (var attempt = 1; attempt <= Math.Max(1, PluginSettings.DeviceConnectAttempts); attempt++)
        {
            try
            {
                Log.Info($"DisplayPad connection attempt {attempt}/{PluginSettings.DeviceConnectAttempts} ...");
                return await DisplayPadDeviceClient.ConnectFirstAsync(cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                lastError = ex;
                Log.Error($"DisplayPad connection attempt {attempt} failed: {ex}");
                if (attempt < PluginSettings.DeviceConnectAttempts)
                    await Task.Delay(PluginSettings.DeviceConnectRetryDelayMs, cancellationToken);
            }
        }
        throw new IOException($"Unable to connect to the MOUNTAIN DisplayPad after {PluginSettings.DeviceConnectAttempts} attempt(s).", lastError);
    }

    private static async Task RunEventHandlerAsync(Func<Task> action, string errorPrefix)
    {
        try { await action(); } catch (Exception ex) { Log.Error($"{errorPrefix}: {ex.Message}"); }
    }

    public async ValueTask DisposeAsync()
    {
        if (_openAction is not null && !string.IsNullOrEmpty(_deviceId)) await _openAction.UnregisterDeviceAsync(_deviceId, CancellationToken.None);
        if (_device is not null) await _device.DisposeAsync();
        if (_openAction is not null) await _openAction.DisposeAsync();
        _runCancellation.Dispose();
    }
}

internal sealed record ButtonEventArgs(int Button, bool IsDown);
