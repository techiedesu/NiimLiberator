module NiimLiberator.Tray.Tests.ViewTests

open System
open System.Threading
open Avalonia
open Avalonia.Controls
open Avalonia.FuncUI.Hosts
open Avalonia.Headless
open Avalonia.Interactivity
open Avalonia.Threading
open Avalonia.VisualTree
open NiimLiberator
open NiimLiberator.Tray
open NUnit.Framework

type TestApp() =
    inherit Application()
    override this.Initialize() = Theme.apply this

type Entry =
    static member BuildAvaloniaApp() =
        AppBuilder
            .Configure<TestApp>()
            .UseSkia()
            .UseHeadless(AvaloniaHeadlessPlatformOptions(UseHeadlessDrawing = false))

let private session = lazy HeadlessUnitTestSession.StartNew typeof<Entry>

/// Shows the model in a window and keeps it up to date, like the application does.
let private withWindow page state (work: Window -> (unit -> Model) -> unit) =
    session.Value
        .Dispatch(
            Func<bool>(fun () ->
                let host = HostControl()
                let window = Window(Width = 460.0, Height = 640.0, Content = host)
                let mutable model = Samples.model state

                let settle () =
                    Dispatcher.UIThread.RunJobs()
                    window.UpdateLayout()

                let rec dispatch msg =
                    let next, commands = State.update (Samples.environment state) msg model

                    if next <> model then
                        model <- next
                        render ()

                    commands |> List.iter (fun command -> command dispatch)

                and render () =
                    (host :> IViewHost).Update(Some(View.view model dispatch))

                render ()
                window.Show()
                settle ()

                let tabs =
                    window.GetVisualDescendants()
                    |> Seq.pick (function
                        | :? TabControl as t -> Some t
                        | _ -> None)

                tabs.SelectedIndex <- page
                settle ()

                try
                    work window (fun () ->
                        settle ()
                        model)
                finally
                    window.Close()

                true),
            CancellationToken.None
        )
        .GetAwaiter()
        .GetResult()
    |> ignore

let private find<'T when 'T :> Control and 'T: not struct> name (window: Window) =
    window.GetVisualDescendants()
    |> Seq.pick (function
        | :? 'T as control when (control :> Control).Name = name -> Some control
        | _ -> None)

let private has name (window: Window) =
    window.GetVisualDescendants()
    |> Seq.exists (function
        | :? Control as control -> control.Name = name
        | _ -> false)

let private click (button: Button) =
    button.RaiseEvent(RoutedEventArgs Button.ClickEvent)

[<Test>]
let ``shows how many labels are left`` () =
    withWindow 0 Samples.ready (fun window _ ->
        Assert.That((find<TextBlock> "labels-left" window).Text, same "251")
        Assert.That((find<TextBlock> "headline" window).Text, same "Ready to print"))

[<Test>]
let ``names the loaded roll`` () =
    withWindow 0 Samples.ready (fun window model ->
        Assert.That((find<TextBlock> "roll-name" window).Text, same "50 × 30 mm")
        click (find<Button> "refresh" window)
        model () |> ignore
        Assert.That((find<TextBlock> "roll-name" window).Text, same "T50*30-220White"))

/// Everything the window says, from top to bottom.
let private texts (window: Window) =
    [ for visual in window.GetVisualDescendants() do
          match visual with
          | :? TextBlock as text when text.IsEffectivelyVisible && not (String.IsNullOrEmpty text.Text) -> text.Text
          | _ -> () ]

