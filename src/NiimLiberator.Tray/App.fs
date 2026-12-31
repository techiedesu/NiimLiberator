namespace NiimLiberator.Tray

open System
open System.IO
open System.Threading
open Avalonia
open Avalonia.Animation
open Avalonia.Controls
open Avalonia.Controls.ApplicationLifetimes
open Avalonia.Controls.Chrome
open Avalonia.Controls.Presenters
open Avalonia.Controls.Primitives
open Avalonia.Controls.Shapes
open Avalonia.FuncUI.Hosts
open Avalonia.Input
open Avalonia.Interactivity
open Avalonia.Layout
open Avalonia.Media
open Avalonia.Platform
open Avalonia.Styling
open Avalonia.Themes.Fluent
open Avalonia.Threading
open Elmish
open Microsoft.Extensions.Logging
open NiimLiberator

/// Hides instead of closing: the application lives in the tray.
type MainWindow() as this =
    inherit HostWindow()

    let mutable quitting = false

    do
        this.Title <- "NiimLiberator"
        this.Width <- 620.0
        this.Height <- 720.0
        this.MinWidth <- 500.0
        this.MinHeight <- 400.0
        this.WindowStartupLocation <- WindowStartupLocation.CenterScreen
        this.FontFamily <- FontFamily "Segoe UI Variable Text, Segoe UI"
        // The view draws its own title bar; Windows, or Avalonia on Linux, adds only the three buttons.
        this.ExtendClientAreaToDecorationsHint <- true
        this.ExtendClientAreaTitleBarHeightHint <- View.TitleBarHeight
        this.TransparencyLevelHint <- [| WindowTransparencyLevel.Mica; WindowTransparencyLevel.None |]

        // Not an override: the base constructor changes properties before `this` is ready.
        this.PropertyChanged.Add(fun change ->
            if change.Property = TopLevel.ActualTransparencyLevelProperty then
                this.Classes.Set("mica", (this.ActualTransparencyLevel = WindowTransparencyLevel.Mica)))

    member _.Quit() =
        quitting <- true
        this.Close()

    override _.OnClosing args =
        if not quitting && args.CloseReason = WindowCloseReason.WindowClosing then
            args.Cancel <- true
            this.Hide()

        base.OnClosing args

