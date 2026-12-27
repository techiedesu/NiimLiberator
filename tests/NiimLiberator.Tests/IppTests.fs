module NiimLiberator.Tests.IppTests

open System
open System.Buffers.Binary
open System.Diagnostics
open System.IO
open System.Net
open System.Net.Http
open System.Net.Http.Headers
open System.Text
open System.Threading
open System.Threading.Tasks
open Microsoft.AspNetCore.Builder
open Microsoft.AspNetCore.TestHost
open NiimLiberator
open NUnit.Framework

let private model = PrinterModel.B21Pro

/// A page in shades of gray whose lines are already packed.
let private page width height (lines: byte[]) =
    let header = Array.zeroCreate<byte> 1796

    for offset, value in
        [ 276, 300
          280, 300
          372, width
          376, height
          384, 8
          388, 8
          392, width
          400, 18 ] do
        BinaryPrimitives.WriteInt32BigEndian(Span(header, offset, 4), value)

    Array.append header lines

let private document pages = Array.concat ("RaS2"B :: pages)

/// 591x354 is 50x30 mm: 354 white lines.
let private blankLabel = page 591 354 [| 255uy; 128uy; 97uy; 128uy |]

let private decode data =
    match Raster.decode model Tone.BlackAndWhite 128 data with
    | Ok pages -> pages
    | Error reason -> failwith reason

[<Test>]
let ``unpacks runs, literals, and repeated lines`` () =
    // Two equal lines: 3 black, 2 literal (white, black), white to the end. Then a white one.
    let lines = [| 1uy; 2uy; 0uy; 255uy; 255uy; 0uy; 128uy; 0uy; 128uy |]
    let pages = document [ page 16 3 lines ] |> decode
    let row = [| 0b11101000uy; 0uy |]
    Assert.That(pages.Head.Rows, same [| row; row; [| 0uy; 0uy |] |])

[<Test>]
let ``a label wider than the head loses equal strips`` () =
    // One black dot at 7, the first column that is kept.
    let lines = [| 0uy; 6uy; 255uy; 0uy; 0uy; 128uy |]
    let bitmap = (document [ page 591 1 lines ] |> decode).Head
    Assert.That(bitmap.Width, same 576)
    Assert.That(bitmap.Rows[0][0], same 0x80uy)

[<Test>]
let ``rejects damaged documents`` () =
    let isError data =
        Raster.decode model Tone.BlackAndWhite 128 data |> Result.isError

    Assert.That(isError [||])
    Assert.That(isError "RaS2"B)
    Assert.That(document [ blankLabel[..1798] ] |> isError, "cut short")
    Assert.That(document [ page 16 1 [| 0uy; 127uy; 0uy |] ] |> isError, "run past the line")
    Assert.That(document [ page 16 1 [| 1uy; 128uy |] ] |> isError, "lines past the page")
    Assert.That(document [ page 2480 1 [| 0uy; 128uy |] ] |> isError, "A4")

[<Test>]
let ``a flat gray keeps its darkness on paper`` () =
    let darkness =
        dict
            [ 7uy, 0.0
              8uy, 0.16
              9uy, 0.32
              10uy, 0.48
              11uy, 0.67
              12uy, 0.82
              13uy, 0.88
              14uy, 0.96
              15uy, 1.0 ]

    for brightness in [ 230uy; 160uy; 100uy; 40uy ] do
        // 64 equal lines of 128 dots.
        let data = document [ page 128 64 [| 63uy; 127uy; brightness |] ]

        match Raster.decode model Tone.Grayscale 128 data with
        | Error reason -> Assert.Fail reason
        | Ok pages ->
            let printed =
                pages.Head.Rows
                |> Seq.collect (Seq.collect (fun pair -> [ pair >>> 4; pair &&& 15uy ]))
                |> Seq.averageBy (fun level -> darkness[level])

            Assert.That(printed, Is.EqualTo(1.0 - float brightness / 255.0).Within 0.02)

let private message (operation: byte) (attributes: (byte * string * byte[]) list) (document: byte[]) =
    let sized (bytes: byte[]) =
        Array.append [| byte (bytes.Length >>> 8); byte bytes.Length |] bytes

    let encode (tag, name: string, value) =
        Array.concat [ [| tag |]; sized (Encoding.UTF8.GetBytes name); sized value ]

    let header = [| 2uy; 0uy; 0uy; operation; 0uy; 0uy; 0uy; 7uy; 1uy |]
    Array.concat [ header; yield! List.map encode attributes; [| 3uy |]; document ]

