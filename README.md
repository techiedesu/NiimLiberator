<div align="center">

<img src="docs/images/logo.svg" alt="" width="96">

# NiimLiberator

**Print to the Niimbot B21 Pro from any program on Windows and Linux.**<br>
Press Ctrl+P, choose the printer, get a label. No Niimbot app, no account, no cloud.

[![Latest release](https://img.shields.io/github/v/release/techiedesu/NiimLiberator)](https://github.com/techiedesu/NiimLiberator/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/techiedesu/NiimLiberator/total)](https://github.com/techiedesu/NiimLiberator/releases)
[![Build](https://img.shields.io/github/actions/workflow/status/techiedesu/NiimLiberator/build.yml?branch=master)](https://github.com/techiedesu/NiimLiberator/actions)
[![MIT license](https://img.shields.io/github/license/techiedesu/NiimLiberator)](LICENSE)

### [Download for Windows 10 and 11, or Linux](https://github.com/techiedesu/NiimLiberator/releases/latest)

[Quick start](#quick-start) · [Compare](#compared-with-the-niimbot-driver) · [QR code labels](#make-qr-code-labels) · [Settings](#settings) · [Troubleshooting](#troubleshooting) · [FAQ](#faq)

<img src="docs/images/print-dialog.png" alt="Printing a QR code label from a browser to the Niimbot B21 Pro on Windows" width="800">

</div>

## What it does

NiimLiberator turns the Niimbot B21 Pro label printer into an ordinary system printer over USB.

- **Prints from any program**: a browser, Word, Excel, a PDF reader, your inventory system.
- **Shows the printer and the roll**: labels left, battery, the name of the roll, and the look of its label.
- **Prints at full 300 dpi**: crisp text and QR codes, and shades of gray for photos.
- **Waits instead of failing**: if the printer is off or open, the job continues when it is ready.
- **Keeps the printer awake**, if you want it to.
- **Stays private**: everything happens on your computer. The internet is used only to check for updates and to
  look up the name of a roll, and you can turn both off.
- **Finds a setting as you type**, works from the keyboard, and follows the theme, the accent color, and the animation
  settings of the system.
- **Free and open source**, in one small installer. You do not need to install .NET.

> [!IMPORTANT]
> Only the **B21 Pro** over **USB** is supported. The B21, B1, D11, D110, and other models use a different print head or
> protocol.

## See it

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/status-dark.png">
  <img src="docs/images/status-light.png" alt="NiimLiberator window: the printer is ready, 251 of 276 labels left, the loaded roll is T50*30-220White" width="480">
</picture>

## Compared with the Niimbot driver

Niimbot has a Windows driver of its own. Both print from any program, and they can be installed side by side.

| | NiimLiberator | Niimbot driver |
| :--- | :---: | :---: |
| **Printing** | | |
| Any Windows program, 300 dpi | ✅ | ✅ |
| Shades of gray for photos | ✅ | dot patterns |
| Shift the print | ✅ | ✅ |
| Custom label sizes | ✅ | ✅ |
| Mirror, invert, skip blank pages | ➖ | ✅ |
| **Printer and roll** | | |
| Labels left on the roll | ✅ | ➖ |
| Battery level | ✅ | ➖ |
| Label size read from the roll | ✅ | ➖ |
| Name and picture of the roll | ✅ | ➖ |
| Keeps the printer awake | ✅ | ➖ |
| Label type | read from the roll | chosen by hand |
| **Software** | | |
| Tells about updates and what is new | ✅ | ➖ |
| Open source | ✅ | ➖ |
| Works without a program in the tray | ➖ | ✅ |
| Models | B21 Pro | more than 30 |

<sub>Niimbot driver 3.0.2.1, December 2026, judged by its settings and files. ➖ means that we found no such feature.</sub>

## Quick start

### Windows

1. **Install.** Download `NiimLiberator-Setup` from the [latest release](https://github.com/techiedesu/NiimLiberator/releases/latest) and run it. Windows asks
   for administrator rights once, to add the printer.
2. **Connect.** Insert a roll, close the cover, plug in the USB cable, and switch the printer on.
3. **Check.** Click the NiimLiberator icon next to the clock. It should say **Ready to print**. Press **Print a test
   label**.
4. **Print.** In any program, press <kbd>Ctrl</kbd>+<kbd>P</kbd> and choose **Niimbot B21 Pro**.

> [!NOTE]
> The installer is not signed yet, so Windows SmartScreen may warn about an unknown publisher. Choose **More info**,
> then **Run anyway**.

**Labels are not 50 x 30 mm?** Open **Settings**, press **Add** next to **Loaded roll**, then **Save**. Go back to the
Status tab and press **Update the system printer**.

**Prefer not to install?** Use `NiimLiberator-Portable`. It is a single file: start it and press **Add the printer** once.

### Linux

1. **Install.** Download `NiimLiberator-Linux-x64` from the [latest release](https://github.com/techiedesu/NiimLiberator/releases/latest) and unpack the archive.
2. **Run the installer.** In the unpacked directory, run `./install.sh`. It installs the binary, adds the printer to CUPS, and sets up the USB permission rule.
3. **Connect.** Insert a roll, close the cover, plug in the USB cable, and switch the printer on.
4. **Check.** Click the NiimLiberator icon in the system tray. It should say **Ready to print**. Press **Print a test label**.
5. **Print.** In any program, press <kbd>Ctrl</kbd>+<kbd>P</kbd> and choose **Niimbot B21 Pro**.

**Labels are not 50 x 30 mm?** Open **Settings**, press **Add** next to **Loaded roll**, then **Save**. Go back to the
Status tab and press **Update the system printer**.

## Make QR code labels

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

For codes that scan well:

- use Normal quality, black on white;
- leave a white margin around the code;
- keep the link short: the squares become larger.

## Print quality

| Quality | Best for | Result |
| --- | --- | --- |
| Draft | Quick notes | Black and white, fast |
| **Normal** | Text, QR codes, barcodes | Black and white, slower and crisper |
| High | Photos, also with text | Shades of gray, about four times slower |

## If the printer is not ready

The job waits for up to 10 minutes and continues with the label it stopped at.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/job-dark.svg">
  <img src="docs/images/job-light.svg" alt="A job waits while the printer is off, open, or out of labels, for up to 10 minutes" width="700">
</picture>

## Settings

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/settings-dark.png">
  <img src="docs/images/settings-light.png" alt="NiimLiberator settings: density, label sizes, shift, switch off, updates" width="480">
</picture>

<details>
<summary><b>What each setting means</b></summary>

| Setting | Meaning |
| --- | --- |
| Density | Darkness, 1 to 5 |
| Black threshold | Pixels darker than this print black |
| Label sizes | Sizes offered in print dialogs, up to 50x200 mm; the first is the default |
| Shift to the right, Shift down | Moves the print by up to 5 mm; negative numbers move it to the left and up |
| Switch off | When the printer switches itself off; **Never** keeps it awake |
| USB port | Needed only if the printer is not found on its own |
| Local port | Where the system sends print jobs |
| Check for updates | Whether to ask GitHub for newer versions |
| Look up the roll | Whether to ask Niimbot for the name and the picture of a new kind of roll |


The system remembers the label sizes and the local port. When you change them, NiimLiberator offers to update the system
printer.

Settings are stored in `%LOCALAPPDATA%\NiimLiberator\config.json` on Windows and in `~/.local/share/NiimLiberator` on Linux.
Logs of the last 7 days are next to them in `logs`. They stay when you uninstall the program.

</details>

### Keyboard shortcuts

| Keys | What they do |
| --- | --- |
| Ctrl+F or just type, Esc | Search in Settings and About, clear the search |
| Ctrl+1, Ctrl+2, Ctrl+3 | Open Status, Settings, About |
| Ctrl+Tab, Ctrl+Shift+Tab | Next and previous tab |
| F5 | Ask the printer again |
| Ctrl+S | Save the settings |
| Ctrl+W | Hide the window; printing goes on |

Animations follow the system: turn off **Settings > Accessibility > Visual effects > Animation effects** in Windows, or
animations in GNOME or KDE Plasma, and nothing moves. On Linux this takes effect when NiimLiberator starts again.

## Troubleshooting

| Problem | What to do |
| --- | --- |
| **The printer does not respond** | Switch the printer on. If it switches off too soon, set **Switch off** to **Never** |
| **No Niimbot printer is connected over USB** | Use a USB cable that carries data, not only power. Bluetooth is not supported |
| **Port is in use by another program** | Close the Niimbot application |
| **Port 8000 is used by another program** | Choose another **Local port**, save, and update the system printer |
| Programs do not show the printer | Press **Update** next to **System printer** in Settings |
| The print dialog has old label sizes | The same: the system remembers them until the printer is updated |
| The print is pale, or a QR code does not scan | Raise **Density** by one; for a smeared code, lower it |
| The print is shifted sideways | Put the roll in straight and without play. If it stays off center, set **Shift to the right** |
| A job is stuck | Cancel it on the Status tab |
| **Linux: no permission to open the port** | Run `./install.sh` again; it installs a udev rule that grants access. If that is not an option, add your user to the `dialout` group, or `uucp` on Arch Linux |
| **Linux: the printer is not in CUPS** | CUPS must be installed and running. Start it with `sudo systemctl start cups` |


Still stuck? Press **Open** next to **Logs** in Settings and [open an issue](https://github.com/techiedesu/NiimLiberator/issues).

## FAQ

### How do I print to a Niimbot B21 Pro from a PC without the Niimbot app?

Install NiimLiberator and connect the printer over USB. It appears in the system as **Niimbot B21 Pro**, and every
program that can print can use it. NiimLiberator must be running; it starts when you sign in if you let it.

### Is it a Niimbot driver for Windows?

It does the job of one, but installs no driver. Windows prints through its own IPP Class Driver, and NiimLiberator passes
the labels on to the printer. Niimbot offers its own software and drivers too; this is an open source alternative.

### Does it work with the Niimbot B21, B1, D11, or D110?

No, only with the B21 Pro. For other models look at [NiimBlue](https://github.com/MultiMote/niimblue), which prints from
the browser.

### Does it work on Linux?

Yes, on x64. Install CUPS, connect the printer over USB, and run `./install.sh` from the release archive.
macOS and Bluetooth are not supported.

### Does it send my labels anywhere?

No. It listens only on `127.0.0.1`, which is not reachable from the network. A few times a day it asks GitHub whether
there is a newer version, and for every new kind of roll it asks Niimbot for the name and the picture. That request has
only the barcode of the product, no serial numbers. Nothing is downloaded until you press **Update**, and you can switch both off.

## How it works

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/how-it-works-dark.svg">
  <img src="docs/images/how-it-works-light.svg" alt="A program prints to the Windows queue, NiimLiberator receives the pages over IPP and sends them to the printer over USB" width="760">
</picture>

Windows and CUPS can print without a vendor driver to network printers, so NiimLiberator acts as one, for this computer
only.

## Build it yourself

Written in F# with Avalonia and FuncUI. You need the .NET SDK from `global.json`.

On Windows:

```powershell
dotnet tool restore
dotnet test NiimLiberator.slnx
dotnet fsi tools/build-release.fsx     # installer and portable program in artifacts
```

On Linux:

```sh
dotnet tool restore
dotnet test NiimLiberator.slnx
dotnet fsi tools/build-release.fsx     # tar.gz archive in artifacts
```

`src/NiimLiberator` has the printer protocol and the IPP server, `src/NiimLiberator.Tray` the application. Run
`dotnet fsi tools/install-hooks.fsx` once to format the code before every commit. A tag such as `v0.1.0` publishes a
release with the notes from `CHANGELOG.md`; `dotnet fsi tools/release.fsx` sets it when CI has passed and updates the
Gentoo ebuilds.

## Credits and license

The print protocol follows [niimbluelib](https://github.com/MultiMote/niimbluelib) by MultiMote.

The **About** tab lists all software inside the application, with the full texts of the licenses.

The photo of the printer in the application belongs to NIIMBOT, and the logos on the **About** tab to their projects;
the license does not cover them.

[MIT](LICENSE) © Vlad Dyshakov. NiimLiberator is not affiliated with NIIMBOT; the name belongs to its owner.
