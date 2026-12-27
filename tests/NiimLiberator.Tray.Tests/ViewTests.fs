module NiimLiberator.Tray.Tests.ViewTests

open System
open System.Threading
open Avalonia
open Avalonia.Controls
open Avalonia.Controls.Primitives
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
                Shortcuts.attach window (fun () -> Some model) dispatch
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
                        [ for page in 0..2 do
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

[<Test>]
let ``shows the license of every library`` () =
    withWindow 2 Samples.ready (fun window model ->
        for part in Licenses.components do
            Assert.That((Licenses.text part).Length, Is.GreaterThan 400, part.Name)
            Assert.That((Licenses.notices part = ""), same part.Notices.IsEmpty)

        Assert.That(has "license-text" window, same false)
        let row = find<Button> "license-Serilog" window
        click row
        model () |> ignore
        Assert.That((find<SelectableTextBlock> "license-text" window).Text, Does.Contain "Apache License")
        click row
        model () |> ignore
        Assert.That((find<SelectableTextBlock> "license-text" window).IsEffectivelyVisible, same false))

[<Test>]
let ``licenses are laid out as paragraphs`` () =
    let line = String('a', 60)

    Assert.That(
        Licenses.reflow $"MIT License\n\nCopyright (c) A\nCopyright (c) B\n\n  {line}\n  end.\n\n\nLast",
        same $"MIT License\n\nCopyright (c) A\nCopyright (c) B\n\n{line} end.\n\nLast"
    )

[<Test>]
let ``every package of the build is in the list of software`` () =
    let file =
        IO.Path.Combine(TestContext.CurrentContext.TestDirectory, "NiimLiberator.Tray.deps.json")

    use json = Text.Json.JsonDocument.Parse(IO.File.ReadAllText file)

    let packages =
        [ for library in json.RootElement.GetProperty("libraries").EnumerateObject() do
              if library.Value.GetProperty("type").GetString() = "package" then
                  library.Name.Split('/')[0] ]

    let known = Licenses.components |> List.collect _.Packages

    let missing =
        packages
        |> List.filter (fun package ->
            known
            |> List.exists (fun name ->
                // "Avalonia" alone must not hide a new package of somebody else.
                package = name || (name <> "Avalonia" && package.StartsWith $"{name}."))
            |> not)

    Assert.That(packages, Is.Not.Empty)
    Assert.That(missing, Is.Empty)

let private press (window: Window) key modifiers =
    window.KeyPress(key, modifiers, Input.PhysicalKey.None, null)
    window.KeyRelease(key, modifiers, Input.PhysicalKey.None, null)

let private control = Input.RawInputModifiers.Control
let private bare = Input.RawInputModifiers.None

let private visibleNow name (window: Window) =
    window.GetVisualDescendants()
    |> Seq.exists (function
        | :? Control as control -> control.Name = name && control.IsEffectivelyVisible
        | _ -> false)

[<Test>]
let ``the search narrows Settings and About`` () =
    withWindow 0 Samples.ready (fun window model ->
        press window Input.Key.F control
        window.KeyTextInput "usb PORT"
        Assert.That(model().Tab, same Tab.Settings)
        Assert.That(visibleNow "usb-port" window)
        Assert.That(visibleNow "density" window, same false)
        Assert.That(texts window, Does.Contain("Printer").And.Not.Contain "Printing")

        // What is in About only can be reached with one click.
        press window Input.Key.F control
        window.KeyTextInput "elmish"
        model () |> ignore
        Assert.That(visibleNow "nothing" window)
        click (find<Button> "elsewhere" window)
        Assert.That(model().Tab, same Tab.About)
        Assert.That(visibleNow "license-Elmish" window)
        Assert.That(visibleNow "license-Serilog" window, same false)

        press window Input.Key.Escape bare
        Assert.That(model().Search, same "")
        Assert.That((find<TextBox> "search" window).Text, same "")
        Assert.That(visibleNow "license-Serilog" window))

[<Test>]
let ``typing anywhere starts a search`` () =
    withWindow 0 Samples.ready (fun window model ->
        for letter in [ "р"; "o"; "r"; "t" ] do
            window.KeyTextInput letter
            model () |> ignore

        Assert.That(model().Search, same "рort")
        Assert.That((find<TextBox> "search" window).IsFocused)

        // A field keeps what is typed in it.
        press window Input.Key.Escape bare
        (find<TextBox> "labels" window).Focus() |> ignore
        window.KeyTextInput "4"
        Assert.That(model().Search, same "")
        Assert.That(model().Labels, Does.Contain "4"))

[<Test>]
let ``edits survive a search`` () =
    withWindow 1 Samples.ready (fun window model ->
        (find<Slider> "density" window).Value <- 5.0
        press window Input.Key.F control
        window.KeyTextInput "nothing like this"
        model () |> ignore
        Assert.That(visibleNow "density" window, same false)
        press window Input.Key.Escape bare
        Assert.That(model().Edited.Density, same 5)
        Assert.That((find<Slider> "density" window).Value, same 5.0))

[<Test>]
let ``the keyboard opens tabs, saves, and hides`` () =
    withWindow 0 Samples.ready (fun window model ->
        let shift = control ||| Input.RawInputModifiers.Shift
        press window Input.Key.D2 control
        Assert.That(model().Tab, same Tab.Settings)
        press window Input.Key.Tab control
        press window Input.Key.Tab control
        Assert.That(model().Tab, same Tab.Status)
        press window Input.Key.Tab shift
        Assert.That(model().Tab, same Tab.About)
        press window Input.Key.D2 control
        model () |> ignore

        // Saved while the number is still being typed.
        let box = find<NumericUpDown> "shift-right" window

        let text =
            box.GetVisualDescendants()
            |> Seq.pick (function
                | :? TextBox as text -> Some text
                | _ -> None)

        text.Focus() |> ignore
        text.SelectAll()
        window.KeyTextInput "-1.6"
        press window Input.Key.S control
        Assert.That(model().Saved.ShiftRight, same -1.6m)
        press window Input.Key.W control
        Assert.That(window.IsVisible, same false))

[<Test>]
let ``a click beside a field and Escape end the typing`` () =
    withWindow 1 Samples.ready (fun window model ->
        let press' (x, y) =
            window.MouseDown(Point(x, y), Input.MouseButton.Left)
            window.MouseUp(Point(x, y), Input.MouseButton.Left)
            model () |> ignore

        let center (control: Control) =
            let point =
                control.TranslatePoint(Point(control.Bounds.Width / 2.0, control.Bounds.Height / 2.0), window)

            point.Value.X, point.Value.Y

        for name in [ "search"; "labels" ] do
            let box = find<TextBox> name window
            press' (center box)
            Assert.That(box.IsFocused, name)
            // A second click inside only moves the cursor.
            press' (center box)
            Assert.That(box.IsFocused, name)
            press' (100.0, 80.0)
            Assert.That(box.IsFocused, same false, name)

        let search = find<TextBox> "search" window
        press window Input.Key.F control
        Assert.That search.IsFocused
        press window Input.Key.Escape bare
        Assert.That(search.IsFocused, same false))

/// Lets frames pass until the condition holds.
let private animate (condition: unit -> bool) =
    let clock = Diagnostics.Stopwatch.StartNew()

    while not (condition ()) && clock.Elapsed.TotalSeconds < 5.0 do
        AvaloniaHeadlessPlatform.ForceRenderTimerTick()
        Dispatcher.UIThread.RunJobs()
        Thread.Sleep 5

    Assert.That(condition (), same true)

let private moving (work: unit -> unit) =
    Motion.settings <- { Effects = true; Scrolling = true }

    try
        work ()
    finally
        Motion.settings <- Motion.none

[<Test>]
let ``Windows decides what moves`` () =
    Assert.That(Motion.combine false true true true, same { Effects = true; Scrolling = true })
    Assert.That(Motion.combine false true true false, same { Effects = true; Scrolling = false })
    Assert.That(Motion.combine false true false true, same Motion.none)
    Assert.That(Motion.combine false false true true, same Motion.none)
    Assert.That(Motion.combine true true true true, same Motion.none)

[<Test>]
let ``a license unfolds and folds`` () =
    withWindow 2 Samples.ready (fun window model ->
        moving (fun () ->
            let row = find<Button> "license-Serilog" window
            let card = row.FindAncestorOfType<Border>()
            let closed = card.Bounds.Height
            let heights = Collections.Generic.List<float>()

            card.PropertyChanged.Add(fun change ->
                if change.Property = Visual.BoundsProperty then
                    heights.Add card.Bounds.Height)

            /// Every step goes the same way, and there are some between the ends.
            let went (order: float seq -> float seq) =
                Assert.That(heights.Count, Is.GreaterThan 3)
                Assert.That(heights, same (order heights |> Seq.toArray))
                heights.Clear()

            click row
            model () |> ignore
            animate (fun () -> card.Bounds.Height > closed + 300.0)
            went (Seq.sortBy id)
            click row
            model () |> ignore
            animate (fun () -> card.Bounds.Height = closed)
            went (Seq.sortByDescending id)
            Assert.That((find<SelectableTextBlock> "license-text" window).IsEffectivelyVisible, same false)))

let private wheel (window: Window) notches =
    window.MouseWheel(Point(200.0, 300.0), Vector(0.0, notches))
    Dispatcher.UIThread.RunJobs()

let private viewer (window: Window) =
    window.GetVisualDescendants()
    |> Seq.pick (function
        | :? ScrollViewer as viewer when viewer.Content :? SmoothScroll && viewer.IsEffectivelyVisible -> Some viewer
        | _ -> None)

[<Test>]
let ``the wheel glides and does not lose quick turns`` () =
    withWindow 2 Samples.ready (fun window _ ->
        moving (fun () ->
            let viewer = viewer window
            let offsets = Collections.Generic.List<float>()
            viewer.ScrollChanged.Add(fun _ -> offsets.Add viewer.Offset.Y)
            wheel window -1.0
            wheel window -1.0
            wheel window -1.0
            animate (fun () -> viewer.Offset.Y = 150.0)
            Assert.That(offsets.Count, Is.GreaterThan 5)
            // Somebody drags the scroll bar in the middle of the way.
            wheel window 1.0
            animate (fun () -> viewer.Offset.Y < 145.0)
            viewer.Offset <- Vector(0.0, 20.0)

            for _ in 1..20 do
                AvaloniaHeadlessPlatform.ForceRenderTimerTick()
                Dispatcher.UIThread.RunJobs()
                Thread.Sleep 5

            Assert.That(viewer.Offset.Y, same 20.0)))

let private inside<'T when 'T :> Control and 'T: not struct> name (window: Window) =
    (find<NumericUpDown> name window).GetVisualDescendants()
    |> Seq.pick (function
        | :? 'T as control -> Some(control :> Control)
        | _ -> None)

[<Test>]
let ``pressed things give way only when Windows allows it`` () =
    let size (control: Control) =
        match control.RenderTransform with
        | null -> 1.0
        | transform -> transform.Value.M11

    let check page (pick: Window -> Control) least =
        withWindow page Samples.ready (fun window model ->
            let control = pick window

            let point =
                control.TranslatePoint(Point(control.Bounds.Width / 2.0, control.Bounds.Height / 2.0), window).Value

            // Released outside, so that nothing is opened.
            let release () =
                window.MouseUp(Point(5.0, 5.0), Input.MouseButton.Left)

            window.MouseDown(point, Input.MouseButton.Left)
            model () |> ignore
            Assert.That(size control, same 1.0)
            release ()

            Theme.updateMotion window { Effects = true; Scrolling = true }
            window.MouseDown(point, Input.MouseButton.Left)
            animate (fun () -> size control < least)
            release ()
            animate (fun () -> size control = 1.0)
            Theme.updateMotion window Motion.none
            model () |> ignore)

    check 2 (fun window -> find<Button> "source" window) 0.951
    check 2 (fun window -> find<Button> "license-F#" window) 0.9851
    check 1 (fun window -> find<TextBox> "search" window) 0.971
    check 1 (fun window -> find<TextBox> "labels" window) 0.971
    check 1 (inside<TextBox> "shift-right") 0.971
    check 1 (inside<RepeatButton> "shift-right") 0.851

[<Test>]
let ``a field does not flash when the typing ends`` () =
    for theme, ground in [ Styling.ThemeVariant.Dark, 32.0; Styling.ThemeVariant.Light, 243.0 ] do
        withWindow 0 Samples.ready (fun window model ->
            window.RequestedThemeVariant <- theme
            Theme.updateMotion window { Effects = true; Scrolling = true }
            let search = find<TextBox> "search" window

            let border =
                search.GetVisualDescendants()
                |> Seq.pick (function
                    | :? Border as border when border.Name = "PART_BorderElement" -> Some border
                    | _ -> None)

            /// How light the field looks on the window.
            let light () =
                match border.Background with
                | :? Media.ISolidColorBrush as brush ->
                    let opacity = float brush.Color.A / 255.0 * brush.Opacity
                    float brush.Color.R * opacity + ground * (1.0 - opacity)
                | _ -> ground

            let settle () =
                for _ in 1..40 do
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick()
                    Dispatcher.UIThread.RunJobs()
                    Thread.Sleep 8

            let seen = Collections.Generic.List<float>()
            press window Input.Key.F control
            settle ()
            let typing = light ()

            border.PropertyChanged.Add(fun change ->
                if change.Property = Border.BackgroundProperty then
                    seen.Add(light ()))

            window.FocusManager.Focus null |> ignore
            settle ()
            let calm = light ()
            Theme.updateMotion window Motion.none
            model () |> ignore
            Assert.That(typing, Is.Not.EqualTo calm)
            Assert.That(seen, Is.Not.Empty)
            Assert.That(Seq.max seen, Is.LessThanOrEqualTo(max typing calm + 1.0))
            Assert.That(Seq.min seen, Is.GreaterThanOrEqualTo(min typing calm - 1.0)))

[<Test>]
let ``nothing moves when Windows forbids it`` () =
    for page in 0..2 do
        withWindow page Samples.ready (fun window model ->
            let moves () =
                [ for visual in window.GetVisualDescendants() do
                      if not (isNull visual.Transitions) && visual.Transitions.Count > 0 then
                          $"{visual.GetType().Name} {visual.Name}"

                      match visual with
                      | :? ToggleSwitch as toggle when not (isNull toggle.KnobTransitions) -> "knob"
                      | _ -> () ]

            Assert.That(moves (), Is.Empty)
            Theme.updateMotion window { Effects = true; Scrolling = true }
            model () |> ignore
            Assert.That(moves (), Is.Not.Empty)
            Theme.updateMotion window Motion.none
            model () |> ignore
            Assert.That(moves (), Is.Empty)

            if page = 2 then
                let viewer = viewer window
                wheel window -1.0
                Assert.That(viewer.Offset.Y, same 50.0)
                click (find<Button> "license-Serilog" window)
                model () |> ignore
                Assert.That((find<SelectableTextBlock> "license-text" window).IsEffectivelyVisible, same true))

[<OneTimeTearDown>]
let stop () =
    if session.IsValueCreated then
        session.Value.Dispose()
