<img src="src/images/icon.png" alt="MOUNTAIN DisplayPad" width="104" align="right">

# MOUNTAIN DisplayPad for OpenDeck

Use the 12 LCD keys on a MOUNTAIN DisplayPad with [OpenDeck](https://github.com/nekename/OpenDeck). Assign actions to the two rows of six keys, display a 102 × 102 image on each key, and adjust brightness from OpenDeck. The plugin forwards both key presses and releases.

This community plugin supports the MOUNTAIN DisplayPad with USB ID `3282:0009`. It runs as a native application. You don't need to install .NET.

## Install

1. Download `io.github.brendangrant.opendeck.displaypad.sdPlugin` from [Releases](https://github.com/BrendanGrant/OpenDeck.DisplayPad/releases). For a preview build, open a successful [Actions run](https://github.com/BrendanGrant/OpenDeck.DisplayPad/actions/workflows/release.yml), download the artifact ending in `.sdPlugin`, and extract the outer ZIP once. Leave the `.sdPlugin` file intact.
2. Exit MOUNTAIN Base Camp and connect the DisplayPad before starting the plugin. On Windows, check Task Manager for `MountainDisplayPadWorker.exe` if Base Camp still has the device open.
3. In OpenDeck, open **Plugins → Install from file** and select the `.sdPlugin` file.
4. Select **MOUNTAIN DisplayPad** in the device picker. Assign an action with a distinctive icon to the top-left key. Confirm that the icon appears and that pressing the key triggers the action.

## Platform support

Version 0.1.7 uses a single OpenDeck device ID, `MD-DisplayPad`, across restarts and USB ports. Only one DisplayPad is supported at a time. Earlier previews used changing IDs. If upgrading, export your preferred profile before installing and import it on the new device. The plugin leaves older profiles in place.

One download contains all four Native AOT builds. OpenDeck selects the executable for your system.

| Platform | Hardware testing | Requirements |
| --- | --- | --- |
| Windows x64 | Key actions, images and brightness tested | Base Camp must release the device. The tested setup used WinUSB for display transfers. |
| Linux x64 and ARM64 | Experimental | Install libusb 1.0 and grant your user access to both the HID and USB device nodes. ARM64 requires an OpenDeck build that supports `CodePaths`. |
| macOS on Apple silicon | Experimental | The package includes libusb. Physical device testing is pending. |

## Troubleshooting

**The DisplayPad is missing from the device picker.** The plugin tries to connect three times at startup. If you plugged it in later or reconnected it, reload the plugin in OpenDeck with the device connected. Check that another program hasn't claimed it.

**The keys work but the displays are blank.** Button events and images use separate USB interfaces. Look for a failure to claim interface 1 or a missing image acknowledgment in the plugin log. On Windows, the command interface (3) needs to remain available as HID.

**Finding the log.** OpenDeck captures the plugin's output. On Windows, the plugin also writes a timestamped log for each launch under `%LOCALAPPDATA%\opendeck-displaypad\logs`. Look for `DisplayPad initialization complete`, then `Registered MOUNTAIN DisplayPad`. Each successful image transfer includes the key number and an acknowledgment. If reporting a problem, include your OS, architecture, OpenDeck version and the relevant log lines. Redact device serial numbers and local paths.

## Build from source

Use the .NET 10 SDK and the Native AOT toolchain for your target OS. For example, to build the Windows executable and its native libraries, run the following from the repository root.

```sh
dotnet publish src/OpenDeck.DisplayPad.csproj -c Release -r win-x64 --self-contained true -p:PublishAot=true
```

For the complete installable package, select **Run workflow** on the [release workflow](.github/workflows/release.yml) and choose `main`. Each platform builds on its own runner. The final job assembles and tests the archive and reports its size. Manual runs produce artifacts only. Publishing a release requires pushing a version tag that matches [the manifest](src/manifest.json), such as `v0.1.6` for version `0.1.6`.

## Protocol and credits

The USB protocol was decoded from a capture of a physical DisplayPad. Image framing and the key map were cross-checked against [BaseCamp-Linux](https://github.com/ramisotti13-eng/BaseCamp-Linux). See [DisplayPadProtocol.cs](src/DisplayPadProtocol.cs) for packet layouts and [DisplayPadDeviceClient.cs](src/DisplayPadDeviceClient.cs) for the HID command and USB image transfer sequence.