[<Test>]
let ``cards that come and go leave the others intact`` () =
    let known =
        { Samples.model Samples.ready with
            Roll =
                Some(
                    "10262260",
                    Some
                        { Name = "T50*30-220White"
                          Picture = None }
                ) }

    let update: Updates.Update =
        { Version = Version(9, 9, 9)
          Page = Uri "https://github.com/"
          Installer = None
          Changes = [ { Kind = "Added"; Text = "Shift" } ] }

    let models =
        [ known
          { known with
              Server = Server.Running Samples.waiting }
          { known with Update = Some update }
          { known with
              Update = Some update
              Server = Server.Running Samples.waiting }
          { known with Server = Server.Starting }
          { known with
              Server = Server.Failed "Port 8000 is used." }
          { known with PrinterOutdated = true }
          // The loaded roll is offered in Settings, and there is something to save.
          { known with
              Labels = "40x60"
              Edited =
                  { known.Edited with
                      Labels = [ 40, 60 ] } }
          { known with Labels = "wrong" }
          { known with
              WindowsPrinter = Some false
              Server = Server.Running Samples.waiting } ]

    session.Value
        .Dispatch(
            Func<bool>(fun () ->
                let show (steps: Model list) =
                    let host = HostControl()
                    let window = Window(Width = 620.0, Height = 1200.0, Content = host)
                    window.Show()

                    for model in steps do
                        (host :> IViewHost).Update(Some(View.view model ignore))
                        Dispatcher.UIThread.RunJobs()
                        window.UpdateLayout()

                    let tabs =
                        window.GetVisualDescendants()
                        |> Seq.pick (function
                            | :? TabControl as tabs -> Some tabs
                            | _ -> None)

                    let result =
                        [ for page in 0..1 do
                              tabs.SelectedIndex <- page
                              Dispatcher.UIThread.RunJobs()
                              window.UpdateLayout()
                              yield! texts window ]

                    window.Close()
                    result

                for before in models do
                    for after in models do
                        Assert.That(show [ before; after ], same (show [ after ]))

                true),
            CancellationToken.None
        )
        .GetAwaiter()
        .GetResult()
    |> ignore

[<Test>]
let ``says what a waiting job needs`` () =
    withWindow 0 Samples.waiting (fun window _ ->
        Assert.That((find<TextBlock> "headline" window).Text, same "Waiting. The cover is open.")
        Assert.That((find<Button> "refresh" window).IsEnabled, same false))

[<Test>]
let ``edits and saves a setting`` () =
    withWindow 1 Samples.ready (fun window model ->
        Assert.That(has "save" window, same false)
        (find<Slider> "density" window).Value <- 5.0
        (find<ComboBox> "auto-off" window).SelectedIndex <- 4
        Assert.That(model().Edited.Density, same 5)
        Assert.That(model().Edited.AutoOff, same AutoOff.Never)
        // The page is still the same one, not a rebuilt copy.
        Assert.That((find<Slider> "density" window).Value, same 5.0)
        click (find<Button> "save" window)
        Assert.That(model().Saved.Density, same 5)
        Assert.That(has "save" window, same false))

[<Test>]
let ``edits the shift`` () =
    withWindow 1 Samples.ready (fun window model ->
        (find<NumericUpDown> "shift-right" window).Value <- Nullable -1.6m
        (find<NumericUpDown> "shift-down" window).Value <- Nullable 0.5m
        Assert.That((model().Edited.ShiftRight, model().Edited.ShiftDown), same ((-1.6m, 0.5m)))
        click (find<Button> "save" window)
        Assert.That(model().Saved.ShiftRight, same -1.6m))

[<Test>]
let ``refuses sizes that do not fit the printer`` () =
    withWindow 1 Samples.ready (fun window model ->
        (find<TextBox> "labels" window).Text <- "80x50"
        model () |> ignore
        Assert.That((find<Button> "save" window).IsEnabled, same false)
        Assert.That((find<TextBlock> "message" window).Text, Does.Contain "10 to 50 mm wide"))

[<Test>]
let ``the test label is black on white and as large as the roll`` () =
    withWindow 0 Samples.ready (fun _ _ ->
        let label = TestLabel.render Config.standard (Some { Width = 50.0; Height = 30.0 })
        Assert.That((label.Width, label.Rows.Length), same ((576, 354)))
        // White at the very edge, then the frame.
        Assert.That(label.Rows[0] |> Array.forall ((=) 0uy))
        Assert.That(label.Rows[12][36], same 0xFFuy))

[<OneTimeTearDown>]
let stop () =
    if session.IsValueCreated then
        session.Value.Dispose()
