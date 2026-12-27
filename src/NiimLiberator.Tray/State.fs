namespace NiimLiberator.Tray

open System
open System.Threading.Tasks
open Elmish
open NiimLiberator
open NiimLiberator.Tray.Rolls
open NiimLiberator.Tray.Updates

[<RequireQualifiedAccess>]
type Server =
    | Starting
    | Failed of string
    | Running of ServerState

[<RequireQualifiedAccess>]
type Work =
    | Saving
    | AddingPrinter
    | PrintingTest
    | Updating

[<RequireQualifiedAccess>]
type Tab =
    | Status
    | Settings
    | About

type Notice = { Failed: bool; Text: string }

type Model =
    {
        Server: Server
        /// The printer is being asked right now.
        Refreshing: bool
        Saved: Config
        Edited: Config
        /// Label sizes stay text until they make sense; `Edited` has the last sizes that did.
        Labels: string
        AtLogon: bool
        /// `None` until Windows has answered.
        WindowsPrinter: bool option
        /// Something Windows remembers has changed since the printer was added to it.
        PrinterOutdated: bool
        Work: Work option
        /// A newer version, when there is one.
        Update: Update option
        /// Barcode of the roll that was looked up last, and what the catalogue knows about it.
        Roll: (string * Roll option) option
        Tab: Tab
        /// Narrows Settings and About to what contains these words.
        Search: string
        /// Licenses that were opened, by the name of the software, and whether they still are.
        /// A closed one keeps its text, so that it can fold.
        Licenses: Map<string, bool>
        Notice: Notice option
        Now: DateTimeOffset
    }

    member this.State =
        match this.Server with
        | Server.Running state -> Some state
        | Server.Starting
        | Server.Failed _ -> None

    member this.Jobs = this.State |> Option.map _.Jobs |> Option.defaultValue []
    member this.Status = this.State |> Option.bind _.Printer.Status
    member this.LabelsAreValid = (Config.parseLabels this.Labels).IsSome
    member this.HasChanges = this.Edited <> this.Saved || not this.LabelsAreValid

[<RequireQualifiedAccess>]
type Msg =
    | Tick of DateTimeOffset
    | Start
    | Started of Result<unit, string>
    | Refresh
    | Refreshed
    | Edit of (Config -> Config)
    | EditLabels of string
    | UseLoadedLabel
    | Revert
    | Save
    | SetAtLogon of bool
    | WindowsPrinterChecked of bool
    | AddWindowsPrinter
    | WindowsPrinterAdded of Result<unit, string>
    | PrintTest
    | TestPrinted
    | CancelJob of int
    | OpenLogs
    | OpenPage of address: string
    | OpenNotices of Licenses.Component
    | Show of Tab
    | Search of string
    | ToggleLicense of software: string
    | FindUpdate
    | UpdateFound of Update option
    | RollFound of barcode: string * Roll option
    | InstallUpdate
    | UpdateStarted of Result<unit, string>
    | Failed of exn

/// Everything `State` does to the outside world.
type Environment =
    {
        /// Replaces the running server, if there is one.
        Start: Config -> Task<Result<unit, string>>
        /// `None` while no server is running.
        ReadState: unit -> ServerState option
        Refresh: unit -> Task<unit>
        Save: Config -> unit
        SetAtLogon: bool -> unit
        WindowsPrinterExists: unit -> Task<bool>
        AddWindowsPrinter: Config -> Task<Result<unit, string>>
        PrintTest: Config -> LabelSize option -> Task<unit>
        CancelJob: int -> unit
        OpenLogs: unit -> unit
        OpenPage: string -> unit
        OpenNotices: Licenses.Component -> unit
        FindUpdate: unit -> Task<Update option>
        FindRoll: string -> Task<Roll option>
        InstallUpdate: Update -> bool -> Task<Result<unit, string>>
    }

