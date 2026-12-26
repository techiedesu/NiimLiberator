module NiimLiberator.Tests.PrinterClientTests

open NiimLiberator
open NUnit.Framework

let private bitmap =
    { Tone = Tone.BlackAndWhite
      Width = 576
      Rows = [| Array.zeroCreate 72; [| yield! Array.zeroCreate 71; 0x01uy |] |] }

/// The sequence was confirmed on paper with a B21 Pro; a change here can shrink or blank the label.
[<Test>]
let ``prints with the B21 Pro sequence`` () =
    use printer = new FakePrinter()
    PrinterClient(printer).Print(bitmap, 4, false)

    let commands = printer.Packets |> List.map _.Command

    let expected =
        [ 0x40uy
          0x59uy
          0x23uy
          0x21uy
          0x01uy
          0xA3uy
          0x13uy
          0x85uy
          0x85uy
          0xE3uy
          0xA3uy
          0xF3uy
          0xDCuy ]

    Assert.That(commands, same expected)
    Assert.That(printer.Sent 0x21uy, same [ [| 4uy |] ])
    Assert.That(printer.Sent 0x01uy, same [ [| 0uy; 1uy; 0uy; 0uy; 0uy; 0uy; 0uy; 0uy; 0uy |] ])

    // Rows, then columns (576 = 0x0240), then one copy.
    let size = [| 0uy; 2uy; 2uy; 0x40uy; 0uy; 1uy; 0uy; 0uy; 0uy; 0uy; 0uy; 0uy; 0uy |]
    Assert.That(printer.Sent 0x13uy, same [ size ])

    // The black dot is under the last third of the head.
    let row = printer.Sent 0x85uy |> List.last
    Assert.That(row[..5], same [| 0uy; 1uy; 0uy; 0uy; 1uy; 1uy |])
    Assert.That(row[6..], same bitmap.Rows[1])

[<Test>]
let ``reports an error raised while printing`` () =
    use printer = new FakePrinter(statusError = 2uy)

    let error =
        Assert.Throws<PrinterException>(fun () -> PrinterClient(printer).Print(bitmap, 3, false))

    Assert.That(error.Message, Does.Contain "out of labels")

[<Test>]
let ``refuses an unknown model before printing`` () =
    use printer = new FakePrinter(modelId = 768)

    let error =
        Assert.Throws<PrinterException>(fun () -> PrinterClient(printer).Print(bitmap, 3, false))

    Assert.That(error.Message, Does.Contain "768")
    Assert.That(printer.Sent 0x01uy, Is.Empty)

[<Test>]
let ``reads the state of the printer and the roll`` () =
    use printer = new FakePrinter()
    let status = PrinterClient(printer).Status()
    Assert.That(status.LabelSize, same (Some { Width = 50.0; Height = 30.0 }))
    Assert.That((status.CoverOpen, status.LabelsInserted), same ((false, true)))
