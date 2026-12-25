namespace OpenDeck.DisplayPad;

public sealed record DeviceProfile(
    string Name,
    int Columns,
    int Rows,
    int KeySize,
    int DisplayWidth,
    int DisplayHeight,
    int EncoderCount)
{
    public int KeyCount => Columns * Rows;

    public static readonly DeviceProfile MountainDisplayPad = new(
        "MOUNTAIN DisplayPad",
        Columns: DisplayPadProtocol.KeyColumns,
        Rows: DisplayPadProtocol.KeyRows,
        KeySize: DisplayPadProtocol.IconSize,
        DisplayWidth: DisplayPadProtocol.KeyColumns * DisplayPadProtocol.IconSize,
        DisplayHeight: DisplayPadProtocol.KeyRows * DisplayPadProtocol.IconSize,
        EncoderCount: 0);
}
