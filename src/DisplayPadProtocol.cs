namespace OpenDeck.DisplayPad;

/// <summary>
/// Encodes and decodes the MOUNTAIN DisplayPad wire protocol observed in the
/// USBPcap capture. Offsets in this class refer to the 64-byte device payload;
/// HidSharp adds a leading report-ID byte to host-side output buffers.
/// </summary>
internal static class DisplayPadProtocol
{
    public const int VendorId = 0x3282;
    public const int ProductId = 0x0009;

    public const int CommandInterfaceNumber = 3;
    public const int DisplayInterfaceNumber = 1;
    public const byte DisplayEndpointAddress = 0x02;

    public const int KeyColumns = 6;
    public const int KeyRows = 2;
    public const int KeyCount = KeyColumns * KeyRows;
    public const int IconSize = 102;
    public const int BytesPerPixel = 3;
    public const int ImageByteCount = IconSize * IconSize * BytesPerPixel;

    public const int DeviceReportLength = 64;
    public const int ReportIdPrefixLength = 1;
    public const int HostReportLength = ReportIdPrefixLength + DeviceReportLength;
    public const byte UnnumberedReportId = 0;

    public const int DisplayTransferChunkSize = 1024;
    public const int DisplayTransferChunkCount = 31;
    public const int DisplayTransferLength = DisplayTransferChunkCount * DisplayTransferChunkSize;
    public const int DisplayTransferImageOffset = 306;
    public const int DisplayTransferTrailingPadding = DisplayTransferLength - DisplayTransferImageOffset - ImageByteCount;

    private const int CommandOffset = 0;
    private const int CommandVariantOffset = 1;
    private const int CommandStatusOffset = 2;
    private const int FirstArgumentOffset = 4;
    private const int ImageKeyOffset = FirstArgumentOffset;
    private const int ImageTransferModeOffset = ImageKeyOffset + 1;
    private const int ImageLastXCoordinateOffset = ImageKeyOffset + 4;
    private const int ImageLastYCoordinateOffset = ImageKeyOffset + 5;

    private const byte InitializeCommand = 0x11;
    private const byte InitializeVariant = 0x80;
    private const byte InitializeEnabled = 0x01;
    private static ReadOnlySpan<byte> StartupPrefix => [0xff, 0xaa];

    private const byte BrightnessCommand = 0x12;
    private const byte BrightnessVariant = 0x03;
    private const int BrightnessScale = 100;

    private const byte ImageCommand = 0x21;
    // The capture always carries 0x3d after the key index. Its semantic name is
    // not published; it is retained as the observed image-transfer mode byte.
    private const byte ImageTransferMode = 0x3d;
    // The command describes the inclusive last X/Y coordinate, hence 101 for a
    // 102-pixel key rather than the pixel count itself.
    private const byte ImageLastPixelCoordinate = IconSize - 1;
    private const byte ImageReadyStatus = 0x00;
    private const byte ImageCompleteStatus = 0xff;

    private const byte ButtonStateReport = 0x01;
    private const int FirstButtonByteOffset = 42;
    private const int SecondButtonByteOffset = 47;
    private const byte FirstButtonMask = 0x02;
    private const int FirstButtonGroupCount = 7;
    private const byte SecondButtonMask = 0x01;
    private const int SecondButtonGroupCount = KeyCount - FirstButtonGroupCount;
    private const int MinimumButtonReportLength = SecondButtonByteOffset + 1;

    /// <summary>Creates the command that enables the vendor command channel.</summary>
    public static byte[] CreateInitializationCommand()
    {
        var report = CreateEmptyHostReport();
        var payload = GetOutputPayload(report);
        payload[CommandOffset] = InitializeCommand;
        payload[CommandVariantOffset] = InitializeVariant;
        payload[FirstArgumentOffset] = InitializeEnabled;
        return report;
    }

    // Observed on cold boot before the first successful initialization. Its
    // precise meaning is unknown, so it can prompt a retry but never unlocks I/O.
    public static bool IsStartupReport(ReadOnlySpan<byte> payload) => payload.StartsWith(StartupPrefix);

    /// <summary>Returns true when a payload echoes the initialization prefix.</summary>
    public static bool IsInitializationAcknowledgment(ReadOnlySpan<byte> payload)
        => payload.Length > FirstArgumentOffset &&
           payload[CommandOffset] == InitializeCommand &&
           payload[CommandVariantOffset] == InitializeVariant &&
           payload[CommandStatusOffset] == 0 &&
           payload[CommandStatusOffset + 1] == 0 &&
           payload[FirstArgumentOffset] == InitializeEnabled;

