module NiimLiberator.Tests.ConfigTests

open System.IO
open NiimLiberator
open NUnit.Framework

let private inFile (content: string option) (work: string -> unit) =
    let directory = Directory.CreateTempSubdirectory "niimliberator"

    try
        let file = Path.Combine(directory.FullName, "settings", "config.json")

        content
        |> Option.iter (fun content ->
            Directory.CreateDirectory(Path.GetDirectoryName file) |> ignore
            File.WriteAllText(file, content))

        work file
    finally
        directory.Delete true

[<Test>]
let ``saved settings are read back`` () =
    let config =
        { Density = 5
          Threshold = 200
          Labels = [ 40, 60; 50, 30 ]
          ShiftRight = -1.6m
          ShiftDown = 0.5m
          AutoOff = AutoOff.Never
          UsbPort = Some "COM7"
          IppPort = 9100
          CheckForUpdates = false
          LookUpRolls = false }

    inFile None (fun file ->
        Config.save file config
        Assert.That(Config.load file, same config))

/// The program must start, or the settings could not be repaired in it.
[<TestCase("")>]
[<TestCase("{")>]
[<TestCase("[]")>]
[<TestCase("""{"density":9,"threshold":"dark","labels":"80x50","auto_off":"soon","usb_port":7,"ipp_port":80,"check_for_updates":"no","look_up_rolls":1,"shift_right":9,"shift_down":"up"}""")>]
let ``wrong settings give way to the standard ones`` (content: string) =
    inFile (Some content) (fun file -> Assert.That(Config.load file, same Config.standard))

[<Test>]
let ``one wrong setting does not spoil the others`` () =
    inFile (Some """{"density":9,"threshold":90}""") (fun file ->
        Assert.That(Config.load file, same { Config.standard with Threshold = 90 }))

[<Test>]
let ``label sizes must fit the printer`` () =
    Assert.That(Config.parseLabels "50x80;40x30; 50x80", same (Some [ 50, 80; 40, 30 ]))

    for wrong in [ ""; ";"; "big"; "80x50"; "50x30;50x300" ] do
        Assert.That(Config.parseLabels wrong, same None, wrong)
