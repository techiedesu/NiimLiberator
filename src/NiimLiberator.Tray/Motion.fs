namespace NiimLiberator.Tray

open System
open System.Diagnostics
open System.Runtime.InteropServices
open Avalonia
open Avalonia.Controls
open Avalonia.Input
open Avalonia.Media
open Avalonia.VisualTree

/// What the user lets move. All of it is set in the system, not here.
type MotionSettings =
    {
        /// On Windows: Animation effects in Settings, Accessibility, Visual effects.
        Effects: bool
        Scrolling: bool
    }

[<RequireQualifiedAccess>]
module Motion =
    module private Native =
        [<DllImport("user32.dll")>]
        extern bool SystemParametersInfoW(uint32 action, uint32 parameter, int& value, uint32 flags)

        [<DllImport("user32.dll")>]
        extern int GetSystemMetrics(int index)

    let none = { Effects = false; Scrolling = false }

    let combine remote effects clientArea smoothScrolling =
        let effects = effects && clientArea && not remote

        { Effects = effects
          Scrolling = effects && smoothScrolling }

    let private readWindows () =
        let isOn action =
            let mutable value = 0
            Native.SystemParametersInfoW(action, 0u, &value, 0u) && value <> 0

        combine
            (Native.GetSystemMetrics 0x1000 <> 0) // SM_REMOTESESSION
            (isOn 0x103Eu) // SPI_GETUIEFFECTS
            (isOn 0x1042u) // SPI_GETCLIENTAREAANIMATION
            (isOn 0x1006u) // SPI_GETLISTBOXSMOOTHSCROLLING

    /// GNOME keeps the setting here, and Plasma copies its own to the same place. It takes a new process to
    /// ask, so the answer is kept until the program starts again. No answer means that nobody has objected.
    let private linux =
        lazy
            (try
                let start =
                    ProcessStartInfo(
                        "gsettings",
                        [ "get"; "org.gnome.desktop.interface"; "enable-animations" ],
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    )

                use running = Process.Start start
                let allowed = running.StandardOutput.ReadToEnd().Trim() <> "false"

                { Effects = allowed
                  Scrolling = allowed }
             with :? ComponentModel.Win32Exception ->
                 { Effects = true; Scrolling = true })

    /// What the system says; Windows is asked every time.
    let read () =
        if OperatingSystem.IsWindows() then
            readWindows ()
        else
            linux.Value

    /// Nothing moves until the application has asked the system.
    let mutable settings = none

    /// Time since the previous frame. A slow frame, such as the first layout of a long text, counts as
    /// a short one: otherwise the movement would be over before anybody sees it.
    let stepper () =
        let mutable last = ValueNone

        fun (now: TimeSpan) ->
            // The first frame must already move something: Avalonia asks for the next one only when it has drawn.
            let passed =
                now - (last |> ValueOption.defaultValue (now - TimeSpan.FromMilliseconds 16.0))

            last <- ValueSome now
            min passed (TimeSpan.FromMilliseconds 34.0)

    /// Calls `apply` with 0 now and with 1 at the end; only with 1 when nothing may move.
    let play (anchor: Visual) (duration: TimeSpan) (apply: float -> unit) =
        match TopLevel.GetTopLevel anchor with
        | null -> apply 1.0
        | top when not settings.Effects || not top.IsVisible -> apply 1.0
        | top ->
            let step = stepper ()
            let mutable elapsed = TimeSpan.Zero

            let rec frame (now: TimeSpan) =
                elapsed <- elapsed + step now
                let passed = elapsed / duration

                if passed >= 1.0 || not settings.Effects then
                    apply 1.0
                else
                    apply (1.0 - Math.Pow(1.0 - passed, 3.0))
                    top.RequestAnimationFrame frame

            apply 0.0
            top.RequestAnimationFrame frame

    /// A page that has just been opened fades in and rises a little, as in Windows Settings.
    let enter (anchor: Visual) (page: Control) =
        play anchor (TimeSpan.FromMilliseconds 200.0) (fun progress ->
            if progress < 1.0 then
                page.Opacity <- progress
                page.RenderTransform <- TranslateTransform(0.0, 16.0 * (1.0 - progress))
            else
                page.ClearValue Visual.OpacityProperty
                page.ClearValue Visual.RenderTransformProperty)

