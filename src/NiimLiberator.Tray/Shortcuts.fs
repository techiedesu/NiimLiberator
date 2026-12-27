/// What the keyboard does in the window. Nothing here prints: a slip of the finger would cost a label.
module NiimLiberator.Tray.Shortcuts

open System
open Avalonia.Controls
open Avalonia.Input
open Avalonia.Interactivity
open Avalonia.VisualTree

[<Literal>]
let SearchBox = "search"

/// In the order of the tabs.
let tabs = [ Tab.Status; Tab.Settings; Tab.About ]

let help =
    [ "Ctrl+F or just type", "Search in Settings and About"
      "Esc", "Clear the search"
      "Ctrl+1, 2, 3", "Open a tab"
      "Ctrl+Tab", "Next tab; with Shift the previous one"
      "F5", "Ask the printer again"
      "Ctrl+S", "Save the settings"
      "Ctrl+W", "Hide the window; printing goes on" ]

[<RequireQualifiedAccess>]
type Shortcut =
    | Search
    | ClearSearch
    | Open of Tab
    | Turn of int
    | Refresh
    | Save
    | Hide

let find (key: Key) (modifiers: KeyModifiers) =
    match modifiers, key with
    | KeyModifiers.Control, Key.F -> Some Shortcut.Search
    | KeyModifiers.None, Key.Escape -> Some Shortcut.ClearSearch
    | KeyModifiers.Control, (Key.D1 | Key.NumPad1) -> Some(Shortcut.Open Tab.Status)
    | KeyModifiers.Control, (Key.D2 | Key.NumPad2) -> Some(Shortcut.Open Tab.Settings)
    | KeyModifiers.Control, (Key.D3 | Key.NumPad3) -> Some(Shortcut.Open Tab.About)
    | KeyModifiers.Control, Key.Tab -> Some(Shortcut.Turn 1)
    | modifiers, Key.Tab when modifiers = (KeyModifiers.Control ||| KeyModifiers.Shift) -> Some(Shortcut.Turn -1)
    | KeyModifiers.None, Key.F5
    | KeyModifiers.Control, Key.R -> Some Shortcut.Refresh
    | KeyModifiers.Control, Key.S -> Some Shortcut.Save
    | KeyModifiers.Control, Key.W -> Some Shortcut.Hide
    | _ -> None

let attach (window: Window) (model: unit -> Model option) (dispatch: Msg -> unit) =
    let searchBox () =
        window.GetVisualDescendants()
        |> Seq.tryPick (function
            | :? TextBox as box when box.Name = SearchBox -> Some box
            | _ -> None)

    let stopTyping () =
        window.FocusManager.Focus null |> ignore

    // Avalonia leaves the cursor in a field when something that takes no focus is clicked.
    window.PointerPressed.Add(fun _ ->
        match window.FocusManager.GetFocusedElement() with
        | :? TextBox -> stopTyping ()
        | _ -> ())

    let onKey (args: KeyEventArgs) =
        match find args.Key args.KeyModifiers, model () with
        // Escape closes an open list first and comes here only when nobody has used it.
        | Some Shortcut.ClearSearch, _ when args.Route = RoutingStrategies.Tunnel -> ()
        | Some shortcut, Some model when not args.Handled ->
            args.Handled <- true

            match shortcut with
            | Shortcut.Search ->
                searchBox ()
                |> Option.iter (fun box ->
                    box.Focus() |> ignore
                    box.SelectAll())
            | Shortcut.ClearSearch ->
                stopTyping ()
                dispatch (Msg.Search "")
            | Shortcut.Open page -> dispatch (Msg.Show page)
            | Shortcut.Turn step ->
                let index = tabs |> List.findIndex ((=) model.Tab)
                dispatch (Msg.Show tabs[(index + step + tabs.Length) % tabs.Length])
            | Shortcut.Refresh -> dispatch Msg.Refresh
            | Shortcut.Save ->
                // A number that is still being typed counts only when its box loses the focus.
                stopTyping ()
                dispatch Msg.Save
            | Shortcut.Hide -> window.Hide()
        | _ -> ()

    // Typing anywhere else starts a search, as on the start screen of Windows 8.
    window.AddHandler(
        InputElement.TextInputEvent,
        (fun _ args ->
            match window.FocusManager.GetFocusedElement(), args.Text with
            | (:? TextBox), _
            | _, null -> ()
            | _, text when args.Handled || String.IsNullOrWhiteSpace text || Char.IsControl text[0] -> ()
            | _, text ->
                searchBox ()
                |> Option.iter (fun box ->
                    args.Handled <- true
                    box.Focus() |> ignore
                    box.Text <- box.Text + text
                    box.CaretIndex <- box.Text.Length)),
        RoutingStrategies.Bubble
    )

    // Before the controls: Avalonia itself uses Tab with any modifier.
    window.AddHandler(
        InputElement.KeyDownEvent,
        (fun _ args -> onKey args),
        RoutingStrategies.Tunnel ||| RoutingStrategies.Bubble
    )
