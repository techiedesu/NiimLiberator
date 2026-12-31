namespace NiimLiberator

open System
open System.IO
open System.Text.Json
open System.Text.Json.Nodes

/// When the printer switches itself off.
[<RequireQualifiedAccess>]
type AutoOff =
    /// As it is set in the printer.
    | Keep
    | After15Minutes
    | After30Minutes
    | AfterHour
    | Never

type Config =
    {
        /// Print darkness, 1 to 5.
        Density: int
        /// Pixels darker than this (1 to 255) come out black.
        Threshold: int
        /// Label sizes offered in print dialogs, width and length in millimetres; the first is the default.
        Labels: (int * int) list
        /// Moves the print, in millimetres; negative values move it to the left and up.
        ShiftRight: decimal
        ShiftDown: decimal
        AutoOff: AutoOff
        /// `None` looks for the only connected printer.
        UsbPort: string option
        /// TCP port on 127.0.0.1 where the system sends its jobs.
        IppPort: int
        /// Look for new versions on GitHub.
        CheckForUpdates: bool
        /// Look up the name and the picture of the loaded roll in the catalogue of Niimbot.
        LookUpRolls: bool
    }

[<RequireQualifiedAccess>]
module Config =
    /// The largest shift, in millimetres. A roll that needs more is not inserted properly.
    [<Literal>]
    let MaxShift = 5m

    /// Settings and logs. An update of the program does not touch it.
    let directory =
        Path.Combine(Environment.GetFolderPath Environment.SpecialFolder.LocalApplicationData, "NiimLiberator")

    let file = Path.Combine(directory, "config.json")

    let standard =
        { Density = 3
          Threshold = 128
          Labels = [ 50, 30 ]
          ShiftRight = 0m
          ShiftDown = 0m
          AutoOff = AutoOff.Keep
          UsbPort = None
          IppPort = 8000
          CheckForUpdates = true
          LookUpRolls = true }

    /// Reads sizes such as `50x30; 40x60`. `None` when one of them does not fit the printer.
    let parseLabels (text: string) =
        let sizes =
            text.Split(';', StringSplitOptions.RemoveEmptyEntries ||| StringSplitOptions.TrimEntries)
            |> Array.map (fun size ->
                match size.Split 'x' |> Array.map Int32.TryParse with
                | [| true, width; true, length |] when width >= 10 && width <= 50 && length >= 10 && length <= 200 ->
                    Some(width, length)
                | _ -> None)
            |> List.ofArray

        if sizes.IsEmpty || List.contains None sizes then
            None
        else
            Some(sizes |> List.choose id |> List.distinct)

    let formatLabels (labels: (int * int) list) =
        labels
        |> List.map (fun (width, length) -> $"{width}x{length}")
        |> String.concat "; "

    let private autoOffNames =
        [ AutoOff.Keep, "keep"
          AutoOff.After15Minutes, "15"
          AutoOff.After30Minutes, "30"
          AutoOff.AfterHour, "60"
          AutoOff.Never, "never" ]

    /// A missing file or setting, or a wrong one, gives the standard value: the program must start so
    /// that settings can be repaired in it.
    let load (file: string) =
        let root =
            try
                match JsonNode.Parse(File.ReadAllText file) with
                | :? JsonObject as root -> root
                | _ -> JsonObject()
            with
            | :? IOException
            | :? JsonException -> JsonObject()

        let read (key: string) (parse: JsonValue -> 'T option) standard =
            match root[key] with
            | :? JsonValue as value -> parse value |> Option.defaultValue standard
            | _ -> standard

        let number lowest highest (value: JsonValue) =
            match value.TryGetValue<int>() with
            | true, number when number >= lowest && number <= highest -> Some number
            | _ -> None

        let flag (value: JsonValue) =
            match value.TryGetValue<bool>() with
            | true, enabled -> Some enabled
            | _ -> None

        let shift (value: JsonValue) =
            match value.TryGetValue<decimal>() with
            | true, shift when abs shift <= MaxShift -> Some shift
            | _ -> None

        let text (parse: string -> 'T option) (value: JsonValue) =
            match value.TryGetValue<string>() with
            | true, text -> parse text
            | _ -> None

        { Density = read "density" (number 1 5) standard.Density
          Threshold = read "threshold" (number 1 255) standard.Threshold
          Labels = read "labels" (text parseLabels) standard.Labels
          ShiftRight = read "shift_right" shift standard.ShiftRight
          ShiftDown = read "shift_down" shift standard.ShiftDown
          AutoOff =
            read
                "auto_off"
                (text (fun name ->
                    autoOffNames
                    |> List.tryPick (fun (value, known) -> if known = name then Some value else None)))
                standard.AutoOff
          UsbPort =
            read "usb_port" (text (fun port -> if port = "auto" then None else Some(Some port))) standard.UsbPort
          IppPort = read "ipp_port" (number 1024 65535) standard.IppPort
          CheckForUpdates = read "check_for_updates" flag standard.CheckForUpdates
          LookUpRolls = read "look_up_rolls" flag standard.LookUpRolls }

    let save (file: string) (config: Config) =
        let root = JsonObject()
        root["density"] <- JsonValue.Create config.Density
        root["threshold"] <- JsonValue.Create config.Threshold
        root["labels"] <- JsonValue.Create(formatLabels config.Labels)
        root["shift_right"] <- JsonValue.Create config.ShiftRight
        root["shift_down"] <- JsonValue.Create config.ShiftDown

        root["auto_off"] <-
            JsonValue.Create(autoOffNames |> List.find (fun (value, _) -> value = config.AutoOff) |> snd)

        root["usb_port"] <- JsonValue.Create(config.UsbPort |> Option.defaultValue "auto")
        root["ipp_port"] <- JsonValue.Create config.IppPort
        root["check_for_updates"] <- JsonValue.Create config.CheckForUpdates
        root["look_up_rolls"] <- JsonValue.Create config.LookUpRolls

        Directory.CreateDirectory(Path.GetDirectoryName file) |> ignore
        // A crash in the middle must not leave half a file.
        let draft = file + ".new"
        File.WriteAllText(draft, root.ToJsonString(JsonSerializerOptions(WriteIndented = true)))
        File.Move(draft, file, overwrite = true)
