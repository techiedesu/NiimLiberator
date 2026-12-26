namespace NiimLiberator

open System
open System.Buffers.Binary
open System.Collections.Generic
open System.Diagnostics
open System.IO
open System.Text
open System.Threading

[<RequireQualifiedAccess>]
type PrinterTrouble =
    /// No printer on USB.
    | Unplugged
    /// Another program holds the port.
    | PortBusy
    /// Connected, but silent: switched off or asleep.
    | Silent
    | CoverOpen
    | OutOfLabels
    /// The label may be out or not, so printing it again on its own would waste labels.
    | Stalled
    | Other

/// The printer is missing, busy, or refused the job. The message is meant for the user.
type PrinterException(message: string, inner: exn, trouble: PrinterTrouble) =
    inherit Exception(message, inner)
    new(message, inner) = PrinterException(message, inner, PrinterTrouble.Other)
    new(message) = PrinterException(message, null)
    member _.Trouble = trouble

type PrinterModel =
    { Id: int
      Name: string
      HeadDots: int
      Dpi: int }

    static member B21Pro =
        { Id = 785
          Name = "B21 Pro"
          HeadDots = 576
          Dpi = 300 }

type LoadedLabel =
    { Barcode: string
      Serial: string
      Used: int
      Total: int }

type LabelSize = { Width: float; Height: float }

type PrinterStatus =
    {
        Model: string
        Serial: string
        /// Charge as the printer reports it, 0 to 4.
        Battery: int
        /// The auto-off timer of the printer, 1 to 4: 15, 30, 45 or 60 minutes, then the longest one.
        AutoOff: int
        Firmware: string
        CoverOpen: bool
        LabelsInserted: bool
        /// Read from the RFID tag of the roll; absent when the roll has none.
        Label: LoadedLabel option
        /// Size of one label of the roll in millimetres, as the printer sees it.
        LabelSize: LabelSize option
    }

[<RequireQualifiedAccess>]
module private Command =
    [<Literal>]
    let Rejected = 0xDBuy

    [<Literal>]
    let NotSupported = 0x00uy

    [<Literal>]
    let PrintStart = 0x01uy

    [<Literal>]
    let SetPageSize = 0x13uy

    [<Literal>]
    let Rfid = 0x1Auy

    [<Literal>]
    let SetDensity = 0x21uy

    [<Literal>]
    let SetLabelType = 0x23uy

    [<Literal>]
    let SetAutoOff = 0x27uy

    [<Literal>]
    let Info = 0x40uy

    [<Literal>]
    let PaperInfo = 0x59uy

    [<Literal>]
    let BitmapRow = 0x85uy

    [<Literal>]
    let GrayRow = 0x8Duy

    [<Literal>]
    let PrintStatus = 0xA3uy

    [<Literal>]
    let Heartbeat = 0xDCuy

    [<Literal>]
    let PageEnd = 0xE3uy

    [<Literal>]
    let PrintEnd = 0xF3uy

[<RequireQualifiedAccess>]
module private Info =
    [<Literal>]
    let AutoOff = 7uy

    [<Literal>]
    let Model = 8uy

    [<Literal>]
    let Firmware = 9uy

    [<Literal>]
    let Battery = 10uy

    [<Literal>]
    let Serial = 11uy

