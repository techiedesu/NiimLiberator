namespace NiimLiberator

open System
open System.Buffers.Binary

/// PWG Raster (PWG 5102.4), the format in which Windows sends rendered pages.
[<RequireQualifiedAccess>]
module Raster =
    [<Literal>]
    let private HeaderLength = 1796

    [<Literal>]
    let private SGray = 18

    [<Literal>]
    let private SRgb = 19

    /// A label is a little wider than the head, and Windows renders the whole label.
    [<Literal>]
    let private MaxOverhangMm = 2.0

    [<Literal>]
    let private MaxLengthMm = 200.0

    exception private Damaged of string

    let private fail reason = raise (Damaged reason)

    let isRaster (document: ReadOnlySpan<byte>) = document.StartsWith("RaS2"B)

    /// Reads one page starting at `start`; returns it with the position after it.
    let private page (model: PrinterModel) tone threshold (data: byte[]) start =
        let need at count =
            if at + count > data.Length then
                fail "The document is cut short."

        need start HeaderLength

        let field offset =
            BinaryPrimitives.ReadInt32BigEndian(ReadOnlySpan(data, start + offset, 4))

        let width, height = field 372, field 376

        let channels =
            match field 400, field 388 with
            | SGray, 8 -> 1
            | SRgb, 24 -> 3
            | space, bits -> fail $"Color space {space} with {bits} bits per pixel is not supported."

        let dots mm = int (mm * float model.Dpi / 25.4)

        if field 276 <> model.Dpi || field 280 <> model.Dpi then
            fail $"The page must be rendered at {model.Dpi} dpi."

        if width < 1 || width > model.HeadDots + dots MaxOverhangMm then
            fail $"The page is {width} dots wide, the printer has {model.HeadDots}."

        if height < 1 || height > dots MaxLengthMm then
            fail $"The page must not be longer than {MaxLengthMm} mm."

        if field 392 <> width * channels then
            fail "The page header is inconsistent."

        let printed = min width model.HeadDots
        let skipped = (width - printed) / 2
        let line = Array.zeroCreate<byte>(width * channels)

        let visible = Array.zeroCreate<byte> printed

        let packLine = Bitmap.packer tone threshold printed

        let show () =
            for x in 0 .. printed - 1 do
                let at = (x + skipped) * channels

                visible[x] <-
                    if channels = 1 then
                        line[at]
                    else
                        Bitmap.luminance line[at] line[at + 1] line[at + 2]

        /// Unpacks one line into `line` and returns the position after it.
        let rec unpack at filled =
            if filled = line.Length then
                at
            else
                need at 1
                let code = int data[at]

                if code = 128 then
                    Array.fill line filled (line.Length - filled) 0xFFuy
                    at + 1
                else
                    let pixels = if code < 128 then code + 1 else 257 - code
                    let length = pixels * channels
                    let stored = if code < 128 then channels else length

                    if filled + length > line.Length then
                        fail "The page data is damaged."

                    need (at + 1) stored

                    for offset in 0 .. length - 1 do
                        line[filled + offset] <- data[at + 1 + offset % stored]

                    unpack (at + 1 + stored) (filled + length)

        let rows = Array.zeroCreate<byte[]> height

        let rec lines at y =
            if y = height then
                at
            else
                need at 1
                let next = y + int data[at] + 1

                if next > height then
                    fail "The page data is damaged."

                let after = unpack (at + 1) 0
                show ()

                for y in y .. next - 1 do
                    rows[y] <- packLine visible

                lines after next

        let after = lines (start + HeaderLength) 0

        { Tone = tone
          Width = printed
          Rows = rows },
        after

    /// Turns every page into dots. Pages wider than the head lose equal strips on
    /// both sides instead of being scaled, which keeps QR codes sharp.
    let decode (model: PrinterModel) (tone: Tone) (threshold: int) (data: byte[]) =
        let rec pages at =
            if at = data.Length then
                []
            else
                let bitmap, after = page model tone threshold data at
                bitmap :: pages after

        try
            if not (isRaster (ReadOnlySpan data)) then
                Error "The document is not PWG Raster."
            else
                match pages 4 with
                | [] -> Error "The document has no pages."
                | pages -> Ok pages
        with Damaged reason ->
            Error reason