/// The look of Windows 11 Settings: Mica, neutral cards, and the accent color the user has chosen in Windows.
[<RequireQualifiedAccess>]
module Theme =
    let private brush (light: string) (dark: string) (key: string) (resources: ResourceDictionary) =
        for variant, color in [ ThemeVariant.Light, light; ThemeVariant.Dark, dark ] do
            let themed =
                match resources.ThemeDictionaries.TryGetValue variant with
                | true, (:? ResourceDictionary as themed) -> themed
                | _ ->
                    let themed = ResourceDictionary()
                    resources.ThemeDictionaries[variant] <- themed
                    themed

            themed[box key] <- SolidColorBrush(Color.Parse color)

    let private style (selector: Selector -> Selector) (setters: (AvaloniaProperty * obj) list) =
        let style = Style(selector)

        for property, value in setters do
            style.Setters.Add(Setter(property, value))

        style

    let private resource (key: string) =
        Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension key |> box

    let private text (name: string) setters =
        style (fun s -> s.OfType<TextBlock>().Class name) setters

    let private transitions (items: ITransition list) =
        let transitions = Transitions()
        transitions.AddRange items
        box transitions

    let private animated (s: Selector) =
        s.OfType<Window>().Class("animated").Descendant()

    let private still (s: Selector) =
        s.OfType<Window>().Not(fun s -> s.Class "animated").Descendant()

    let private scaled (size: string) =
        box (Transformation.TransformOperations.Parse $"scale({size})")

    /// What can be pressed gives way under the pointer and comes back. Wide things move less: their
    /// edges travel farther.
    let private pressing =
        [ (fun (s: Selector) -> s.OfType<Button>()), ":pressed", "0.95"
          (fun (s: Selector) -> s.OfType<Button>().Class "row"), ":pressed", "0.985"
          (fun (s: Selector) ->
              s.OfType<NumericUpDown>().Template().OfType<ButtonSpinner>().Template().OfType<RepeatButton>()),
          ":pressed",
          "0.85"
          (fun (s: Selector) -> s.OfType<ComboBox>()), ":pressed", "0.97"
          (fun (s: Selector) -> s.OfType<TabItem>()), ":pressed", "0.94"
          (fun (s: Selector) -> s.OfType<TextBox>()), "pressed", "0.97"
          (fun (s: Selector) -> s.OfType<NumericUpDown>().Template().OfType<TextBox>()), "pressed", "0.97" ]

    /// Avalonia does not tell when a text field is pressed.
    let private pressedFields =
        lazy
            (let press isPressed (field: TextBox) = field.Classes.Set("pressed", isPressed)
             let routes = RoutingStrategies.Tunnel ||| RoutingStrategies.Bubble

             InputElement.PointerPressedEvent.AddClassHandler<TextBox>((fun field _ -> press true field), routes, true)
             |> ignore

             InputElement.PointerReleasedEvent.AddClassHandler<TextBox>(
                 (fun field _ -> press false field),
                 routes,
                 true
             )
             |> ignore

             InputElement.PointerCaptureLostEvent.AddClassHandler<TextBox>(
                 (fun field _ -> press false field),
                 RoutingStrategies.Direct ||| RoutingStrategies.Bubble,
                 true
             )
             |> ignore)

    /// Small movements, only while Windows allows them; `Motion` has the large ones.
    let private motion () =
        [ style
              (fun s -> (animated s).OfType<Button>().Template().OfType<ContentPresenter>())
              [ Animatable.TransitionsProperty,
                transitions
                    [ BrushTransition(
                          Property = ContentPresenter.BackgroundProperty,
                          Duration = TimeSpan.FromMilliseconds 83.0
                      ) ] ]
          style
              (fun s -> (animated s).OfType<ProgressBar>())
              [ Animatable.TransitionsProperty,
                transitions
                    [ DoubleTransition(
                          Property = RangeBase.ValueProperty,
                          Duration = TimeSpan.FromMilliseconds 300.0,
                          Easing = Easings.CubicEaseOut()
                      ) ] ]
          style
              (fun s -> (animated s).OfType<Image>())
              [ Animatable.TransitionsProperty,
                transitions
                    [ DoubleTransition(Property = Visual.OpacityProperty, Duration = TimeSpan.FromMilliseconds 167.0) ] ]
          style
              (fun s -> (animated s).OfType<Path>().Class "arrow")
              [ Animatable.TransitionsProperty,
                transitions
                    [ TransformOperationsTransition(
                          Property = Visual.RenderTransformProperty,
                          Duration = TimeSpan.FromMilliseconds 167.0,
                          Easing = Easings.CubicEaseOut()
                      ) ] ]
          for target, state, size in pressing do
              style
                  (fun s -> target (animated s))
                  [ Animatable.TransitionsProperty,
                    transitions
                        [ TransformOperationsTransition(
                              Property = Visual.RenderTransformProperty,
                              Duration = TimeSpan.FromMilliseconds 120.0,
                              Easing = Easings.CubicEaseOut()
                          ) ]
                    Visual.RenderTransformProperty, scaled "1" ]

              style (fun s -> (target (animated s)).Class state) [ Visual.RenderTransformProperty, scaled size ]
          // Only the line: halfway between a dark fill and a transparent one a field would flash white.
          for field in [ typeof<TextBox>; typeof<ComboBox>; typeof<ButtonSpinner> ] do
              style
                  (fun s -> (animated s).OfType(field).Template().OfType<Border>())
                  [ Animatable.TransitionsProperty,
                    transitions
                        [ BrushTransition(
                              Property = Border.BorderBrushProperty,
                              Duration = TimeSpan.FromMilliseconds 150.0
                          ) ] ]
          // The theme moves things by itself and does not ask Windows.
          for target, state, _ in pressing do
              style (fun s -> (target (still s)).Class state) [ Visual.RenderTransformProperty, null ]
          style (fun s -> (still s).Is<Control>()) [ Animatable.TransitionsProperty, null ]
          style
              (fun s -> (still s).Is<TemplatedControl>().Template().Is<Control>())
              [ Animatable.TransitionsProperty, null ]
          style (fun s -> (still s).OfType<ToggleSwitch>()) [ ToggleSwitch.KnobTransitionsProperty, null ] ]

    /// Asks Windows again: the user may have changed the settings while the window is open.
    let updateMotion (window: Window) settings =
        Motion.settings <- settings
        window.Classes.Set("animated", settings.Effects)

    let private opening =
        lazy
            (SelectingItemsControl.SelectionChangedEvent.AddClassHandler<TabControl>(fun tabs args ->
                // The lists inside the pages send the same event.
                if Object.ReferenceEquals(args.Source, tabs) then
                    match tabs.SelectedItem with
                    | :? TabItem as tab ->
                        match tab.Content with
                        | :? Control as page -> Motion.enter tabs page
                        | _ -> ()
                    | _ -> ())
             |> ignore)

    let apply (app: Application) =
        opening.Force()
        pressedFields.Force()
        app.Styles.Add(FluentTheme())
        let resources = ResourceDictionary()
        // Names and values of the WinUI 3 resources.
        resources |> brush "#f3f3f3" "#202020" "SolidBackgroundBrush"
        resources |> brush "#b3ffffff" "#0dffffff" "CardBackgroundBrush"
        resources |> brush "#0f000000" "#19000000" "CardStrokeBrush"
        resources |> brush "#9e000000" "#c5ffffff" "SecondaryTextBrush"
        resources |> brush "#0f7b0f" "#6ccb5f" "SuccessBrush"
        resources |> brush "#9d5d00" "#fce100" "CautionBrush"
        resources |> brush "#c42b1c" "#ff99a4" "CriticalBrush"
        resources |> brush "#72000000" "#8bffffff" "NeutralBrush"

        resources |> brush "#0d000000" "#12ffffff" "BadgeBackgroundBrush"
        resources |> brush "#08000000" "#26000000" "ReadingBackgroundBrush"

        for state, light, dark in
            [ "", "#b3ffffff", "#0fffffff"
              "PointerOver", "#80f9f9f9", "#15ffffff"
              "Pressed", "#4df9f9f9", "#08ffffff"
              "Disabled", "#4df9f9f9", "#0bffffff" ] do
            resources |> brush light dark $"ButtonBackground{state}"
            resources |> brush "#1f000000" "#18ffffff" $"ButtonBorderBrush{state}"

        // Fields are only a line below the text, which gets the accent color while somebody types.
        for field in [ "TextControl"; "ComboBox" ] do
            for state, light, dark in
                [ "", "#00000000", "#00ffffff"
                  "PointerOver", "#0a000000", "#0fffffff"
                  "Disabled", "#00000000", "#00ffffff" ] do
                resources |> brush light dark $"{field}Background{state}"
                resources |> brush "#1f000000" "#24ffffff" $"{field}BorderBrush{state}"

        resources |> brush "#ffffff" "#1a1a1a" "TextControlBackgroundFocused"
        // The arrows beside a number.
        resources |> brush "#00000000" "#00ffffff" "RepeatButtonBackground"

        for key in
            [ "TextControlBorderThemeThickness"
              "TextControlBorderThemeThicknessFocused"
              "ComboBoxBorderThemeThickness" ] do
            resources[box key] <- Thickness(0.0, 0.0, 0.0, 2.0)

        resources[box "ControlCornerRadius"] <- CornerRadius 4.0
        resources[box "OverlayCornerRadius"] <- CornerRadius 8.0
        app.Resources.MergedDictionaries.Add resources

        app.Styles.AddRange
            [ style
                  (fun s -> s.OfType<Border>().Class "card")
                  [ Border.BackgroundProperty, resource "CardBackgroundBrush"
                    Border.BorderBrushProperty, resource "CardStrokeBrush"
                    Border.BorderThicknessProperty, box (Thickness 1.0)
                    Border.CornerRadiusProperty, box (CornerRadius 4.0)
                    Decorator.PaddingProperty, box (Thickness(16.0, 14.0)) ]
              style
                  (fun s -> s.OfType<Border>().Class("card").Class "folding")
                  [ Decorator.PaddingProperty, box (Thickness 0.0) ]
              style
                  (fun s -> s.OfType<Button>().Class "row")
                  [ Layoutable.HorizontalAlignmentProperty, box HorizontalAlignment.Stretch
                    ContentControl.HorizontalContentAlignmentProperty, box HorizontalAlignment.Stretch
                    TemplatedControl.BackgroundProperty, box Brushes.Transparent
                    TemplatedControl.BorderThicknessProperty, box (Thickness 0.0)
                    TemplatedControl.PaddingProperty, box (Thickness(16.0, 12.0)) ]
              style
                  (fun s -> s.OfType<Border>().Class "badge")
                  [ Border.BackgroundProperty, resource "BadgeBackgroundBrush"
                    Border.CornerRadiusProperty, box (CornerRadius 10.0)
                    Decorator.PaddingProperty, box (Thickness(9.0, 2.0, 9.0, 3.0))
                    Layoutable.VerticalAlignmentProperty, box VerticalAlignment.Center ]
              style
                  (fun s -> s.OfType<Border>().Class "logo")
                  [ Border.BackgroundProperty, resource "BadgeBackgroundBrush" ]
              style
                  (fun s -> s.OfType<Border>().Class "reading")
                  [ Border.BackgroundProperty, resource "ReadingBackgroundBrush"
                    Border.CornerRadiusProperty, box (CornerRadius 4.0) ]
              style
                  (fun s -> s.OfType<Path>().Class "arrow")
                  [ Shape.StrokeProperty, resource "SecondaryTextBrush"
                    Shape.StrokeThicknessProperty, box 1.2
                    Layoutable.VerticalAlignmentProperty, box VerticalAlignment.Center
                    Visual.RenderTransformProperty, box (Transformation.TransformOperations.Parse "rotate(0deg)") ]
              style
                  (fun s -> s.OfType<Path>().Class("arrow").Class "open")
                  [ Visual.RenderTransformProperty, box (Transformation.TransformOperations.Parse "rotate(180deg)") ]
              style
                  (fun s -> s.OfType<Border>().Class "footer")
                  [ Border.BorderBrushProperty, resource "CardStrokeBrush"
                    Border.BorderThicknessProperty, box (Thickness(0.0, 1.0, 0.0, 0.0))
                    Decorator.PaddingProperty, box (Thickness(24.0, 12.0)) ]
              // Mica shows through a transparent window; Windows 10 has none and gets a solid color.
              style
                  (fun s -> s.OfType<Window>())
                  [ TemplatedControl.BackgroundProperty, resource "SolidBackgroundBrush" ]
              style
                  (fun s -> s.OfType<Window>().Class "mica")
                  [ TemplatedControl.BackgroundProperty, box Brushes.Transparent ]
              text
                  "secondary"
                  [ TextBlock.ForegroundProperty, resource "SecondaryTextBrush"
                    TextBlock.FontSizeProperty, box 12.0 ]
              text "critical" [ TextBlock.ForegroundProperty, resource "CriticalBrush" ]
              text "caution" [ TextBlock.ForegroundProperty, resource "CautionBrush" ]
              text
                  "group"
                  [ TextBlock.FontWeightProperty, box FontWeight.SemiBold
                    Layoutable.MarginProperty, box (Thickness(2.0, 14.0, 0.0, 4.0)) ]
              text
                  "number"
                  [ TextBlock.FontSizeProperty, box 40.0
                    TextBlock.FontWeightProperty, box FontWeight.SemiBold ]
              for name, key in
                  [ "good", "SuccessBrush"
                    "busy", "SystemControlHighlightAccentBrush"
                    "attention", "CautionBrush"
                    "off", "NeutralBrush" ] do
                  style (fun s -> s.OfType<Ellipse>().Class name) [ Shape.FillProperty, resource key ]
              style
                  (fun s -> s.OfType<TabItem>())
                  [ TabItem.FontSizeProperty, box 14.0; Layoutable.MinHeightProperty, box 36.0 ]
              // The view draws the title with an icon; the theme binds the visibility of its own one. Windows programs have no full-screen button.
              style (fun s -> s.OfType<Panel>().Name "PART_TitleTextPanel") [ Visual.OpacityProperty, box 0.0 ]
              style (fun s -> s.OfType<Button>().Name "PART_FullScreenButton") [ Visual.IsVisibleProperty, box false ]
              // On Linux the window cannot draw outside itself: a shadow would only push the buttons down. The
              // frame lies under the content, and the window is resized by it.
              style
                  (fun s -> s.OfType<WindowDrawnDecorations>())
                  [ WindowDrawnDecorations.DefaultShadowThicknessProperty, box (Thickness 0.0)
                    WindowDrawnDecorations.DefaultFrameThicknessProperty, box (Thickness 4.0) ]
              for field in [ typeof<TextBox>; typeof<NumericUpDown>; typeof<ComboBox> ] do
                  style
                      (fun s -> s.OfType field)
                      [ TemplatedControl.CornerRadiusProperty, box (CornerRadius 0.0)
                        TemplatedControl.BorderThicknessProperty, box (Thickness(0.0, 0.0, 0.0, 2.0)) ]
              // WinUI buttons are 32 high and wider than those of Avalonia.
              style
                  (fun s -> s.OfType<Button>())
                  [ Button.PaddingProperty, box (Thickness(12.0, 5.0, 12.0, 6.0))
                    Button.BorderThicknessProperty, box (Thickness 1.0) ]
              for style in motion () do
                  style ]