let private start config connect =
    let builder = WebApplication.CreateBuilder()
    builder.WebHost.UseTestServer() |> ignore
    IppServer.Create(builder, config, connect)

/// Sends the messages and lets the service work until `finished`.
let private sendFor (limit: TimeSpan) connect (contentType: string) (finished: unit -> bool) (messages: byte[] list) =
    task {
        use server = start Config.standard connect
        do! server.App.StartAsync()
        use client = server.App.GetTestClient()
        let responses = ResizeArray()

        for message in messages do
            let content = new ByteArrayContent(message)
            content.Headers.ContentType <- MediaTypeHeaderValue contentType
            let! response = client.PostAsync("/ipp/print", content)
            let! body = response.Content.ReadAsByteArrayAsync()
            responses.Add(response.StatusCode, body)

        let clock = Stopwatch.StartNew()

        while not (finished ()) && clock.Elapsed < limit do
            do! Task.Delay 20

        return List.ofSeq responses
    }

let private send connect =
    sendFor (TimeSpan.FromSeconds 10.0) connect

let private ipp = "application/ipp"

let private printed count (printer: FakePrinter) () = printer.Sent(0xF3uy).Length >= count

let private atOnce () = true

let private status (response: HttpStatusCode * byte[]) =
    BinaryPrimitives.ReadUInt16BigEndian(ReadOnlySpan(snd response, 2, 2)) |> int

let private copies = 0x21uy, "copies", [| 0uy; 0uy; 0uy; 2uy |]

let private quality (value: byte) =
    0x23uy, "print-quality", [| 0uy; 0uy; 0uy; value |]

let private job = 0x21uy, "job-id", [| 0uy; 0uy; 0uy; 1uy |]

[<Test>]
let ``prints every page and copy of a job`` () =
    task {
        use printer = new FakePrinter()

        let! responses =
            [ message 2uy [ copies ] (document [ blankLabel; blankLabel ]) ]
            |> send (fun () -> printer) ipp (printed 4 printer)

        Assert.That(status responses.Head, same 0)
        Assert.That(printer.Sent(0x01uy).Length, same 4)
        Assert.That(printer.Sent(0x85uy).Length, same (4 * 354))
    }

[<Test>]
let ``prints a job whose document comes separately, and only once`` () =
    task {
        use printer = new FakePrinter()

        let! responses =
            [ message 5uy [ copies ] [||]
              message 6uy [ job ] (document [ blankLabel ])
              message 6uy [ job ] (document [ blankLabel ]) ]
            |> send (fun () -> printer) ipp (printed 2 printer)

        Assert.That(responses |> List.map status, same [ 0; 0; 0x0404 ])
        Assert.That(printer.Sent(0x01uy).Length, same 2)
    }

[<Test>]
let ``quality selects speed and shades of gray`` () =
    task {
        // One line: a black half and a white one.
        let halves =
            document [ page 576 1 [| 0uy; 127uy; 0uy; 127uy; 0uy; 31uy; 0uy; 128uy |] ]

        for value, color, fast in [ 3uy, 0uy, 1uy; 4uy, 0uy, 0uy; 5uy, 3uy, 0uy ] do
            use printer = new FakePrinter()

            let! _ =
                [ message 2uy [ quality value ] halves ]
                |> send (fun () -> printer) ipp (printed 1 printer)

            let start = (printer.Sent 0x01uy).Head
            Assert.That((start[6], start[7]), same ((color, fast)))

            if value = 5uy then
                let row = (printer.Sent 0x8Duy).Head
                Assert.That(row[..4], same [| 0x86uy; 0uy; 0uy; 1uy; 0uy |])
                Assert.That(row[5..], same (Array.append (Array.create 144 0xFFuy) (Array.zeroCreate 144)))
    }

[<Test>]
let ``a job waits for the printer and goes on where it stopped`` () =
    task {
        use printer = new FakePrinter()
        let mutable attempts = 0

        // Off at first; then loses the connection at the second label.
        let connect () : Stream =
            attempts <- attempts + 1

            match attempts with
            | 1 -> raise (PrinterException "The printer does not respond.")
            | 2 -> new FailingStream(printer, (fun () -> printer.Sent(0x01uy).Length = 2))
            | _ -> printer

        let! responses =
            [ message 2uy [ copies ] (document [ blankLabel ]) ]
            |> send connect ipp (printed 2 printer)

        Assert.That(status responses.Head, same 0)
        Assert.That(attempts, same 3)
        Assert.That(printer.Sent(0xF3uy).Length, same 2)
    }