[<RequireQualifiedAccess>]
module State =
    let private run work toMsg =
        Cmd.OfTask.either work () toMsg Msg.Failed

    let init (environment: Environment) (config: Config) atLogon now =
        { Server = Server.Starting
          Refreshing = false
          Saved = config
          Edited = config
          Labels = Config.formatLabels config.Labels
          AtLogon = atLogon
          WindowsPrinter = None
          PrinterOutdated = false
          Work = None
          Update = None
          Roll = None
          Tab = Tab.Status
          Search = ""
          Licenses = Map.empty
          Notice = None
          Now = now },
        Cmd.batch
            [ Cmd.ofMsg Msg.Start
              run environment.WindowsPrinterExists Msg.WindowsPrinterChecked ]

    let private failed text = Some { Failed = true; Text = text }
    let private done' text = Some { Failed = false; Text = text }

    /// The size of the loaded roll when print dialogs do not offer it.
    let missingLabel (model: Model) =
        model.Status
        |> Option.bind _.LabelSize
        // Ordinary rolls measure whole millimetres.
        |> Option.map (fun size -> int (round size.Width), int (round size.Height))
        |> Option.filter (fun size -> not (List.contains size model.Edited.Labels))

    /// Saving replaces the server, which would lose unfinished jobs.
    let canSave (model: Model) =
        model.Work.IsNone
        && model.Jobs.IsEmpty
        && model.LabelsAreValid
        && model.Edited <> model.Saved

    /// The installer closes the program, which would lose unfinished jobs.
    let canUpdate (model: Model) = model.Work.IsNone && model.Jobs.IsEmpty

    let private readState (environment: Environment) (model: Model) =
        match environment.ReadState() with
        | Some state ->
            { model with
                Server = Server.Running state }
        | None -> model

    let private step (environment: Environment) msg (model: Model) =
        match msg with
        | Msg.Tick now -> readState environment { model with Now = now }, Cmd.none
        | Msg.Start ->
            { model with Server = Server.Starting }, run (fun () -> environment.Start model.Saved) Msg.Started
        | Msg.Started(Ok()) ->
            let model =
                readState
                    environment
                    { model with
                        Notice =
                            if model.Work = Some Work.Saving then
                                done' "Settings are saved."
                            else
                                None
                        Work = None }

            model, Cmd.ofMsg Msg.Refresh
        | Msg.Started(Error reason) ->
            { model with
                Server = Server.Failed reason
                Work = None },
            Cmd.none
        | Msg.Refresh when model.Refreshing || model.State.IsNone || not model.Jobs.IsEmpty -> model, Cmd.none
        | Msg.Refresh -> { model with Refreshing = true }, run environment.Refresh (fun () -> Msg.Refreshed)
        | Msg.Refreshed -> readState environment { model with Refreshing = false }, Cmd.none
        | Msg.Edit change ->
            { model with
                Edited = change model.Edited
                Notice = None },
            Cmd.none
        | Msg.EditLabels text ->
            { model with
                Labels = text
                Edited =
                    { model.Edited with
                        Labels = Config.parseLabels text |> Option.defaultValue model.Edited.Labels }
                Notice = None },
            Cmd.none
        | Msg.UseLoadedLabel ->
            match missingLabel model with
            | None -> model, Cmd.none
            | Some size ->
                // The first size is the default one in print dialogs.
                model, Cmd.ofMsg (Msg.EditLabels(Config.formatLabels (size :: model.Edited.Labels)))
        | Msg.Revert ->
            { model with
                Edited = model.Saved
                Labels = Config.formatLabels model.Saved.Labels
                Notice = None },
            Cmd.none
        | Msg.Save when not (canSave model) -> model, Cmd.none
        | Msg.Save ->
            environment.Save model.Edited

            { model with
                Saved = model.Edited
                Labels = Config.formatLabels model.Edited.Labels
                PrinterOutdated =
                    model.PrinterOutdated
                    || model.Edited.Labels <> model.Saved.Labels
                    || model.Edited.IppPort <> model.Saved.IppPort
                Work = Some Work.Saving
                Notice = None },
            Cmd.ofMsg Msg.Start
        | Msg.SetAtLogon enabled ->
            environment.SetAtLogon enabled
            { model with AtLogon = enabled }, Cmd.none
        | Msg.WindowsPrinterChecked exists ->
            { model with
                WindowsPrinter = Some exists },
            Cmd.none
        | Msg.AddWindowsPrinter when model.Work.IsSome || model.State.IsNone -> model, Cmd.none
        | Msg.AddWindowsPrinter ->
            { model with
                Work = Some Work.AddingPrinter
                Notice = None },
            run (fun () -> environment.AddWindowsPrinter model.Saved) Msg.WindowsPrinterAdded
        | Msg.WindowsPrinterAdded(Ok()) ->
            { model with
                Work = None
                WindowsPrinter = Some true
                PrinterOutdated = false
                Notice = done' "The Windows printer is up to date." },
            Cmd.none
        | Msg.WindowsPrinterAdded(Error reason) ->
            { model with
                Work = None
                Notice = failed $"Windows did not add the printer: {reason}" },
            run environment.WindowsPrinterExists Msg.WindowsPrinterChecked
        | Msg.PrintTest when model.Work.IsSome || model.State.IsNone -> model, Cmd.none
        | Msg.PrintTest ->
            let size = model.Status |> Option.bind _.LabelSize

            { model with
                Work = Some Work.PrintingTest
                Notice = None },
            run (fun () -> environment.PrintTest model.Saved size) (fun () -> Msg.TestPrinted)
        | Msg.TestPrinted -> readState environment { model with Work = None }, Cmd.none
        | Msg.CancelJob id ->
            environment.CancelJob id
            model, Cmd.none
        | Msg.OpenLogs ->
            environment.OpenLogs()
            model, Cmd.none
        | Msg.OpenPage address ->
            environment.OpenPage address
            model, Cmd.none
        | Msg.OpenNotices part ->
            environment.OpenNotices part
            model, Cmd.none
        | Msg.Show tab -> { model with Tab = tab }, Cmd.none
        | Msg.Search text ->
            { model with
                Search = text
                Tab =
                    // Status has nothing to search in.
                    if model.Tab = Tab.Status && not (String.IsNullOrWhiteSpace text) then
                        Tab.Settings
                    else
                        model.Tab },
            Cmd.none
        | Msg.ToggleLicense software ->
            let isOpen = model.Licenses |> Map.tryFind software |> Option.defaultValue false

            { model with
                Licenses = model.Licenses |> Map.add software (not isOpen) },
            Cmd.none
        | Msg.FindUpdate when not model.Saved.CheckForUpdates -> model, Cmd.none
        | Msg.FindUpdate -> model, run environment.FindUpdate Msg.UpdateFound
        // A failed check does not take back what an earlier one has found.
        | Msg.UpdateFound None -> model, Cmd.none
        | Msg.UpdateFound found -> { model with Update = found }, Cmd.none
        | Msg.RollFound(barcode, roll) ->
            match model.Roll with
            // Another roll may have been inserted in the meantime.
            | Some(wanted, _) when wanted = barcode ->
                { model with
                    Roll = Some(barcode, roll) },
                Cmd.none
            | _ -> model, Cmd.none
        | Msg.InstallUpdate ->
            match model.Update with
            | Some update when canUpdate model ->
                { model with
                    Work = Some Work.Updating
                    Notice = None },
                run (fun () -> environment.InstallUpdate update model.AtLogon) Msg.UpdateStarted
            | _ -> model, Cmd.none
        | Msg.UpdateStarted result ->
            { model with
                Work = None
                Notice =
                    match result with
                    | Ok() -> None
                    | Error reason -> failed reason },
            Cmd.none
        | Msg.Failed error ->
            { model with
                Work = None
                Refreshing = false
                Notice = failed error.Message },
            Cmd.none

    /// Asks the catalogue once for every roll that is inserted.
    let private lookUpRoll (environment: Environment) (model: Model) =
        let loaded = model.Status |> Option.bind _.Label |> Option.map _.Barcode

        match loaded, model.Roll with
        | _ when not model.Saved.LookUpRolls -> { model with Roll = None }, Cmd.none
        | None, _ -> model, Cmd.none
        | Some barcode, Some(known, _) when barcode = known -> model, Cmd.none
        | Some barcode, _ ->
            { model with
                Roll = Some(barcode, None) },
            run (fun () -> environment.FindRoll barcode) (fun roll -> Msg.RollFound(barcode, roll))

    let update environment msg model =
        let model, command = step environment msg model
        let model, lookUp = lookUpRoll environment model
        model, Cmd.batch [ command; lookUp ]