    /// <summary>Creates the command that sets the panel backlight percentage.</summary>
    public static byte[] CreateBrightnessCommand(double normalizedBrightness)
    {
        var report = CreateEmptyHostReport();
        var payload = GetOutputPayload(report);
        payload[CommandOffset] = BrightnessCommand;
        payload[CommandVariantOffset] = BrightnessVariant;
        payload[FirstArgumentOffset] = ToBrightnessPercentage(normalizedBrightness);
        return report;
    }

    public static byte ToBrightnessPercentage(double normalizedBrightness)
        => checked((byte)Math.Round(Math.Clamp(normalizedBrightness, 0, 1) * BrightnessScale));

    /// <summary>
    /// Creates the 64-byte image-transfer request. The payload on USB is:
    /// 21 00 00 00 KK 3d 00 00 65 65 ..., where KK is the zero-based key.
    /// </summary>
    public static byte[] CreateImageCommand(int key)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(key);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(key, KeyCount);

        var report = CreateEmptyHostReport();
        var payload = GetOutputPayload(report);
        payload[CommandOffset] = ImageCommand;
        payload[ImageKeyOffset] = checked((byte)key);
        payload[ImageTransferModeOffset] = ImageTransferMode;
        payload[ImageLastXCoordinateOffset] = ImageLastPixelCoordinate;
        payload[ImageLastYCoordinateOffset] = ImageLastPixelCoordinate;
        return report;
    }

    public static bool IsImageReadyAcknowledgment(ReadOnlySpan<byte> payload)
        => HasImageStatus(payload, ImageReadyStatus);

    public static bool IsImageCompleteAcknowledgment(ReadOnlySpan<byte> payload)
        => HasImageStatus(payload, ImageCompleteStatus);

    /// <summary>
    /// Wraps one 102x102 BGR24 image in the fixed 31,744-byte display transfer:
    /// 306 zero bytes, 31,212 image bytes, then 226 zero bytes.
    /// </summary>
    public static byte[] CreateImageTransfer(ReadOnlySpan<byte> bgrPixels)
    {
        if (bgrPixels.Length != ImageByteCount)
            throw new ArgumentException($"Expected {IconSize}x{IconSize} BGR24 pixels ({ImageByteCount} bytes).", nameof(bgrPixels));

        var transfer = new byte[DisplayTransferLength];
        bgrPixels.CopyTo(transfer.AsSpan(DisplayTransferImageOffset, ImageByteCount));
        return transfer;
    }

    public static bool IsButtonStateReport(ReadOnlySpan<byte> payload)
        => payload.Length >= MinimumButtonReportLength && payload[CommandOffset] == ButtonStateReport;

    /// <summary>Decodes the two non-contiguous button bitmaps into bits K1-K12.</summary>
    public static ushort ReadButtons(ReadOnlySpan<byte> payload)
    {
        if (!IsButtonStateReport(payload))
            return 0;

        ushort state = 0;
        AddButtonGroup(ref state, payload[FirstButtonByteOffset], FirstButtonMask, firstKey: 0, FirstButtonGroupCount);
        AddButtonGroup(ref state, payload[SecondButtonByteOffset], SecondButtonMask, FirstButtonGroupCount, SecondButtonGroupCount);
        return state;
    }

    /// <summary>Removes HidSharp's report-ID byte when it is present.</summary>
    public static byte[] NormalizeInputReport(ReadOnlySpan<byte> report)
    {
        if (report.Length == HostReportLength && report[0] == UnnumberedReportId)
            report = report[ReportIdPrefixLength..];
        return report.ToArray();
    }

    private static byte[] CreateEmptyHostReport()
    {
        var report = new byte[HostReportLength];
        report[0] = UnnumberedReportId;
        return report;
    }

    private static Span<byte> GetOutputPayload(byte[] hostReport)
        => hostReport.AsSpan(ReportIdPrefixLength, DeviceReportLength);

    private static bool HasImageStatus(ReadOnlySpan<byte> payload, byte expectedStatus)
        => payload.Length > CommandStatusOffset &&
           payload[CommandOffset] == ImageCommand &&
           payload[CommandVariantOffset] == 0 &&
           payload[CommandStatusOffset] == expectedStatus;

    private static void AddButtonGroup(ref ushort state, byte source, byte firstMask, int firstKey, int count)
    {
        for (var index = 0; index < count; index++)
        {
            if ((source & (firstMask << index)) != 0)
                state |= checked((ushort)(1 << (firstKey + index)));
        }
    }
}
