namespace NiimLiberator

open System

[<RequireQualifiedAccess>]
type Tone =
    /// One bit per dot, a set bit is black.
    | BlackAndWhite
    /// Four bits per dot, from 0 for white to 15 for black.
    | Grayscale

/// A picture ready for the print head.
type Bitmap =
    { Tone: Tone
      Width: int
      Rows: byte[][] }

[<RequireQualifiedAccess>]
module Bitmap =
    let private packBlackAndWhite threshold (line: byte[]) =
        let row = Array.zeroCreate<byte>((line.Length + 7) / 8)

        for x in 0 .. line.Length - 1 do
            if int line[x] < threshold then
                row[x / 8] <- row[x / 8] ||| (0x80uy >>> (x % 8))

        row

    /// Levels of the B21 Pro and how dark they come out, from 0 to 1. Measured on photos of two gray
    /// scales printed on an ordinary roll at density 3. Up to 7 the paper stays white. Shades are mixed
    /// with 7 and not with 0: it warms the paper, and without it the weak dots of 8 to 11 do not show.
    let private grayLevels =
        [| 7uy, 0.0
           8uy, 0.16
           9uy, 0.32
           10uy, 0.48
           11uy, 0.67
           12uy, 0.82
           13uy, 0.88
           14uy, 0.96
           15uy, 1.0 |]

    /// Text and drawings have strokes up to this wide, in dots.
    [<Literal>]
    let private ThinStroke = 6

    /// A stroke lighter than this is as good as paper.
    [<Literal>]
    let private FaintStroke = 230uy

    /// The level of a dot that belongs to a thin stroke or to the smoothed edge of something black, or
    /// nothing for a dot of a photo. Mixed from weak dots, both would come out pale and torn. The border
    /// of a photo is neither thin nor next to solid black, and stays a shade.
    let private strokeLevel threshold (lines: byte[][]) x y =
        let at x y =
            if y < 0 || y >= lines.Length || x < 0 || x >= lines[y].Length then
                255uy
            else
                lines[y][x]

        let mutable paper = false
        let mutable darkest = 255uy

        for y in max 0 (y - 2) .. min (lines.Length - 1) (y + 2) do
            let line = lines[y]

            for x in max 0 (x - 2) .. min (line.Length - 1) (x + 2) do
                paper <- paper || line[x] = 255uy
                darkest <- min darkest line[x]

        /// Dots without blank paper, from here in one direction; no more than matter.
        let rec run dx dy length =
            if length > ThinStroke || at (x + dx * length) (y + dy * length) = 255uy then
                length
            else
                run dx dy (length + 1)

        let isThin dx dy =
            run dx dy 1 + run -dx -dy 1 - 1 <= ThinStroke

        /// The middle of a stroke is not lighter than what lies on both sides of it.
        let isMiddle dx dy =
            lines[y][x] <= at (x + dx) (y + dy) && lines[y][x] <= at (x - dx) (y - dy)

        if not paper then
            ValueNone
        else
            let across, down = isThin 1 0, isThin 0 1

            if not across && not down && darkest > 32uy then
                ValueNone
            else
                match lines[y][x] with
                | brightness when int brightness < threshold -> ValueSome 15uy
                | brightness when
                    brightness < FaintStroke
                    && (across || down)
                    && (not across || isMiddle 1 0)
                    && (not down || isMiddle 0 1)
                    ->
                    // Strong levels: a line has no neighbors that would warm the paper for it.
                    ValueSome(
                        if brightness < 165uy then 14uy
                        elif brightness < 200uy then 13uy
                        else 12uy
                    )
                | _ -> ValueSome 0uy

    /// Shades between the few usable levels are mixed from dots by Floyd-Steinberg error diffusion.
    let private packGrayscale threshold width (lines: byte[][]) =
        // One spare cell on each side spares the checks for the edges.
        let mutable current = Array.zeroCreate<float>(width + 2)
        let mutable below = Array.zeroCreate<float>(width + 2)

        lines
        |> Array.mapi (fun y line ->
            let row = Array.zeroCreate<byte>((width + 1) / 2)

            for x in 0 .. width - 1 do
                let level =
                    match line[x] with
                    // No stray dots on blank paper and no holes in solid black.
                    | 255uy -> 0uy
                    | 0uy -> 15uy
                    | brightness ->
                        match strokeLevel threshold lines x y with
                        | ValueSome level -> level
                        | ValueNone ->
                            let wanted = 1.0 - float brightness / 255.0 + current[x + 1]

                            let level, darkness =
                                grayLevels |> Array.minBy (fun (_, darkness) -> abs (darkness - wanted))

                            let error = wanted - darkness
                            current[x + 2] <- current[x + 2] + error * 7.0 / 16.0
                            below[x] <- below[x] + error * 3.0 / 16.0
                            below[x + 1] <- below[x + 1] + error * 5.0 / 16.0
                            below[x + 2] <- below[x + 2] + error * 1.0 / 16.0
                            level

                row[x / 2] <- row[x / 2] ||| (if x % 2 = 0 then level <<< 4 else level)

            let used = current
            current <- below
            below <- used
            Array.Clear below
            row)

    /// Packs a page given as the brightness of its dots, line by line from the top.
    let pack tone (threshold: int) (width: int) (lines: byte[][]) =
        { Tone = tone
          Width = width
          Rows =
            match tone with
            | Tone.BlackAndWhite -> lines |> Array.map (packBlackAndWhite threshold)
            | Tone.Grayscale -> packGrayscale threshold width lines }

    let luminance (red: byte) (green: byte) (blue: byte) =
        byte ((int red * 299 + int green * 587 + int blue * 114) / 1000)

    /// Moves the picture by the given number of dots, negative ones to the left and up. What leaves the
    /// label is lost, and the place it came from stays white.
    let shift (right: int) (down: int) (bitmap: Bitmap) =
        let dotsPerByte, mask =
            match bitmap.Tone with
            | Tone.BlackAndWhite -> 8, 0x01uy
            | Tone.Grayscale -> 2, 0x0Fuy

        let bits = 8 / dotsPerByte

        let place x =
            (dotsPerByte - 1 - x % dotsPerByte) * bits

        let move (row: byte[]) =
            let moved = Array.zeroCreate<byte> row.Length

            for x in max 0 right .. min bitmap.Width (bitmap.Width + right) - 1 do
                let from = x - right
                let dot = (row[from / dotsPerByte] >>> place from) &&& mask
                moved[x / dotsPerByte] <- moved[x / dotsPerByte] ||| (dot <<< place x)

            moved

        if right = 0 && down = 0 then
            bitmap
        else
            { bitmap with
                Rows =
                    Array.init bitmap.Rows.Length (fun y ->
                        match Array.tryItem (y - down) bitmap.Rows with
                        | Some row -> move row
                        | None -> Array.zeroCreate bitmap.Rows[0].Length) }
