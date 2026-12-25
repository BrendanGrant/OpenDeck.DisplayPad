<img src="src/images/icon.png" alt="MOUNTAIN DisplayPad" width="104" align="right">

# MOUNTAIN DisplayPad for OpenDeck

Use the 12 LCD keys on a MOUNTAIN DisplayPad with [OpenDeck](https://github.com/nekename/OpenDeck). Assign actions to the two rows of six keys, display a 102 × 102 image on each key, and adjust brightness from OpenDeck. The plugin forwards both key presses and releases.

This community plugin supports the MOUNTAIN DisplayPad with USB ID `3282:0009`. It runs as a native application. You don't need to install .NET.

## Install the 0.1.9 prerelease

1. [Download the DisplayPad plugin](https://github.com/BrendanGrant/OpenDeck.DisplayPad/releases/download/v0.1.9/io.github.brendangrant.opendeck.displaypad.sdPlugin) (30.8 MB). Leave the `.sdPlugin` file intact. The source archives on the [release page](https://github.com/BrendanGrant/OpenDeck.DisplayPad/releases/tag/v0.1.9) are for developers.
2. Exit MOUNTAIN Base Camp and connect the DisplayPad. On Windows, check Task Manager for `MountainDisplayPadWorker.exe` if Base Camp still has the device open.
3. In OpenDeck, open **Plugins → Install from file** and select the `.sdPlugin` file.
4. Select **MOUNTAIN DisplayPad** in the device picker. Assign an action with a distinctive icon to the top-left key. Confirm that the icon appears and that pressing the key triggers the action.

## Reconnecting and keeping your profile

You can start OpenDeck without the pad or unplug it while OpenDeck runs. Version 0.1.9 keeps the USB interfaces open while the panel boots and retries the startup command until the pad responds. OpenDeck then reloads the selected profile and redraws the keys. In a Windows test, registration took about six seconds from the first USB open. All nine assigned keys finished updating within another half second.

Since 0.1.7 the plugin uses one OpenDeck device ID, `MD-DisplayPad`, across restarts and USB ports. All units share this profile. If upgrading from an earlier preview, export your preferred profile before installing and import it on the new device. The plugin leaves older profiles in place.

Use one DisplayPad at a time. If the plugin detects multiple units during discovery, it waits until only one remains. Connecting another unit while one is active does not register a second device.

## Platform support

One download contains all four Native AOT builds. OpenDeck selects the executable for your system. Windows testing used OpenDeck 2.14.0.

| Platform | Hardware testing | Requirements |
| --- | --- | --- |
| Windows x64 | Key actions, images and brightness tested | Base Camp must release the device. The tested setup used WinUSB for display transfers. |
| Linux x64 and ARM64 | Experimental | Install libusb 1.0 and grant your user access to both the HID and USB device nodes. ARM64 requires an OpenDeck build that supports `CodePaths`. |
| macOS on Apple silicon | Experimental | The package includes libusb. Physical device testing is pending. |

## Troubleshooting

**The DisplayPad is missing from the device picker.** Starting with 0.1.8 the plugin keeps looking for a pad while OpenDeck runs. Allow a few seconds after reconnecting for USB discovery and image updates. If the device stays missing, check that another program hasn't claimed it and that only one DisplayPad is connected.

**The keys work but the displays are blank.** Button events and images use separate USB interfaces. Look for a failure to claim interface 1 or a missing image acknowledgment in the plugin log. On Windows, the command interface (3) needs to remain available as HID.

**Finding the log.** OpenDeck captures the plugin's output. On Windows, the plugin also writes a timestamped log for each launch under `%LOCALAPPDATA%\opendeck-displaypad\logs`. Look for `DisplayPad initialization acknowledged`, then `Registered MOUNTAIN DisplayPad`. Each successful image transfer includes the key number and an acknowledgment. If reporting a problem, include your OS, architecture, OpenDeck version and the relevant log lines. Redact device serial numbers and local paths.

## Build from source

Use the .NET 10 SDK and the Native AOT toolchain for your target OS. For example, to build the Windows executable and its native libraries, run the following from the repository root.

```sh
dotnet publish src/OpenDeck.DisplayPad.csproj -c Release -r win-x64 --self-contained true -p:PublishAot=true
```

To build all four targets in your fork, select **Run workflow** in [GitHub Actions](https://github.com/BrendanGrant/OpenDeck.DisplayPad/actions/workflows/release.yml) and choose `main`. Each platform builds on its own runner. The final job assembles and checks the archive. Download the artifact named `io.github.brendangrant.opendeck.displaypad.sdPlugin` and extract the outer ZIP once. Manual runs produce artifacts only. Pushing a matching version tag triggers automatic release publishing.

## Protocol and credits

The USB protocol was decoded from a capture of a physical DisplayPad. Image framing and the key map were cross-checked against [BaseCamp-Linux](https://github.com/ramisotti13-eng/BaseCamp-Linux). See [DisplayPadProtocol.cs](src/DisplayPadProtocol.cs) for packet layouts and [DisplayPadDeviceClient.cs](src/DisplayPadDeviceClient.cs) for the HID command and USB image transfer sequence.