/// The print server of this process; replaced when the settings change.
type ServerHost(configureLogging: ILoggingBuilder -> unit) =
    let mutable running: IppServer option = None

    let stop () =
        task {
            match running with
            | Some server ->
                running <- None
                do! (server :> IAsyncDisposable).DisposeAsync()
            | None -> ()
        }

    member _.Running = running

    member _.Start(config: Config) =
        task {
            do! stop ()

            try
                let! server =
                    IppServer.Start(config, UsbPort.connect config.UsbPort, configureLogging)

                running <- Some server
                return Ok()
            with :? IOException as error ->
                return Error error.Message
        }

    interface IAsyncDisposable with
        member _.DisposeAsync() = stop () |> Threading.Tasks.ValueTask

type App
    (
        server: ServerHost,
        updater: Updates.Updater,
        catalogue: Rolls.Catalogue,
        instance: Installation.SingleInstance,
        background: bool,
        log: ILogger
    ) =
    inherit Application()

    let icon name =
        WindowIcon(AssetLoader.Open(Uri $"avares://NiimLiberator.Tray/Assets/{name}.ico"))

    let environment =
        { Start = server.Start
          ReadState = fun () -> server.Running |> Option.map _.State
          Refresh =
            fun () ->
                task {
                    match server.Running with
                    | Some running -> do! running.Refresh CancellationToken.None
                    | None -> ()
                }
          Save = Config.save Config.file
          SetAtLogon = Installation.setStartsAtLogon
          SystemPrinterExists = Installation.systemPrinterExists
          AddSystemPrinter = Installation.addSystemPrinter
          PrintTest =
            fun config size ->
                task {
                    match server.Running with
                    | Some running -> do! running.Print(TestLabel.render config size)
                    | None -> ()
                }
          CancelJob = fun id -> server.Running |> Option.iter (fun running -> running.Cancel id |> ignore)
          OpenLogs = Installation.openLogs
          OpenPage = Installation.openPage
          OpenNotices = fun part -> Installation.openText $"{part.Name} notices" (Licenses.notices part)
          FindUpdate = updater.Find
          FindRoll = catalogue.Find
          InstallUpdate = fun update atLogon -> updater.Install(update, atLogon) }

    override this.Initialize() = Theme.apply this

    override this.OnFrameworkInitializationCompleted() =
        match this.ApplicationLifetime with
        | :? IClassicDesktopStyleApplicationLifetime as desktop ->
            desktop.ShutdownMode <- ShutdownMode.OnExplicitShutdown
            let online, offline = icon "niimliberator", icon "offline"
            let window = MainWindow(Icon = online)
            let mutable send: Msg -> unit = ignore

            let show () =
                Theme.updateMotion window (Motion.read ())
                window.Show()

                if window.WindowState = WindowState.Minimized then
                    window.WindowState <- WindowState.Normal

                window.Activate()
                send Msg.Refresh

            let status = NativeMenuItem(IsEnabled = false)
            let menu = NativeMenu()
            menu.Add status
            menu.Add(NativeMenuItemSeparator())

            let item (header: string) (action: unit -> unit) =
                let item = NativeMenuItem header
                item.Click.Add(fun _ -> action ())
                menu.Add item

            item "Open" show
            let newVersion = NativeMenuItem(IsVisible = false)
            newVersion.Click.Add(fun _ -> show ())
            menu.Add newVersion
            item "Open logs" Installation.openLogs
            menu.Add(NativeMenuItemSeparator())

            item "Quit (stops printing)" (fun () ->
                window.Quit()
                desktop.Shutdown())

            let tray = new TrayIcon(Icon = offline, Menu = menu, IsVisible = true)
            tray.Clicked.Add(fun _ -> show ())
            let icons = TrayIcons()
            icons.Add tray
            TrayIcon.SetIcons(this, icons)

            let host = window :> IViewHost
            let mutable shown: Model option = None

            Shortcuts.attach window (fun () -> shown) (fun msg -> send msg)

            let render model dispatch =
                send <- dispatch

                // The clock alone matters only to a window somebody sees.
                if shown <> Some model then
                    shown <- Some model
                    let mood, text = View.headline model
                    let tooltip = View.tooltip model

                    if tray.ToolTipText <> tooltip then
                        tray.ToolTipText <- tooltip
                        status.Header <- text
                        tray.Icon <- if mood = View.Mood.Off then offline else online

                    match model.Update with
                    | Some update when not newVersion.IsVisible ->
                        newVersion.Header <- $"Update to {update.Version}…"
                        newVersion.IsVisible <- true
                    | _ -> ()

                    host.Update(Some(View.view model dispatch))

            Program.mkProgram
                (fun () ->
                    State.init environment (Config.load Config.file) (Installation.startsAtLogon ()) DateTimeOffset.Now)
                (State.update environment)
                (fun _ _ -> ())
            |> Program.withSetState render
            |> Program.withErrorHandler (fun (reason, error) ->
                log.LogError(error, "The window failed: {Reason}", reason))
            |> Program.run

            // Reads what is already known; the printer itself is asked once a minute, while the window is open.
            let timer = DispatcherTimer(Interval = TimeSpan.FromSeconds 1.0)
            let mutable ticks = 0

            timer.Tick.Add(fun _ ->
                ticks <- ticks + 1
                send (Msg.Tick DateTimeOffset.Now)

                if window.IsVisible then
                    let settings = Motion.read ()

                    if settings <> Motion.settings then
                        Theme.updateMotion window settings

                if window.IsVisible && ticks % 60 = 0 then
                    send Msg.Refresh

                // Not at once: right after the logon there may be no connection yet.
                if ticks % (6 * 60 * 60) = 15 then
                    send Msg.FindUpdate)

            timer.Start()
            instance.OnShow(fun () -> Dispatcher.UIThread.Post show)

            if not background then
                show ()
        | _ -> ()

        base.OnFrameworkInitializationCompleted()
