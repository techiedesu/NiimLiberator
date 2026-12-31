module NiimLiberator.Tray.View

open System
open System.IO.Ports
open Avalonia
open Avalonia.Controls
open Avalonia.Controls.Primitives
open Avalonia.Controls.Shapes
open Avalonia.FuncUI
open Avalonia.FuncUI.Builder
open Avalonia.FuncUI.DSL
open Avalonia.FuncUI.Types
open Avalonia.Layout
open Avalonia.Media
open Avalonia.Platform
open NiimLiberator

/// The strip with the icon and the name, as high as the caption buttons beside it.
[<Literal>]
let TitleBarHeight = 32.0

/// Below this the number of labels is highlighted.
[<Literal>]
let private FewLabels = 15

[<RequireQualifiedAccess>]
type Mood =
    | Good
    | Busy
    | Attention
    | Off

let private moodClass mood =
    match mood with
    | Mood.Good -> "good"
    | Mood.Busy -> "busy"
    | Mood.Attention -> "attention"
    | Mood.Off -> "off"

/// One line about what is going on.
let headline (model: Model) =
    match model.Server with
    | Server.Starting -> Mood.Off, "Starting…"
    | Server.Failed reason -> Mood.Attention, reason
    | Server.Running { Printer = printer; Jobs = jobs } ->
        match jobs |> List.tryPick _.Waiting, jobs, printer with
        | Some problem, _, _ -> Mood.Attention, $"Waiting. {problem.Message}"
        | None, job :: _, _ when job.Total > 1 ->
            Mood.Busy, $"Printing {min job.Total (job.Printed + 1)} of {job.Total}"
        | None, _ :: _, _ -> Mood.Busy, "Printing"
        | None, [], { Problem = Some problem } ->
            let mood =
                match problem.Trouble with
                | PrinterTrouble.Silent
                | PrinterTrouble.Unplugged -> Mood.Off
                | _ -> Mood.Attention

            mood, problem.Message
        | None, [], { Status = Some { CoverOpen = true } } -> Mood.Attention, "The cover is open"
        | None, [], { Status = Some { LabelsInserted = false } } -> Mood.Attention, "No labels inserted"
        | None, [], { Status = Some _ } -> Mood.Good, "Ready to print"
        | None, [], { Status = None } -> Mood.Off, "Looking for the printer…"

let private left (label: LoadedLabel) = max 0 (label.Total - label.Used)

/// Shown when the pointer rests on the tray icon.
let tooltip (model: Model) =
    let _, text = headline model

    let label =
        model.Status
        |> Option.bind _.Label
        |> Option.map (fun label -> $"\n{left label} of {label.Total} labels left")
        |> Option.defaultValue ""

    $"Niimbot B21 Pro\n{text}{label}"

let private ago (now: DateTimeOffset) (at: DateTimeOffset) =
    match now - at with
    | passed when passed.TotalMinutes < 1.0 -> "just now"
    | passed when passed.TotalHours < 1.0 -> $"{int passed.TotalMinutes} min ago"
    | _ when at.LocalDateTime.Date = now.LocalDateTime.Date -> at.LocalDateTime.ToString "'today at' HH:mm"
    | _ -> at.LocalDateTime.ToString "yyyy-MM-dd HH:mm"

let private autoOffText value =
    match value with
    | 1 -> "after 15 minutes"
    | 2 -> "after 30 minutes"
    | 3 -> "after about an hour"
    | _ -> "longest the printer allows"

