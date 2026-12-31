/// Finds and opens the serial port of a printer connected over USB.
module NiimLiberator.UsbPort

open System
open System.IO
open System.IO.Ports
open System.Runtime.InteropServices
open Microsoft.Win32

/// Every Niimbot printer identifies itself this way.
[<Literal>]
let private Vendor = "3513"

[<Literal>]
let private WindowsDevices = @"SYSTEM\CurrentControlSet\Enum\USB"

[<Literal>]
let private LinuxDevices = "/sys/bus/usb/devices"

/// Asks Windows which port belongs to a Niimbot, so that nothing is ever written to another serial
/// device. The registry remembers unplugged printers, hence the intersection with the live ports.
let private findOnWindows () =
    let live = SerialPort.GetPortNames() |> set
    use devices = Registry.LocalMachine.OpenSubKey WindowsDevices

    [ for device in devices.GetSubKeyNames() do
          if device.StartsWith($"VID_{Vendor}&", StringComparison.OrdinalIgnoreCase) then
              use instances = devices.OpenSubKey device

              for instance in instances.GetSubKeyNames() do
                  use parameters = instances.OpenSubKey $@"{instance}\Device Parameters"

                  if not (isNull parameters) then
                      match parameters.GetValue "PortName" with
                      | :? string as port when live.Contains port -> port
                      | _ -> () ]
    |> List.distinct

/// The same question to Linux, which has a directory for every USB device, with the vendor in a file
/// and a directory for every interface; the serial one names its port: `1-2/1-2:1.0/tty/ttyACM0`.
let private findOnLinux () =
    [ if Directory.Exists LinuxDevices then
          for device in Directory.GetDirectories LinuxDevices do
              let vendor = Path.Combine(device, "idVendor")

              if File.Exists vendor && File.ReadAllText(vendor).Trim() = Vendor then
                  for usbInterface in Directory.GetDirectories(device, "*:*") do
                      let ports = Path.Combine(usbInterface, "tty")

                      if Directory.Exists ports then
                          for port in Directory.GetDirectories ports do
                              $"/dev/{Path.GetFileName port}" ]

let private find () =
    let found =
        if OperatingSystem.IsWindows() then
            findOnWindows ()
        else
            findOnLinux ()

    match found with
    | [ port ] -> port
    | [] -> raise (PrinterException("No Niimbot printer is connected over USB.", null, PrinterTrouble.Unplugged))
    | ports ->
        let names = String.concat ", " ports
        raise (PrinterException $"Several printers are connected ({names}). Choose one of them in the settings.")

[<DllImport("libc")>]
extern int private access(string path, int mode)

/// Why the port did not open. On Linux every reason is an `UnauthorizedAccessException`, and the error
/// number inside is not reliable, so the file of the port is asked.
let private refusal (name: string) (error: exn) =
    let onLinux = OperatingSystem.IsLinux()

    match error with
    | :? UnauthorizedAccessException when onLinux && not (File.Exists name) ->
        PrinterException($"{name} is not connected.", error, PrinterTrouble.Unplugged)
    | :? UnauthorizedAccessException when onLinux && access (name, 6) <> 0 -> // R_OK ||| W_OK
        PrinterException(
            $"Your account may not use {name}. Add it to the group dialout (uucp on Arch Linux) and sign in again.",
            error
        )
    | :? UnauthorizedAccessException ->
        PrinterException($"{name} is in use by another program.", error, PrinterTrouble.PortBusy)
    | _ -> PrinterException($"Cannot open {name}: {error.Message}", error, PrinterTrouble.Unplugged)

/// Opens the configured port, or the only connected printer. Disposing the stream closes the port.
let connect (configured: string option) () : Stream =
    let name = configured |> Option.defaultWith find

    let port =
        new SerialPort(name, 115200, ReadTimeout = 100, WriteTimeout = 5000, DtrEnable = true, RtsEnable = true)

    try
        port.Open()
        port.DiscardInBuffer()
        port.BaseStream
    with
    | :? UnauthorizedAccessException
    | :? IOException as error ->
        port.Dispose()
        raise (refusal name error)
