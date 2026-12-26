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

    /// Levels of the B21 Pro and how dark they come out, from 0 to 1. Measured on photos of gray scales
    /// printed on an ordinary roll at density 3: up to 8 the paper stays white, from 13 on it is black.
    let private grayLevels =
        [| 0uy, 0.0; 9uy, 0.14; 10uy, 0.27; 11uy, 0.61; 12uy, 0.92; 15uy, 1.0 |]

    /// Shades between the few usable levels are mixed from dots by Floyd-Steinberg error diffusion.
    let private grayPacker width =
        // One spare cell on each side spares the checks for the edges.
        let mutable current = Array.zeroCreate<float>(width + 2)
        let mutable below = Array.zeroCreate<float>(width + 2)

        fun (line: byte[]) ->
            let row = Array.zeroCreate<byte>((width + 1) / 2)

            for x in 0 .. width - 1 do
                let level =
                    match line[x] with
                    // No stray dots on blank paper and no holes in solid black.
                    | 255uy -> 0uy
                    | 0uy -> 15uy
                    | brightness ->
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
            row

    /// Returns a function that packs lines given as the brightness of their dots. Lines must come in
    /// order, from the top of the page.
    let packer tone (threshold: int) (width: int) : byte[] -> byte[] =
        match tone with
        | Tone.BlackAndWhite -> packBlackAndWhite threshold
        | Tone.Grayscale -> grayPacker width

    let luminance (red: byte) (green: byte) (blue: byte) =
        byte ((int red * 299 + int green * 587 + int blue * 114) / 1000)