/// Talks to a printer over an open connection whose reads time out quickly.
///
/// Printing follows the `D110M_V4` task of niimbluelib, the one the B21 Pro needs. The older B21 flow
/// also makes it print, but at the wrong size.
type PrinterClient(stream: Stream) =
    /// Only models checked on real hardware belong here: the head width and the print flow differ.
    static let models = [ PrinterModel.B21Pro ]

    let responseTimeout = TimeSpan.FromSeconds 3.0
    let pageTimeout = TimeSpan.FromSeconds 10.0
    let startTimeout = TimeSpan.FromSeconds 5.0
    let stallTimeout = TimeSpan.FromSeconds 15.0
    let received = List<byte>()
    let chunk = Array.zeroCreate<byte> 1024

    let reject (code: byte) =
        let trouble, reason =
            match code with
            | 0x01uy -> PrinterTrouble.CoverOpen, "the cover is open"
            | 0x02uy
            | 0x08uy -> PrinterTrouble.OutOfLabels, "it is out of labels"
            | 0x03uy -> PrinterTrouble.Other, "the battery is low"
            | 0x07uy -> PrinterTrouble.Other, "it is overheated"
            | 0x09uy -> PrinterTrouble.Other, "it is busy"
            | 0x10uy -> PrinterTrouble.Other, "the labels do not suit it"
            | code -> PrinterTrouble.Other, $"error code {code}"

        raise (PrinterException($"The printer refused the job: {reason}.", null, trouble))

    let send command data =
        stream.Write(ReadOnlySpan(Packet.encode command data))

    let receive () =
        try
            let count = stream.Read(chunk, 0, chunk.Length)
            received.AddRange(ArraySegment(chunk, 0, count))
        with :? TimeoutException ->
            ()

    let request (timeout: TimeSpan) command data response =
        send command data
        let clock = Stopwatch.StartNew()

        let rec wait () =
            match Packet.tryTake received with
            | ValueSome packet when packet.Command = response -> packet.Data
            | ValueSome { Command = Command.Rejected
                          Data = data } -> reject (Array.tryHead data |> Option.defaultValue 0uy)
            | ValueSome { Command = Command.NotSupported } ->
                raise (PrinterException $"The printer does not support command 0x{command:X2}.")
            // An answer to something sent earlier without waiting.
            | ValueSome _ -> wait ()
            | ValueNone when clock.Elapsed > timeout ->
                raise (
                    PrinterException(
                        "The printer does not respond. Check that it is switched on.",
                        null,
                        PrinterTrouble.Silent
                    )
                )
            | ValueNone ->
                receive ()
                wait ()

        wait ()

    let info key =
        request responseTimeout Command.Info [| key |] (Command.Info + key)

    let bigEndian (data: byte[]) =
        data |> Array.fold (fun value next -> value * 256 + int next) 0

    let model =
        lazy
            (let id =
                match info Info.Model with
                | [| high |] -> int high * 256
                | data -> bigEndian data

             match models |> List.tryFind (fun model -> model.Id = id) with
             | Some model -> model
             | None -> raise (PrinterException $"Printer model {id} is not supported yet."))

    /// The header holds the number of black dots under each third of the head.
    let bitmapRow (headDots: int) (y: int) (row: byte[]) =
        let third = headDots / 24
        let counts = Array.zeroCreate<byte> 3

        row
        |> Array.iteri (fun at bits -> counts[at / third] <- counts[at / third] + byte (Byte.PopCount bits))

        [| byte (y >>> 8); byte y; yield! counts; 1uy; yield! row |]

    /// A row in shades of gray; blank ones are sent without dots.
    let grayRow (y: int) (row: byte[]) =
        let high, low = byte (y >>> 8), byte y

        if row |> Array.forall ((=) 0uy) then
            [| 0x84uy; high; low; 1uy; 0uy |]
        else
            [| 0x86uy; high; low; 1uy; 0uy; yield! row |]

    /// The type of the roll for `SetLabelType` and the size of its labels, which the printer learns
    /// from the RFID tag. Without a tag it is taken for the ordinary roll with gaps between labels.
    let roll =
        lazy
            (let data = request responseTimeout Command.PaperInfo [| 1uy |] 0x69uy

             if data.Length < 17 || data[4] = 0uy then
                 1uy, None
             else
                 let tenths at = bigEndian data[at .. at + 1]
                 let gap, pitch, width = tenths 5, tenths 7, tenths 11

                 data[4],
                 (if width > 0 && pitch > gap then
                      Some
                          { Width = float width / 10.0
                            Height = float (pitch - gap) / 10.0 }
                  else
                      None))

    /// Follows the label by the progress the printer reports: a gray one takes four times as long.
    let waitUntilPrinted () =
        let clock = Stopwatch.StartNew()

        let rec poll started (last: byte[]) =
            let status = request responseTimeout Command.PrintStatus [| 1uy |] 0xB3uy

            if status.Length = 10 && status[6] <> 0uy then
                reject status[6]

            if BinaryPrimitives.ReadUInt16BigEndian(ReadOnlySpan status) = 0us then
                // Printing and feeding in percent; both stay at 100 until the label starts.
                let progress = status[2..3]
                let started = started || progress <> [| 100uy; 100uy |]

                if progress <> last then
                    clock.Restart()
                elif not started && clock.Elapsed > startTimeout then
                    raise (PrinterException "The printer did not start the label.")
                elif clock.Elapsed > stallTimeout then
                    raise (
                        PrinterException("The printer stopped in the middle of a label.", null, PrinterTrouble.Stalled)
                    )

                Thread.Sleep 200
                poll started progress

        poll false [||]

    let rfid () =
        let data = request responseTimeout Command.Rfid [| 1uy |] 0x1Buy

        // A roll without a tag answers with a single zero.
        if data.Length < 9 then
            None
        else
            let text at =
                let length = int data[at]
                Encoding.ASCII.GetString(data, at + 1, length), at + 1 + length

            let barcode, next = text 8
            let serial, next = text next

            Some
                { Barcode = barcode
                  Serial = serial
                  Total = bigEndian data[next .. next + 1]
                  Used = bigEndian data[next + 2 .. next + 3] }

    member _.Model = model.Value

    member _.Status() =
        // Charge, temperature, cover, labels; zero stands for "closed" and "inserted".
        let sensors = request responseTimeout Command.Heartbeat [| 4uy |] 0xD9uy
        let firmware = info Info.Firmware

        { Model = model.Value.Name
          Serial = Encoding.ASCII.GetString(info Info.Serial)
          Battery = bigEndian (info Info.Battery)
          AutoOff = bigEndian (info Info.AutoOff)
          Firmware = firmware |> Array.map string |> String.concat "."
          CoverOpen = sensors.Length > 5 && sensors[4] <> 0uy
          LabelsInserted = sensors.Length <= 5 || sensors[5] = 0uy
          Label = rfid ()
          LabelSize = snd roll.Value }

    member _.SetAutoOff(value: int) =
        request responseTimeout Command.SetAutoOff [| byte value |] 0x37uy |> ignore

    /// Prints one label and returns when it is out.
    member _.Print(bitmap: Bitmap, density: int, fast: bool) =
        let headDots = model.Value.HeadDots
        let exchange = request responseTimeout
        let size = Array.zeroCreate<byte> 13
        BinaryPrimitives.WriteUInt16BigEndian(Span(size, 0, 2), uint16 bitmap.Rows.Length)
        BinaryPrimitives.WriteUInt16BigEndian(Span(size, 2, 2), uint16 bitmap.Width)
        BinaryPrimitives.WriteUInt16BigEndian(Span(size, 4, 2), 1us)

        exchange Command.SetLabelType [| fst roll.Value |] 0x33uy |> ignore
        exchange Command.SetDensity [| byte density |] 0x31uy |> ignore

        let color =
            match bitmap.Tone with
            | Tone.BlackAndWhite -> 0uy
            | Tone.Grayscale -> 3uy

        exchange Command.PrintStart [| 0uy; 1uy; 0uy; 0uy; 0uy; 0uy; color; Convert.ToByte fast; 0uy |] 0x02uy
        |> ignore
        // The B21 Pro can lose the first packet after PrintStart and after PrintEnd, so both are
        // followed by one that may be lost.
        send Command.PrintStatus [| 1uy |]
        exchange Command.SetPageSize size 0x14uy |> ignore

        bitmap.Rows
        |> Array.iteri (fun y row ->
            match bitmap.Tone with
            | Tone.BlackAndWhite -> send Command.BitmapRow (bitmapRow headDots y row)
            | Tone.Grayscale -> stream.Write(ReadOnlySpan(Packet.encodeLong Command.GrayRow (grayRow y row))))

        request pageTimeout Command.PageEnd [| 1uy |] 0xE4uy |> ignore
        waitUntilPrinted ()
        exchange Command.PrintEnd [| 1uy |] 0xF4uy |> ignore
        send Command.Heartbeat [| 1uy |]
        // The port is closed right after this; a command cut in half can spoil the next label.
        Thread.Sleep 100
