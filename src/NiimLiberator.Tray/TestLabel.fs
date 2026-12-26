/// A label that shows whether text is sharp, black is solid, and nothing is cut off.
module NiimLiberator.Tray.TestLabel

open System.Globalization
open System.Runtime.InteropServices
open Avalonia
open Avalonia.Media
open Avalonia.Media.Imaging
open NiimLiberator

/// The picture as it is drawn, before it becomes black and white.
let draw (config: Config) (size: LabelSize option) =
    let widthMm, heightMm =
        match size with
        | Some size -> size.Width, size.Height
        | None -> 50.0, 30.0

    let dots mm =
        int (mm * float PrinterModel.B21Pro.Dpi / 25.4)

    let width = min PrinterModel.B21Pro.HeadDots (dots widthMm)
    let height = dots heightMm
    let target = new RenderTargetBitmap(PixelSize(width, height))

    using (target.CreateDrawingContext()) (fun context ->
        let bounds = Rect(0.0, 0.0, float width, float height)
        context.FillRectangle(Brushes.White, bounds)
        context.DrawRectangle(Pen(Brushes.Black, 3.0), bounds.Deflate 12.0)

        let write (text: string) fontSize y =
            let text =
                FormattedText(
                    text,
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.Bold),
                    fontSize,
                    Brushes.Black,
                    MaxTextWidth = float width - 60.0,
                    MaxLineCount = 1
                )

            context.DrawText(text, Point(30.0, y))

        write "NiimLiberator" 52.0 26.0
        write $"Density {config.Density}, threshold {config.Threshold}" 32.0 96.0
        write "small text 0123456789" 22.0 144.0

        // Lines of 1, 2, 3 dots, then a solid bar.
        for thickness, x in [ 1.0, 30.0; 2.0, 90.0; 3.0, 150.0 ] do
            for line in 0..4 do
                context.FillRectangle(Brushes.Black, Rect(x + float line * thickness * 3.0, 186.0, thickness, 40.0))

        context.FillRectangle(Brushes.Black, Rect(230.0, 186.0, float width - 260.0, 40.0)))

    target

let render config size =
    use picture = draw config size
    let width, height = picture.PixelSize.Width, picture.PixelSize.Height
    let stride = width * 4
    let pixels = Array.zeroCreate<byte>(stride * height)
    let handle = GCHandle.Alloc(pixels, GCHandleType.Pinned)

    try
        picture.CopyPixels(PixelRect(0, 0, width, height), handle.AddrOfPinnedObject(), pixels.Length, stride)
    finally
        handle.Free()

    let pack = Bitmap.packer Tone.BlackAndWhite config.Threshold width

    { Tone = Tone.BlackAndWhite
      Width = width
      Rows =
        // The label is gray all over, so one channel is enough.
        Array.init height (fun y -> pack (Array.init width (fun x -> pixels[y * stride + x * 4]))) }
