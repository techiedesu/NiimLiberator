module NiimLiberator.Tray.Tests.StateTests

open System.Threading.Tasks
open NiimLiberator
open NiimLiberator.Tray
open NUnit.Framework

/// Runs a message and everything that follows from it.
let private run environment msg model =
    let mutable model = model

    let rec dispatch msg =
        let next, commands = State.update environment msg model
        model <- next
        commands |> List.iter (fun command -> command dispatch)

    dispatch msg
    model

let private density value =
    Msg.Edit(fun config -> { config with Density = value })

[<Test>]
let ``saving writes the settings, then starts the server with them`` () =
    let mutable log = []

    let environment =
        { Samples.environment Samples.ready with
            Save = fun config -> log <- $"save {config.IppPort}" :: log
            Start =
                fun config ->
                    log <- $"start {config.IppPort}" :: log
                    Task.FromResult(Ok()) }

    let model =
        Samples.model Samples.ready
        |> run environment (Msg.Edit(fun config -> { config with IppPort = 9100 }))
        |> run environment Msg.Save

    Assert.That(List.rev log, same [ "save 9100"; "start 9100" ])
    Assert.That(model.Saved.IppPort, same 9100)
    Assert.That(model.PrinterOutdated, "the system prints to the old port")
    Assert.That(model.Work, same None)

[<Test>]
let ``changing the density does not touch the system printer`` () =
    let environment = Samples.environment Samples.ready

    let model =
        Samples.model Samples.ready
        |> run environment (density 4)
        |> run environment Msg.Save

    Assert.That(model.Saved.Density, same 4)
    Assert.That(model.PrinterOutdated, same false)

[<Test>]
let ``settings are not saved while a job is waiting, because it would be lost`` () =
    let environment =
        { Samples.environment Samples.waiting with
            Start = fun _ -> failwith "must not start" }

    let model =
        Samples.model Samples.waiting
        |> run environment (density 4)
        |> run environment Msg.Save

    Assert.That(model.Saved.Density, same 3)
    Assert.That(model.Notice, same None)

[<Test>]
let ``a taken port is reported and can be changed`` () =
    let environment =
        { Samples.environment Samples.ready with
            ReadState = fun () -> None
            Start =
                fun config ->
                    if config.IppPort = 8000 then
                        Error "Port 8000 is used."
                    else
                        Ok()
                    |> Task.FromResult }

    let model = Samples.model Samples.ready |> run environment Msg.Start
    Assert.That(model.Server, same (Server.Failed "Port 8000 is used."))

    let model =
        model
        |> run environment (Msg.Edit(fun config -> { config with IppPort = 8001 }))
        |> run (Samples.environment Samples.ready) Msg.Save

    Assert.That(model.State, same (Some Samples.ready))

[<Test>]
let ``the size of the loaded roll becomes the default`` () =
    let environment = Samples.environment Samples.ready
    let model = Samples.model Samples.ready |> run environment (Msg.EditLabels "40x60")
    Assert.That(State.missingLabel model, same (Some(50, 30)))
    let model = model |> run environment Msg.UseLoadedLabel
    Assert.That(model.Labels, same "50x30; 40x60")
    Assert.That(State.missingLabel model, same None)

[<Test>]
let ``looks up every roll once and only when allowed`` () =
    let mutable asked = []

    let environment =
        { Samples.environment Samples.ready with
            FindRoll =
                fun barcode ->
                    asked <- barcode :: asked
                    Task.FromResult None }

    let start = Samples.model Samples.ready
    let tick = Msg.Tick Samples.now
    start |> run environment tick |> run environment tick |> ignore
    Assert.That(asked, same [ "10262260" ])

    let model =
        { start with
            Saved = { start.Saved with LookUpRolls = false } }
        |> run environment tick

    Assert.That(asked.Length, same 1)
    Assert.That(model.Roll, same None)

let private newer: Updates.Update =
    { Version = System.Version(9, 9, 9)
      Page = System.Uri "https://github.com/techiedesu/NiimLiberator/releases"
      Installer = None
      Changes =
        [ { Kind = "Added"
            Text = "Shift the print" } ] }

[<Test>]
let ``a failed check keeps the update that was found before`` () =
    let environment = Samples.environment Samples.ready

    let model =
        Samples.model Samples.ready
        |> run environment (Msg.UpdateFound(Some newer))
        |> run environment Msg.FindUpdate

    Assert.That(model.Update, same (Some newer))
    Assert.That(model.Notice, same None)

[<Test>]
let ``GitHub is not asked when the user does not want it`` () =
    let environment =
        { Samples.environment Samples.ready with
            FindUpdate = fun () -> failwith "must not ask" }

    let model =
        { Samples.model Samples.ready with
            Saved =
                { Config.standard with
                    CheckForUpdates = false } }

    Assert.That((run environment Msg.FindUpdate model).Notice, same None)

[<Test>]
let ``an update that cannot be installed is explained, and not started over a job`` () =
    let environment state =
        { Samples.environment state with
            InstallUpdate = fun _ _ -> Task.FromResult(Error "offline") }

    let install state =
        { Samples.model state with
            Update = Some newer }
        |> run (environment state) Msg.InstallUpdate

    let model = install Samples.ready
    Assert.That(model.Notice, same (Some { Failed = true; Text = "offline" }))
    Assert.That(model.Work, same None)
    Assert.That((install Samples.waiting).Notice, same None)
