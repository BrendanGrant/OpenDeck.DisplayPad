namespace OpenDeck.DisplayPad;

internal static class PluginSettings
{
    // OpenDeck authorizes device plugins using the first two characters of the
    // device ID, so this must match the two-character manifest namespace.
    public const string DeviceNamespace = "MD";
    public const string PluginUuid = "io.github.brendangrant.opendeck.displaypad";
    public static bool TracePackets = false;
    public static bool TraceDiscovery = false;
    public static bool TraceDisplayUpdates = false;
    public static int TraceMaxBytes = 96;
    public static int OpenDeckConnectTimeoutSeconds = 5;
    public static int CommandTimeoutMs = 3000;
    public static int UsbWriteTimeoutMs = 2000;
    public static int HidReadTimeoutMs = 500;
    public static int PostInitializationSettleMs = 250;
    public static int ReadLoopShutdownTimeoutMs = 1000;
    public static int PacketTraceByteCount = 16;
    public static int UnexpectedResponseTraceByteCount = 12;
    public static int DeviceConnectAttempts = 3;
    public static int DeviceConnectRetryDelayMs = 1000;
    public static double InitialBrightness = 0.8;
}