/// FuncUI turns an old control into the new one at its place, but the name of a control that has been
/// shown is final. What can come, go, or move therefore needs a key: another key means a new control.
let private keyed (key: string) (view: IView<'T>) : IView = View.withKey key view

/// Always there, so that what it holds can unfold when it comes and fold when it goes.
let private reveal (key: string) (isOpen: bool) (child: IView) : IView =
    ViewBuilder.Create<Reveal>
        [ AttrBuilder<Reveal>.CreateProperty<bool>(Reveal.IsOpenProperty, isOpen, ValueNone)
          Decorator.child child ]
    |> keyed key

let private optional (key: string) (children: IView list) : IView =
    StackPanel.create [ StackPanel.spacing 4.0; StackPanel.children children ]
    |> reveal key (not children.IsEmpty)

let private scrolled (attributes: IAttr<ScrollViewer> list) (content: IView) : IView =
    ScrollViewer.create
        [ yield! attributes
          ScrollViewer.content (ViewBuilder.Create<SmoothScroll> [ Decorator.child content ]) ]

let private card (key: string) (children: IView list) : IView =
    Border.create
        [ Border.classes [ "card" ]
          Border.child (StackPanel.create [ StackPanel.spacing 12.0; StackPanel.children children ]) ]
    |> keyed key

let private group (title: string) : IView =
    TextBlock.create [ TextBlock.classes [ "group" ]; TextBlock.text title ]
    |> keyed $"group {title}"

let private secondary (text: string) : IView =
    TextBlock.create
        [ TextBlock.classes [ "secondary" ]
          TextBlock.text text
          TextBlock.textWrapping TextWrapping.Wrap ]

/// A card of Windows Settings: what it is on the left, the control on the right.
let private setting (title: string) (description: string) (control: IView) : IView =
    Border.create
        [ Border.classes [ "card" ]
          Border.minHeight 68.0
          Border.child (
              Grid.create
                  [ Grid.columnDefinitions "*,Auto"
                    Grid.children
                        [ StackPanel.create
                              [ StackPanel.verticalAlignment VerticalAlignment.Center
                                StackPanel.margin (0.0, 0.0, 24.0, 0.0)
                                StackPanel.spacing 2.0
                                StackPanel.children
                                    [ TextBlock.create
                                          [ TextBlock.text title; TextBlock.textWrapping TextWrapping.Wrap ]
                                      secondary description ] ]
                          Border.create
                              [ Grid.column 1
                                Border.verticalAlignment VerticalAlignment.Center
                                Border.child control ] ] ]
          ) ]
    |> keyed title

let private button (name: string) (text: string) enabled (click: unit -> unit) : IView =
    Button.create
        [ Button.name name
          Button.content text
          Button.isEnabled enabled
          // The handler may close over the current model.
          Button.onClick ((fun _ -> click ()), SubPatchOptions.Always) ]
    |> keyed name

let private accentButton (name: string) (text: string) enabled (click: unit -> unit) : IView =
    Button.create
        [ Button.name name
          Button.classes [ "accent" ]
          Button.content text
          Button.isEnabled enabled
          Button.onClick ((fun _ -> click ()), SubPatchOptions.Always) ]
    |> keyed name

let private row (children: IView list) : IView =
    WrapPanel.create
        [ WrapPanel.itemSpacing 8.0
          WrapPanel.lineSpacing 8.0
          WrapPanel.children children ]

let private fact (name: string) (value: string) : IView =
    Grid.create
        [ Grid.columnDefinitions "160,*"
          Grid.children
              [ TextBlock.create [ TextBlock.text name ]
                SelectableTextBlock.create
                    [ Grid.column 1
                      SelectableTextBlock.classes [ "value" ]
                      SelectableTextBlock.text value
                      SelectableTextBlock.textWrapping TextWrapping.Wrap ] ] ]

let private headlineView model : IView =
    let mood, text = headline model

    StackPanel.create
        [ StackPanel.orientation Orientation.Horizontal
          StackPanel.spacing 8.0
          StackPanel.children
              [ Ellipse.create
                    [ Ellipse.width 10.0
                      Ellipse.height 10.0
                      Ellipse.classes [ moodClass mood ]
                      Ellipse.verticalAlignment VerticalAlignment.Center ]
                TextBlock.create
                    [ TextBlock.name "headline"
                      TextBlock.text text
                      TextBlock.fontWeight FontWeight.SemiBold
                      TextBlock.textWrapping TextWrapping.Wrap ] ] ]

let private roll (status: PrinterStatus) : IView list =
    match status.Label with
    | None -> [ secondary "The roll has no RFID tag, so the number of labels left is unknown." ]
    | Some label ->
        let count = left label

        [ StackPanel.create
              [ StackPanel.orientation Orientation.Horizontal
                StackPanel.spacing 10.0
                StackPanel.children
                    [ TextBlock.create
                          [ TextBlock.name "labels-left"
                            TextBlock.classes
                                [ "number"
                                  if count <= FewLabels then
                                      "caution" ]
                            TextBlock.text (string count) ]
                      TextBlock.create
                          [ TextBlock.classes [ "secondary" ]
                            TextBlock.verticalAlignment VerticalAlignment.Bottom
                            TextBlock.margin (0.0, 0.0, 0.0, 7.0)
                            TextBlock.text $"of {label.Total} labels left" ] ] ]
          ProgressBar.create
              [ ProgressBar.minimum 0.0
                ProgressBar.maximum (float (max 1 label.Total))
                ProgressBar.value (float count) ] ]

let private sizeText (size: LabelSize) =
    $"""{size.Width.ToString "0.#"} × {size.Height.ToString "0.#"} mm"""

let private printerPhoto =
    lazy (new Avalonia.Media.Imaging.Bitmap(AssetLoader.Open(Uri "avares://NiimLiberator.Tray/Assets/b21-pro.png")))

/// Pictures of labels by file. A damaged one is just not shown.
let private labelPicture =
    let pictures =
        Collections.Generic.Dictionary<string, Avalonia.Media.Imaging.Bitmap option>()

    fun (file: string) ->
        match pictures.TryGetValue file with
        | true, picture -> picture
        | _ ->
            let picture =
                try
                    use stream = IO.File.OpenRead file
                    Some(Avalonia.Media.Imaging.Bitmap.DecodeToWidth(stream, 240))
                with _ ->
                    None

            pictures[file] <- picture
            picture

/// The loaded roll: a label as it looks before printing, and its name.
let private rollCard (model: Model) (status: PrinterStatus) : IView list =
    match status.Label, status.LabelSize with
    | Some label, Some size ->
        let known =
            match model.Roll with
            | Some(barcode, roll) when barcode = label.Barcode -> roll
            | _ -> None

        let scale = min (96.0 / size.Width) (72.0 / size.Height)

        [ group "Loaded roll"
          keyed "roll"
          <| Border.create
              [ Border.name "roll"
                Border.classes [ "card" ]
                Border.child (
                    Grid.create
                        [ Grid.columnDefinitions "Auto,*"
                          Grid.children
                              [ // Paper is white in the dark theme too.
                                Border.create
                                    [ Border.width (size.Width * scale)
                                      Border.height (size.Height * scale)
                                      Border.margin (0.0, 0.0, 16.0, 0.0)
                                      Border.cornerRadius 5.0
                                      Border.clipToBounds true
                                      Border.background "#ffffff"
                                      Border.borderBrush "#40808080"
                                      Border.borderThickness 1.0
                                      Border.child (
                                          Image.create
                                              [ Image.stretch Stretch.Fill
                                                match known |> Option.bind _.Picture |> Option.bind labelPicture with
                                                | Some picture -> Image.source picture
                                                | None -> Image.isVisible false ]
                                      ) ]
                                StackPanel.create
                                    [ Grid.column 1
                                      StackPanel.verticalAlignment VerticalAlignment.Center
                                      StackPanel.spacing 2.0
                                      StackPanel.children
                                          [ TextBlock.create
                                                [ TextBlock.name "roll-name"
                                                  TextBlock.fontWeight FontWeight.SemiBold
                                                  TextBlock.textWrapping TextWrapping.Wrap
                                                  TextBlock.text (
                                                      known |> Option.map _.Name |> Option.defaultValue (sizeText size)
                                                  ) ]
                                            if known.IsSome then
                                                secondary (sizeText size)
                                            secondary $"Barcode {label.Barcode}"
                                            secondary $"Roll {label.Serial}" ] ] ] ]
                ) ] ]
    | _ -> []

let private facts (model: Model) (printer: PrinterSnapshot) (status: PrinterStatus) : IView list =
    [ fact "Battery" $"{min 100 (status.Battery * 25)}%%"
      match status.LabelSize with
      | Some size -> fact "Label size" (sizeText size)
      | None -> ()
      fact
          "Switches off"
          (if model.Saved.AutoOff = AutoOff.Never then
               "never"
           else
               autoOffText status.AutoOff)
      fact "Serial number" status.Serial
      fact "Firmware" status.Firmware
      match printer.ReadAt with
      | Some at -> fact "Last checked" (ago model.Now at)
      | None -> () ]

let private jobs (model: Model) dispatch : IView list =
    [ if not model.Jobs.IsEmpty then
          group "Print jobs"

          card
              "jobs"
              [ for job in model.Jobs do
                    DockPanel.create
                        [ DockPanel.lastChildFill true
                          DockPanel.children
                              [ View.withKey
                                    $"cancel-{job.Id}"
                                    (Button.create
                                        [ Button.dock Dock.Right
                                          Button.content "Cancel"
                                          Button.onClick (
                                              (fun _ -> dispatch (Msg.CancelJob job.Id)),
                                              SubPatchOptions.OnChangeOf job.Id
                                          ) ])
                                TextBlock.create
                                    [ TextBlock.text $"{job.Name} · {job.Printed} of {job.Total}"
                                      TextBlock.verticalAlignment VerticalAlignment.Center
                                      TextBlock.textTrimming TextTrimming.CharacterEllipsis ] ] ] ] ]

let private updateCard (model: Model) dispatch : IView list =
    match model.Update with
    | None -> []
    | Some update ->
        [ setting
              $"NiimLiberator {update.Version} is available"
              (if model.Jobs.IsEmpty then
                   $"You have {Updates.current}. Settings stay as they are."
               else
                   "You can update when printing is finished.")
              (accentButton "update" "Update" (State.canUpdate model) (fun () -> dispatch Msg.InstallUpdate))
          if not update.Changes.IsEmpty then
              keyed "changes"
              <| Border.create
                  [ Border.name "changes"
                    Border.classes [ "card" ]
                    Border.child (
                        StackPanel.create
                            [ StackPanel.spacing 4.0
                              StackPanel.children
                                  [ for kind, changes in update.Changes |> List.groupBy _.Kind do
                                        TextBlock.create
                                            [ TextBlock.text kind; TextBlock.fontWeight FontWeight.SemiBold ]

                                        for change in changes do
                                            TextBlock.create
                                                [ TextBlock.text $"•  {change.Text}"
                                                  TextBlock.textWrapping TextWrapping.Wrap ] ] ]
                    ) ] ]

let private statusPage (model: Model) dispatch : IView list =
    [ optional "update" (updateCard model dispatch)
      card
          "printer"
          [ Grid.create
                [ Grid.columnDefinitions "Auto,*"
                  Grid.children
                      [ Image.create
                            [ Image.source (printerPhoto.Force())
                              Image.width 104.0
                              Image.height 104.0
                              Image.margin (0.0, 0.0, 20.0, 0.0)
                              Image.verticalAlignment VerticalAlignment.Center
                              Image.opacity (if fst (headline model) = Mood.Off then 0.4 else 1.0) ]
                        StackPanel.create
                            [ Grid.column 1
                              StackPanel.verticalAlignment VerticalAlignment.Center
                              StackPanel.spacing 12.0
                              StackPanel.children
                                  [ headlineView model
                                    match model.State |> Option.map _.Printer with
                                    | Some { Status = Some status } -> yield! roll status
                                    | _ -> () ] ] ] ]
            row
                [ match model.Server with
                  | Server.Failed _ -> accentButton "start" "Try again" model.Work.IsNone (fun () -> dispatch Msg.Start)
                  | Server.Starting
                  | Server.Running _ ->
                      button
                          "refresh"
                          (if model.Refreshing then "Checking…" else "Refresh")
                          (model.State.IsSome && not model.Refreshing && model.Jobs.IsEmpty)
                          (fun () -> dispatch Msg.Refresh)

                      button "print-test" "Print a test label" (model.State.IsSome && model.Work.IsNone) (fun () ->
                          dispatch Msg.PrintTest) ] ]
      optional "jobs" (jobs model dispatch)
      optional
          "about-printer"
          [ match model.State |> Option.map _.Printer with
            | Some({ Status = Some status } as printer) ->
                yield! rollCard model status
                group "About the printer"
                card "facts" (facts model printer status)
            | _ -> () ]
      optional
          "system-printer"
          [ match model.SystemPrinter, model.PrinterOutdated with
            | Some false, _ ->
                card
                    "no-printer"
                    [ secondary
                          "The system does not have the Niimbot B21 Pro printer, so other programs cannot print to it."
                      row
                          [ accentButton "add-printer" "Add the printer" model.Work.IsNone (fun () ->
                                dispatch Msg.AddSystemPrinter) ] ]
            | _, true ->
                card
                    "old-printer"
                    [ secondary
                          "The system still remembers the old settings. Update the printer; this may need administrator rights."
                      row
                          [ accentButton "add-printer" "Update the system printer" model.Work.IsNone (fun () ->
                                dispatch Msg.AddSystemPrinter) ] ]
            | _ -> () ] ]

let private slider (name: string) lowest highest (value: int) (change: int -> unit) : IView =
    StackPanel.create
        [ StackPanel.orientation Orientation.Horizontal
          StackPanel.spacing 8.0
          StackPanel.children
              [ TextBlock.create
                    [ TextBlock.width 28.0
                      TextBlock.textAlignment TextAlignment.Right
                      TextBlock.verticalAlignment VerticalAlignment.Center
                      TextBlock.text (string value) ]
                Slider.create
                    [ Slider.name name
                      Slider.width 180.0
                      Slider.minimum (float lowest)
                      Slider.maximum (float highest)
                      Slider.tickFrequency 1.0
                      Slider.isSnapToTickEnabled true
                      Slider.value (float value)
                      Slider.onValueChanged (fun value -> change (int (round value))) ] ] ]

let private shift (name: string) (value: decimal) (change: decimal -> unit) : IView =
    NumericUpDown.create
        [ NumericUpDown.name name
          NumericUpDown.width 216.0
          NumericUpDown.minimum -Config.MaxShift
          NumericUpDown.maximum Config.MaxShift
          NumericUpDown.increment 0.1m
          NumericUpDown.formatString "0.0"
          NumericUpDown.value value
          NumericUpDown.onValueChanged (fun value ->
              if value.HasValue then
                  change value.Value) ]

let private choice (name: string) (options: ('T * string) list) (value: 'T) (change: 'T -> unit) : IView =
    let index =
        options
        |> List.tryFindIndex (fun (key, _) -> key = value)
        |> Option.defaultValue -1

    ComboBox.create
        [ ComboBox.name name
          ComboBox.minWidth 216.0
          ComboBox.dataItems (options |> List.map snd)
          ComboBox.selectedIndex index
          ComboBox.onSelectedIndexChanged (
              (fun index ->
                  if index >= 0 && index < options.Length then
                      change (fst options[index])),
              SubPatchOptions.OnChangeOf options
          ) ]

let private entry (title: string) (description: string) (control: IView) = title, description, control

/// Groups of settings: the name, the description, and the control of each.
let private settings (model: Model) dispatch =
    let edited = model.Edited
    let edit change = dispatch (Msg.Edit change)

    let ports =
        let present = SerialPort.GetPortNames() |> Array.distinct |> Array.sort

        [ None, "Find automatically"
          for port in present do
              Some port, port
          match edited.UsbPort with
          | Some port when not (Array.contains port present) -> Some port, $"{port} (not connected)"
          | _ -> () ]

    [ "Printing",
      [ entry
            "Density"
            "Higher is darker. At 5 a small QR code may smear."
            (slider "density" 1 5 edited.Density (fun value -> edit (fun config -> { config with Density = value })))
        entry
            "Black threshold"
            "Everything darker than this prints black. Higher makes thin lines bolder."
            (slider "threshold" 1 255 edited.Threshold (fun value ->
                edit (fun config -> { config with Threshold = value })))
        entry
            "Label sizes"
            "Width x length in mm, separated by semicolons. Print dialogs start with the first one."
            (TextBox.create
                [ TextBox.name "labels"
                  TextBox.width 216.0
                  TextBox.text model.Labels
                  TextBox.onTextChanged (fun text ->
                      dispatch (Msg.EditLabels(text |> Option.ofObj |> Option.defaultValue ""))) ])
        match State.missingLabel model with
        | Some size ->
            entry
                "Loaded roll"
                $"Print dialogs do not offer its size, {Config.formatLabels [ size ]}."
                (button "use-loaded" "Add" true (fun () -> dispatch Msg.UseLoadedLabel))
        | None -> ()
        entry
            "Shift to the right"
            "In mm, if the print is off center. A negative number moves it to the left."
            (shift "shift-right" edited.ShiftRight (fun value ->
                edit (fun config -> { config with ShiftRight = value })))
        entry
            "Shift down"
            "In mm. A negative number moves the print up."
            (shift "shift-down" edited.ShiftDown (fun value -> edit (fun config -> { config with ShiftDown = value }))) ]
      "Printer",
      [ entry
            "Switch off"
            "Choose Never to keep the printer awake while NiimLiberator is running."
            (choice
                "auto-off"
                [ AutoOff.Keep, "As set in the printer"
                  AutoOff.After15Minutes, "After 15 minutes"
                  AutoOff.After30Minutes, "After 30 minutes"
                  AutoOff.AfterHour, "After about an hour"
                  AutoOff.Never, "Never" ]
                edited.AutoOff
                (fun value -> edit (fun config -> { config with AutoOff = value })))
        entry
            "USB port"
            "Choose one only if the printer is not found on its own."
            (choice "usb-port" ports edited.UsbPort (fun value -> edit (fun config -> { config with UsbPort = value }))) ]
      "Application",
      [ entry
            "Start when I sign in"
            "NiimLiberator must be running to print."
            (ToggleSwitch.create
                [ ToggleSwitch.name "at-logon"
                  ToggleSwitch.onContent "On"
                  ToggleSwitch.offContent "Off"
                  ToggleSwitch.isChecked model.AtLogon
                  ToggleSwitch.onIsCheckedChanged (
                      (fun args ->
                          match args.Source with
                          | :? ToggleSwitch as toggle when
                              toggle.IsChecked.HasValue && toggle.IsChecked.Value <> model.AtLogon
                              ->
                              dispatch (Msg.SetAtLogon toggle.IsChecked.Value)
                          | _ -> ()),
                      SubPatchOptions.OnChangeOf model.AtLogon
                  ) ])
        entry
            "Local port"
            "The system sends print jobs here. Change it only if another program uses the port."
            (NumericUpDown.create
                [ NumericUpDown.name "ipp-port"
                  NumericUpDown.width 216.0
                  NumericUpDown.minimum 1024m
                  NumericUpDown.maximum 65535m
                  NumericUpDown.increment 1m
                  NumericUpDown.formatString "0"
                  NumericUpDown.value (decimal edited.IppPort)
                  NumericUpDown.onValueChanged (fun value ->
                      if value.HasValue then
                          edit (fun config ->
                              { config with
                                  IppPort = int value.Value })) ])
        entry
            "System printer"
            "Add it again if programs do not see it or show old label sizes."
            (button "update-printer" "Update" (model.State.IsSome && model.Work.IsNone) (fun () ->
                dispatch Msg.AddSystemPrinter))
        entry
            "Check for updates"
            $"You have version {Updates.current}. NiimLiberator asks GitHub for a newer one a few times a day."
            (ToggleSwitch.create
                [ ToggleSwitch.name "check-for-updates"
                  ToggleSwitch.onContent "On"
                  ToggleSwitch.offContent "Off"
                  ToggleSwitch.isChecked edited.CheckForUpdates
                  ToggleSwitch.onIsCheckedChanged (fun args ->
                      match args.Source with
                      | :? ToggleSwitch as toggle when toggle.IsChecked.HasValue ->
                          let enabled = toggle.IsChecked.Value

                          edit (fun config ->
                              { config with
                                  CheckForUpdates = enabled })
                      | _ -> ()) ])
        entry
            "Look up the roll"
            "Asks Niimbot once for the name and the picture of a new kind of roll. Sends only the barcode of the product."
            (ToggleSwitch.create
                [ ToggleSwitch.name "look-up-rolls"
                  ToggleSwitch.onContent "On"
                  ToggleSwitch.offContent "Off"
                  ToggleSwitch.isChecked edited.LookUpRolls
                  ToggleSwitch.onIsCheckedChanged (fun args ->
                      match args.Source with
                      | :? ToggleSwitch as toggle when toggle.IsChecked.HasValue ->
                          let enabled = toggle.IsChecked.Value
                          edit (fun config -> { config with LookUpRolls = enabled })
                      | _ -> ()) ])
        entry
            "Logs"
            "What was printed and what went wrong, for 7 days."
            (button "logs" "Open" true (fun () -> dispatch Msg.OpenLogs)) ] ]

/// Every word of the search is somewhere in the texts.
let private matches (search: string) (texts: string list) =
    search.Split(' ', StringSplitOptions.RemoveEmptyEntries)
    |> Array.forall (fun word -> texts |> List.exists _.Contains(word, StringComparison.CurrentCultureIgnoreCase))

let private foundSettings (model: Model) dispatch =
    [ for title, entries in settings model dispatch do
          title,
          [ for name, description, control in entries do
                name, description, control, matches model.Search [ title; name; description ] ] ]

let private foundSoftware (model: Model) =
    [ for part in Licenses.components do
          part, matches model.Search [ part.Name; part.License; part.Purpose ] ]

/// Shown instead of an empty page; the other page may have what is searched for.
let private nothingFound (elsewhere: int) (place: string) (go: unit -> unit) : IView =
    let count = if elsewhere = 1 then "1 result" else $"{elsewhere} results"

    card
        "nothing"
        [ TextBlock.create [ TextBlock.name "nothing"; TextBlock.text "Nothing found here" ]
          if elsewhere > 0 then
              row [ button "elsewhere" $"{count} in {place}" true go ] ]

let private softwareCount model =
    foundSoftware model |> List.filter snd |> List.length

let private settingsCount model =
    foundSettings model ignore
    |> List.sumBy (fun (_, entries) -> entries |> List.filter (fun (_, _, _, found) -> found) |> List.length)

let private settingsPage (model: Model) dispatch : IView list =
    let sections = foundSettings model dispatch

    [ optional
          "nothing"
          [ if settingsCount model = 0 then
                nothingFound (softwareCount model) "About" (fun () -> dispatch (Msg.Show Tab.About)) ]
      for title, entries in sections do
          reveal $"group {title}" (entries |> List.exists (fun (_, _, _, found) -> found)) (group title)

          for name, description, control, found in entries do
              reveal name found (setting name description control) ]

let private logoPicture =
    let pictures =
        Collections.Generic.Dictionary<string, Avalonia.Media.Imaging.Bitmap>()

    fun (name: string) ->
        match pictures.TryGetValue name with
        | true, picture -> picture
        | _ ->
            let picture =
                new Avalonia.Media.Imaging.Bitmap(
                    AssetLoader.Open(Uri $"avares://NiimLiberator.Tray/Assets/Logos/{name}.png")
                )

            pictures[name] <- picture
            picture

/// The logo of the software, or its first letter.
let private logo (part: Licenses.Component) : IView =
    Border.create
        [ Border.width 32.0
          Border.height 32.0
          Border.margin (0.0, 0.0, 14.0, 0.0)
          Border.cornerRadius 6.0
          Border.clipToBounds true
          Border.verticalAlignment VerticalAlignment.Center
          match part.Logo with
          | Some name -> Border.child (Image.create [ Image.source (logoPicture name) ])
          | None ->
              Border.classes [ "logo" ]

              Border.child (
                  TextBlock.create
                      [ TextBlock.classes [ "secondary" ]
                        TextBlock.fontSize 15.0
                        TextBlock.fontWeight FontWeight.SemiBold
                        TextBlock.horizontalAlignment HorizontalAlignment.Center
                        TextBlock.verticalAlignment VerticalAlignment.Center
                        TextBlock.text (part.Name.Substring(0, 1).ToUpperInvariant()) ]
              ) ]

/// The row that opens a license; its arrow turns.
let private licenseHeader isOpen dispatch (part: Licenses.Component) : IView =
    Button.create
        [ Button.name $"license-{part.Name}"
          Button.classes [ "row" ]
          Button.onClick ((fun _ -> dispatch (Msg.ToggleLicense part.Name)), SubPatchOptions.OnChangeOf part.Name)
          Button.content (
              Grid.create
                  [ Grid.columnDefinitions "Auto,*,Auto,Auto"
                    Grid.children
                        [ logo part
                          StackPanel.create
                              [ Grid.column 1
                                StackPanel.spacing 2.0
                                StackPanel.verticalAlignment VerticalAlignment.Center
                                StackPanel.children
                                    [ TextBlock.create
                                          [ TextBlock.text part.Name; TextBlock.textWrapping TextWrapping.Wrap ]
                                      secondary part.Purpose ] ]
                          Border.create
                              [ Grid.column 2
                                Border.classes [ "badge" ]
                                Border.margin (12.0, 0.0, 16.0, 0.0)
                                Border.child (secondary part.License) ]
                          Path.create
                              [ Grid.column 3
                                Path.classes
                                    [ "arrow"
                                      if isOpen then
                                          "open" ]
                                Path.data (Geometry.Parse "M0,0 L5,5 L10,0") ] ] ]
          ) ]

let private licenseText dispatch (part: Licenses.Component) : IView list =
    [ Border.create
          [ Border.classes [ "reading" ]
            Border.child (
                scrolled
                    [ ScrollViewer.maxHeight 320.0 ]
                    (SelectableTextBlock.create
                        [ SelectableTextBlock.name "license-text"
                          SelectableTextBlock.margin (16.0, 14.0, 20.0, 14.0)
                          SelectableTextBlock.fontSize 12.0
                          SelectableTextBlock.lineHeight 18.0
                          SelectableTextBlock.opacity 0.85
                          SelectableTextBlock.text (Licenses.text part)
                          SelectableTextBlock.textWrapping TextWrapping.Wrap ])
            ) ]
      row
          [ button "page" "Website" true (fun () -> dispatch (Msg.OpenPage part.Page))
            if not part.Notices.IsEmpty then
                button "notices" "Third-party notices" true (fun () -> dispatch (Msg.OpenNotices part)) ] ]

let private license (model: Model) dispatch (part: Licenses.Component) : IView =
    let state = model.Licenses |> Map.tryFind part.Name
    let isOpen = state = Some true

    Border.create
        [ Border.classes [ "card"; "folding" ]
          Border.child (
              StackPanel.create
                  [ StackPanel.children
                        [ licenseHeader isOpen dispatch part
                          reveal
                              "text"
                              isOpen
                              (StackPanel.create
                                  [ StackPanel.margin (16.0, 12.0, 16.0, 16.0)
                                    StackPanel.spacing 12.0
                                    StackPanel.children
                                        [ if state.IsSome then
                                              yield! licenseText dispatch part ] ]) ] ]
          ) ]
    |> keyed part.Name

let private aboutPage (model: Model) dispatch : IView list =
    let software = foundSoftware model
    let searching = not (String.IsNullOrWhiteSpace model.Search)

    [ reveal
          "about"
          (not searching)
          (StackPanel.create
              [ StackPanel.spacing 4.0
                StackPanel.children
                    [ setting
                          $"NiimLiberator {Updates.current}"
                          "MIT license © Vlad Dyshakov. Not affiliated with NIIMBOT; the name and the photo of the printer belong to it."
                          (button "source" "Source code" true (fun () ->
                              dispatch (Msg.OpenPage "https://github.com/techiedesu/NiimLiberator")))
                      group "Keyboard shortcuts"
                      card "shortcuts" [ for keys, meaning in Shortcuts.help -> fact keys meaning ] ] ])
      optional
          "nothing"
          [ if softwareCount model = 0 then
                nothingFound (settingsCount model) "Settings" (fun () -> dispatch (Msg.Show Tab.Settings)) ]
      reveal "group software" (softwareCount model > 0) (group "Software used")
      for part, found in software do
          reveal part.Name found (license model dispatch part) ]

let private footer (model: Model) dispatch : IView list =
    let message =
        match model.Work, model.Notice with
        | _ when not model.LabelsAreValid ->
            Some(true, "Write sizes as 50x30, separated by semicolons: 10 to 50 mm wide, 10 to 200 mm long.")
        | Some Work.Saving, _ -> Some(false, "Saving…")
        | Some Work.AddingPrinter, _ ->
            Some(false, "Updating the system printer. Allow the changes when the system asks…")
        | Some Work.Updating, _ -> Some(false, "Downloading the update. NiimLiberator will restart by itself…")
        | Some Work.PrintingTest, _ -> Some(false, "Printing a test label…")
        | None, Some notice -> Some(notice.Failed, notice.Text)
        | None, None when model.HasChanges && not model.Jobs.IsEmpty ->
            Some(false, "You can save when printing is finished.")
        | None, None -> None

    [ match message with
      | Some(failed, text) ->
          TextBlock.create
              [ TextBlock.name "message"
                TextBlock.classes [ if failed then "critical" else "secondary" ]
                TextBlock.text text
                TextBlock.textWrapping TextWrapping.Wrap ]
      | None -> ()
      if model.HasChanges then
          row
              [ accentButton "save" "Save" (State.canSave model) (fun () -> dispatch Msg.Save)
                button "revert" "Discard" model.Work.IsNone (fun () -> dispatch Msg.Revert) ] ]

let private titleIcon =
    lazy
        (new Avalonia.Media.Imaging.Bitmap(AssetLoader.Open(Uri "avares://NiimLiberator.Tray/Assets/niimliberator.ico")))

let private page name (title: string) (children: IView list) : IView =
    TabItem.create
        [ TabItem.name name
          TabItem.header title
          TabItem.content (
              scrolled
                  []
                  (StackPanel.create
                      [ StackPanel.spacing 4.0
                        StackPanel.margin (0.0, 8.0, 12.0, 24.0)
                        StackPanel.children children ])
          ) ]

/// In the order of the tabs.
let private tabs = Shortcuts.tabs

let view (model: Model) (dispatch: Msg -> unit) : IView =
    let footer = footer model dispatch

    DockPanel.create
        [ DockPanel.children
              [ // The window is dragged by it: the title bar of Windows lies under the client area.
                StackPanel.create
                    [ StackPanel.dock Dock.Top
                      StackPanel.height TitleBarHeight
                      StackPanel.orientation Orientation.Horizontal
                      StackPanel.isHitTestVisible false
                      StackPanel.children
                          [ Image.create
                                [ Image.source (titleIcon.Force())
                                  Image.width 16.0
                                  Image.height 16.0
                                  Image.margin (16.0, 0.0, 12.0, 0.0) ]
                            TextBlock.create
                                [ TextBlock.text "NiimLiberator"
                                  TextBlock.fontSize 12.0
                                  TextBlock.verticalAlignment VerticalAlignment.Center ] ] ]
                // Always there: a child that comes and goes would make FuncUI rebuild the pages after it,
                // and with them the open tab, the focus, and the scroll position.
                Border.create
                    [ Border.classes [ "footer" ]
                      Border.child (StackPanel.create [ StackPanel.spacing 8.0; StackPanel.children footer ]) ]
                |> fun content ->
                    ViewBuilder.Create<Reveal>
                        [ Control.dock Dock.Bottom
                          AttrBuilder<Reveal>.CreateProperty<bool>(Reveal.IsOpenProperty, not footer.IsEmpty, ValueNone)
                          Decorator.child content ]
                Grid.create
                    [ Grid.children
                          [ TabControl.create
                                [ TabControl.margin (12.0, 0.0, 0.0, 0.0)
                                  TabControl.viewItems
                                      [ page "status-page" "Status" (statusPage model dispatch)
                                        page "settings-page" "Settings" (settingsPage model dispatch)
                                        page "about-page" "About" (aboutPage model dispatch) ]
                                  // After the tabs: there is nothing to select before.
                                  TabControl.selectedIndex (tabs |> List.findIndex ((=) model.Tab))
                                  TabControl.onSelectedIndexChanged (fun index ->
                                      if index >= 0 then
                                          dispatch (Msg.Show tabs[index])) ]
                            TextBox.create
                                [ TextBox.name Shortcuts.SearchBox
                                  TextBox.classes [ "clearButton" ]
                                  AttrBuilder<TextBox>
                                      .CreateProperty<string>(TextBox.PlaceholderTextProperty, "Search", ValueNone)
                                  TextBox.width 200.0
                                  // One more than the cards: their dark outline does not show on the dark background.
                                  TextBox.margin (0.0, 4.0, 25.0, 0.0)
                                  TextBox.horizontalAlignment HorizontalAlignment.Right
                                  TextBox.verticalAlignment VerticalAlignment.Top
                                  TextBox.text model.Search
                                  TextBox.onTextChanged (fun text ->
                                      dispatch (Msg.Search(text |> Option.ofObj |> Option.defaultValue ""))) ] ] ] ] ]
