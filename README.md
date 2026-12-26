# NiimLiberator

Makes the Niimbot B21 Pro an ordinary Windows printer. It works over USB, without the Niimbot application, an
account, or the cloud. An icon in the tray shows how many labels are left.

Only the B21 Pro (576 dots, 300 dpi) is supported: other models have a different print head and protocol.

![A label with a QR code in the print dialog of a browser, with Niimbot B21 Pro as the destination](docs/images/print-dialog.png)

## Install

Download `NiimLiberator-Setup-<version>.exe` from the
[latest release](https://github.com/techiedesu/NiimLiberator/releases/latest) and run it. It needs 64-bit Windows 10 or 11 and installs for the current user.
Windows asks for administrator rights once, to add the printer.

Uninstall it like any other application. Settings and logs in `%LOCALAPPDATA%\NiimLiberator` stay.

To run it without installing, use `NiimLiberator-Portable-<version>.exe`: one file, no .NET needed. Press
**Add the printer** in its window once. If you move the file, switch **Start with Windows** off and on again.

The program is not signed, so Windows SmartScreen may warn about an unknown publisher. Choose **More info**, then
**Run anyway**.

### Updates

NiimLiberator asks GitHub for a newer version a few times a day and offers it on the Status tab. Nothing is downloaded
until you press **Update**. The portable program opens the download page instead. You can switch the check off in
Settings; nothing else is ever sent to the internet.

## Print your first label

1. Insert a roll, close the cover, connect the printer to the computer with the USB cable, and switch it on.
2. Click the NiimLiberator icon in the tray. If you do not see it, open the hidden icons with the arrow next to the
   clock. The window should say **Ready to print**.
3. Compare **Label size** with your roll. If it is not 50 x 30 mm, open **Settings**, press **Add** next to
   **Loaded roll**, then **Save**, and press **Update the Windows printer** on the Status tab.
4. Press **Print a test label**. The frame should be complete and the small text readable.
5. In any program, press <kbd>Ctrl</kbd>+<kbd>P</kbd>, choose **Niimbot B21 Pro**, check the preview, and print.

### Make a label with a QR code

Any program that can set the page to the size of the label will do. In Word, set the page size to 5 x 3 cm and the
margins to 0.2 cm, then insert the picture of the code and the text.

For a web page, give the page the size of the label, and the browser prints it without scaling:

```html
<style>
  @page { size: 50mm 30mm; margin: 0 }
  body { margin: 2.5mm; display: flex; gap: 2.5mm; align-items: center; font: bold 13pt Arial }
  img { width: 23mm }
</style>
<img src="qr.png">
<div>Soldering station</div>
```

Print QR codes with Normal quality, black on white, and leave a white margin around them. Short links scan better: they
give a code with larger squares.

## Print

Choose **Niimbot B21 Pro** in the print dialog of any program. The quality setting selects the mode:

| Quality | Result |
| --- | --- |
| Draft | Black and white, fast |
| Normal | Black and white, slower and crisper; for text and QR codes |
| High | Shades of gray, about four times slower; for photos |

NiimLiberator must be running. The type of the labels comes from the RFID tag of the roll.

If the printer is off, open, or out of labels, a job waits for 10 minutes and continues with the label it stopped
at. Quitting NiimLiberator loses waiting jobs.

<img src="docs/images/waiting.png" alt="A job waiting because the cover is open" width="500">

```mermaid
stateDiagram-v2
    [*] --> Printing
    Printing --> Waiting: off, open, or out of labels
    Waiting --> Printing: ready again
    Printing --> Done: all labels are out
    Waiting --> Dropped: canceled or 10 minutes passed
    Printing --> Dropped: canceled or stuck mid-label
    Done --> [*]
    Dropped --> [*]
```

## Status and settings

Click the tray icon. The Status tab shows the labels left, the battery, the state of the printer, and unfinished jobs.
<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/status-dark.png">
  <img src="docs/images/status-light.png" alt="Status tab: labels left, battery, and details of the printer" width="500">
</picture>

The Settings tab has:

| Setting | Meaning |
| --- | --- |
| Density | Darkness, 1 to 5 |
| Black threshold | Pixels darker than this print black |
| Label sizes | Sizes offered in print dialogs, up to 50x200 mm; the first is the default |
| Switch off | When the printer switches itself off; **Never** keeps it awake |
| USB port | Needed only if the printer is not found on its own |
| Local port | Where Windows sends print jobs |
| Check for updates | Whether to ask GitHub for newer versions |

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/settings-dark.png">
  <img src="docs/images/settings-light.png" alt="Settings tab" width="500">
</picture>

Windows remembers the label sizes and the local port. When you change them, NiimLiberator offers to update the Windows
printer.

Settings are stored in `%LOCALAPPDATA%\NiimLiberator\config.json`, logs of the last 7 days next to them in `logs`.

## If something goes wrong

| Problem | What to do |
| --- | --- |
| **The printer does not respond** | Switch the printer on. If it switches off too soon, set **Switch off** to **Never** |
| **No Niimbot printer is connected over USB** | Use a USB cable that carries data, not only power. Bluetooth is not supported |
| **Port is in use by another program** | Close the Niimbot application |
| **Port 8000 is used by another program** | Choose another **Local port**, save, and update the Windows printer |
| Programs do not show the printer | Press **Update** next to **Windows printer** in Settings |
| The print dialog has old label sizes | The same: Windows remembers them until the printer is updated |
| The print is pale, or a QR code does not scan | Raise **Density** by one; for a smeared code, lower it |
| The print is shifted sideways | Put the roll in straight and without play |
| A job is stuck | Cancel it on the Status tab |

If that does not help, press **Open** next to **Logs** in Settings.

## How it works

```mermaid
flowchart LR
    App["Any program"] --> Queue["Windows print queue<br>IPP Class Driver"]
    subgraph NiimLiberator
        Server["IPP server<br>127.0.0.1"] --> Raster["Pages to dots<br>300 dpi"] --> Protocol["Niimbot protocol"]
        Window["Tray icon and window"]
    end
    Queue -- "PWG Raster" --> Server
    Protocol <-- USB --> Printer["B21 Pro"]
    Protocol -. "labels, battery" .-> Window
```

Windows prints without a vendor driver only to network printers. NiimLiberator is one: it answers IPP on `127.0.0.1`,
Windows uses its own IPP Class Driver, and the labels go to the printer over USB. Nothing is reachable from the
network.

## Development

Requires the .NET SDK from `global.json`.

```powershell
dotnet tool restore
dotnet fsi tools/install-hooks.fsx     # Funtomatoes before every commit
dotnet test NiimLiberator.slnx
dotnet fsi tools/build-release.fsx     # installer and portable program in artifacts
```

`src/NiimLiberator` has the printer protocol and the IPP server, `src/NiimLiberator.Tray` the application.

A tag such as `v0.1.0` makes GitHub Actions publish a release with both.

The print protocol follows the `D110M_V4` task of [niimbluelib](https://github.com/MultiMote/niimbluelib) (MIT).

## License

[MIT](LICENSE)