/// Unfolds and folds its child. A closed one takes no space and cannot get the focus.
type Reveal() as this =
    inherit Decorator()

    static let isOpenProperty = AvaloniaProperty.Register<Reveal, bool>("IsOpen", true)

    let mutable start = 0.0
    let mutable progress = 1.0
    let mutable run = 0

    do this.ClipToBounds <- true

    static member IsOpenProperty = isOpenProperty

    member this.IsOpen
        with get () = this.GetValue isOpenProperty
        and set (value: bool) = this.SetValue(isOpenProperty, value) |> ignore

    override this.OnPropertyChanged change =
        base.OnPropertyChanged change

        if change.Property = isOpenProperty then
            start <- if this.IsVisible then this.Bounds.Height else 0.0
            this.IsVisible <- true
            run <- run + 1
            let current = run

            Motion.play this (TimeSpan.FromMilliseconds 200.0) (fun value ->
                // Opened and closed again before the end: the later run wins.
                if current = run then
                    progress <- value
                    this.InvalidateMeasure()

                    if value >= 1.0 then
                        this.IsVisible <- this.IsOpen)

    override this.MeasureOverride available =
        match this.Child with
        | null -> Size()
        | child ->
            child.Measure available
            let target = if this.IsOpen then child.DesiredSize.Height else 0.0
            Size(child.DesiredSize.Width, start + (target - start) * progress)

    override this.ArrangeOverride size =
        match this.Child with
        | null -> ()
        | child -> child.Arrange(Rect(0.0, 0.0, size.Width, child.DesiredSize.Height))

        size

/// The content of a `ScrollViewer`: the mouse wheel glides over it instead of jumping.
type SmoothScroll() as this =
    inherit Border()

    let mutable target = 0.0
    let mutable reached = 0.0
    let mutable running = false

    // Without a background the wheel would not be noticed between the cards.
    do this.Background <- Brushes.Transparent

    /// As far as Avalonia scrolls for a notch of the wheel.
    [<Literal>]
    let Notch = 50.0

    let glide (viewer: ScrollViewer) (top: TopLevel) =
        let step = Motion.stepper ()
        reached <- viewer.Offset.Y
        running <- true

        let rec frame (now: TimeSpan) =
            let passed = step now

            // Somebody has dragged the scroll bar, or the page has become shorter.
            if running && abs (viewer.Offset.Y - reached) > 1.0 then
                running <- false

            if running then
                let left = target - reached

                reached <-
                    if abs left < 0.5 || not Motion.settings.Scrolling then
                        target
                    else
                        target - left * Math.Exp(-passed.TotalMilliseconds / 60.0)

                viewer.Offset <- viewer.Offset.WithY reached

                if reached = target then
                    running <- false
                else
                    top.RequestAnimationFrame frame

        top.RequestAnimationFrame frame

    override this.OnPointerWheelChanged args =
        base.OnPointerWheelChanged args

        if not args.Handled && args.KeyModifiers = KeyModifiers.None then
            match this.FindAncestorOfType<ScrollViewer>(), TopLevel.GetTopLevel this with
            | null, _
            | _, null -> ()
            // A touchpad sends small steps, which are smooth already.
            | _ when not Motion.settings.Scrolling || args.Delta.X <> 0.0 || abs args.Delta.Y < 1.0 -> running <- false
            | viewer, top ->
                let from = if running then target else viewer.Offset.Y
                let furthest = max 0.0 (viewer.Extent.Height - viewer.Viewport.Height)
                let next = Math.Clamp(from - args.Delta.Y * Notch, 0.0, furthest)

                // At the end the wheel belongs to the scroll viewer around this one.
                if next <> from then
                    args.Handled <- true
                    target <- next

                    if not running then
                        glide viewer top