/// Repeating it would feed out label after label.
[<Test>]
let ``a label that got stuck is not repeated`` () =
    task {
        use printer = new FakePrinter(progress = 40uy)
        let clock = Stopwatch.StartNew()

        let! _ =
            [ message 2uy [] (document [ blankLabel ]) ]
            |> sendFor (TimeSpan.FromSeconds 22.0) (fun () -> printer) ipp (fun () -> clock.Elapsed.TotalSeconds > 20.0)

        Assert.That(printer.Sent(0x01uy).Length, same 1)
    }

let private eventually (condition: unit -> bool) =
    task {
        let clock = Stopwatch.StartNew()

        while not (condition ()) && clock.Elapsed < TimeSpan.FromSeconds 5.0 do
            do! Task.Delay 20

        Assert.That(condition ())
    }

[<Test>]
let ``a waiting job is shown and can be cancelled`` () =
    task {
        let unplugged () : Stream =
            raise (PrinterException "No Niimbot printer is connected over USB.")

        use server = start Config.standard unplugged
        do! server.App.StartAsync()
        use client = server.App.GetTestClient()
        let content = new ByteArrayContent(message 2uy [ copies ] (document [ blankLabel ]))
        content.Headers.ContentType <- MediaTypeHeaderValue ipp
        let! _ = client.PostAsync("/ipp/print", content)

        do!
            eventually (fun () ->
                match server.State.Jobs with
                | [ { Printed = 0
                      Total = 2
                      Waiting = Some _ } ] -> true
                | _ -> false)

        Assert.That(server.Cancel 1)
        do! eventually (fun () -> server.State.Jobs.IsEmpty)
        Assert.That(server.Cancel 1, same false)
    }

[<Test>]
let ``the shift reaches the printer`` () =
    task {
        use printer = new FakePrinter()

        use server = start { Config.standard with ShiftRight = 1m } (fun () -> printer)

        // One black dot in the first column; 1 mm is 12 dots.
        let row = Array.zeroCreate<byte> 72
        row[0] <- 0x80uy

        do!
            server.Print
                { Tone = Tone.BlackAndWhite
                  Width = 576
                  Rows = [| row |] }

        let sent = (printer.Sent 0x85uy).Head[6..]
        Assert.That(sent[..2], same [| 0uy; 0x08uy; 0uy |])
    }

[<Test>]
let ``remembers what the printer has said`` () =
    task {
        use printer = new FakePrinter()
        use server = start Config.standard (fun () -> printer)
        Assert.That(server.State.Printer.Status, same None)
        do! server.Refresh CancellationToken.None
        let asked = printer.Packets.Length
        Assert.That(server.State.Printer.Status.Value.LabelSize, same (Some { Width = 50.0; Height = 30.0 }))
        Assert.That(printer.Packets.Length, same asked)
    }

[<Test>]
let ``keeps the printer from switching off`` () =
    task {
        use printer = new FakePrinter()

        use server =
            start
                { Config.standard with
                    AutoOff = AutoOff.Never }
                (fun () -> printer)

        do! server.App.StartAsync()
        do! eventually (fun () -> not (printer.Sent 0x27uy).IsEmpty)
        Assert.That(printer.Sent 0x27uy, same [ [| 4uy |] ])
    }

[<Test>]
let ``rejects foreign documents and unknown operations`` () =
    task {
        use printer = new FakePrinter()

        let! responses =
            [ message 2uy [] "%PDF"B; message 0x3Cuy [] [||] ]
            |> send (fun () -> printer) ipp atOnce

        Assert.That(responses |> List.map status, same [ 0x0411; 0x0501 ])
        Assert.That(printer.Packets, Is.Empty)
    }

/// A web page can send plain text without asking the browser, and can point its own name at this computer.
[<Test>]
let ``another site cannot print`` () =
    task {
        use printer = new FakePrinter()
        use server = start Config.standard (fun () -> printer)
        do! server.App.StartAsync()
        use client = server.App.GetTestClient()

        let send (contentType: string) (host: string) =
            task {
                let content = new ByteArrayContent(message 2uy [] (document [ blankLabel ]))
                content.Headers.ContentType <- MediaTypeHeaderValue contentType

                let request =
                    new HttpRequestMessage(HttpMethod.Post, "/ipp/print", Content = content)

                request.Headers.Host <- host
                let! response = client.SendAsync request
                return response.StatusCode
            }

        let! plainText = send "text/plain" "127.0.0.1"
        Assert.That(plainText, same HttpStatusCode.UnsupportedMediaType)
        let! rebound = send ipp "evil.example"
        Assert.That(rebound, same HttpStatusCode.BadRequest)
        Assert.That(printer.Packets, Is.Empty)
    }
