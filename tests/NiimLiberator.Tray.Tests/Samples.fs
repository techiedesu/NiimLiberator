namespace NiimLiberator.Tray.Tests

open System
open System.Threading.Tasks
open NiimLiberator
open NiimLiberator.Tray
open NUnit.Framework

[<AutoOpen>]
module Constraints =
    /// `Is.EqualTo` for any type: its generic overloads are ambiguous to F#.
    let same (expected: obj) = Is.EqualTo expected

module Samples =
    let now = DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero)

    let ready =
        { Printer =
            { Status =
                Some
                    { Model = "B21 Pro"
                      Serial = "H812345678"
                      Battery = 4
                      AutoOff = 3
                      Firmware = "3.13"
                      CoverOpen = false
                      LabelsInserted = true
                      Label =
                        Some
                            { Barcode = "10262260"
                              Serial = "PZ1H000000000001"
                              Used = 25
                              Total = 276 }
                      LabelSize = Some { Width = 50.0; Height = 30.0 } }
              ReadAt = Some(now.AddMinutes -5.0)
              Problem = None }
          Jobs = [] }

    let waiting =
        { ready with
            Jobs =
                [ { Id = 7
                    Name = "Attic"
                    Printed = 1
                    Total = 3
                    Waiting =
                      Some
                          { Trouble = PrinterTrouble.CoverOpen
                            Message = "The cover is open." } } ] }

    /// Every action succeeds at once, and the server is in the given state.
    let environment state =
        { Start = fun _ -> Task.FromResult(Ok())
          ReadState = fun () -> Some state
          Refresh = fun () -> Task.FromResult()
          Save = ignore
          SetAtLogon = ignore
          WindowsPrinterExists = fun () -> Task.FromResult true
          AddWindowsPrinter = fun _ -> Task.FromResult(Ok())
          PrintTest = fun _ _ -> Task.FromResult()
          CancelJob = ignore
          OpenLogs = ignore
          OpenPage = ignore
          OpenNotices = ignore
          FindUpdate = fun () -> Task.FromResult None
          FindRoll =
            fun _ ->
                Task.FromResult(
                    Some
                        { Name = "T50*30-220White"
                          Picture = None }
                )
          InstallUpdate = fun _ _ -> Task.FromResult(Ok()) }

    let model state =
        let model, _ = State.init (environment state) Config.standard true now

        { model with
            Server = Server.Running state
            WindowsPrinter = Some true }
