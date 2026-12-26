/// Finds and opens the serial port of a printer connected over USB.
module NiimLiberator.UsbPort

open System
open System.IO
open System.IO.Ports
open Microsoft.Win32

/// Every Niimbot printer identifies itself this way.
[<Literal>]
let private UsbDevices = @"SYSTEM\CurrentControlSet\Enum\USB"

[<Literal>]
let private VendorPrefix = "VID_3513&"

/// Asks Windows which port belongs to a Niimbot, so that nothing is ever written to another serial
/// device. The registry remembers unplugged printers, hence the intersection with the live ports.
let private findOnWindows () =
    let live = SerialPort.GetPortNames() |> set
    use devices = Registry.LocalMachine.OpenSubKey UsbDevices

    [ for device in devices.GetSubKeyNames() do
          if device.StartsWith(VendorPrefix, StringComparison.OrdinalIgnoreCase) then
              use instances = devices.OpenSubKey device

              for instance in instances.GetSubKeyNames() do
                  use parameters = instances.OpenSubKey $@"{instance}\Device Parameters"

                  if not (isNull parameters) then
                      match parameters.GetValue "PortName" with
                      | :? string as port when live.Contains port -> port
                      | _ -> () ]
    |> List.distinct

let private find () =
    if not (OperatingSystem.IsWindows()) then
        raise (PrinterException "Automatic port detection works on Windows only. Choose the port in the settings.")

    match findOnWindows () with
    | [ port ] -> port
    | [] -> raise (PrinterException("No Niimbot printer is connected over USB.", null, PrinterTrouble.Unplugged))
    | ports ->
        let names = String.concat ", " ports
        raise (PrinterException $"Several printers are connected ({names}). Choose one of them in the settings.")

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
    | :? UnauthorizedAccessException as error ->
        port.Dispose()
        raise (PrinterException($"{name} is in use by another program.", error, PrinterTrouble.PortBusy))
    | :? IOException as error ->
        port.Dispose()
        raise (PrinterException($"Cannot open {name}: {error.Message}", error, PrinterTrouble.Unplugged))
