module NiimLiberator.Tests.BitmapTests

open NiimLiberator
open NUnit.Framework

[<Test>]
let ``packs eight dots per byte, the leftmost first`` () =
    let line = [| 0uy; 127uy; 128uy; 255uy; 255uy; 255uy; 255uy; 255uy; 0uy |]
    let packed = Bitmap.pack Tone.BlackAndWhite 128 9 [| line |]
    Assert.That(packed.Rows[0], same [| 0b11000000uy; 0b10000000uy |])

[<Test>]
let ``smoothed edges on paper are black or white among shades of gray`` () =
    // A thin smoothed stroke, then a dark area without paper around it.
    let line = [| 255uy; 200uy; 90uy; 200uy; 255uy; 255uy; 200uy; 90uy; 90uy; 90uy |]
    let row = (Bitmap.pack Tone.Grayscale 128 10 [| line; line |]).Rows[0]
    Assert.That(row[..2], same [| 0x00uy; 0xF0uy; 0x00uy |])
    Assert.That(row[4] &&& 15uy, Is.InRange(9uy, 12uy))

let private blackAndWhite =
    { Tone = Tone.BlackAndWhite
      Width = 16
      Rows = [| [| 0b10000001uy; 0b00000001uy |]; [| 0uy; 0uy |]; [| 0xFFuy; 0xFFuy |] |] }

[<Test>]
let ``a photo on paper gets no black frame`` () =
    let photo =
        Array.init 40 (fun y ->
            Array.init 40 (fun x ->
                if x >= 10 && x < 30 && y >= 10 && y < 30 then
                    100uy
                else
                    255uy))

    let rows = (Bitmap.pack Tone.Grayscale 128 40 photo).Rows

    let border =
        [ for x in 10..29 ->
              if x % 2 = 0 then
                  rows[10][x / 2] >>> 4
              else
                  rows[10][x / 2] &&& 15uy ]

    Assert.That(border |> List.exists ((=) 15uy), same false)

[<Test>]
let ``shifts black and white dots across bytes`` () =
    let right = Bitmap.shift 1 0 blackAndWhite
    Assert.That(right.Rows[0], same [| 0b01000000uy; 0b10000000uy |])
    Assert.That(right.Rows[2], same [| 0x7Fuy; 0xFFuy |])
    let left = Bitmap.shift -7 0 blackAndWhite
    Assert.That(left.Rows[0], same [| 0b10000000uy; 0b10000000uy |])

[<Test>]
let ``shifts lines and keeps the length of the label`` () =
    let down = Bitmap.shift 0 1 blackAndWhite
    Assert.That(down.Rows, same [| [| 0uy; 0uy |]; blackAndWhite.Rows[0]; blackAndWhite.Rows[1] |])
    let up = Bitmap.shift 0 -2 blackAndWhite
    Assert.That(up.Rows, same [| blackAndWhite.Rows[2]; [| 0uy; 0uy |]; [| 0uy; 0uy |] |])

[<Test>]
let ``shifts shades of gray`` () =
    let gray =
        { Tone = Tone.Grayscale
          Width = 4
          Rows = [| [| 0x12uy; 0x34uy |] |] }

    Assert.That((Bitmap.shift 1 0 gray).Rows[0], same [| 0x01uy; 0x23uy |])
    Assert.That((Bitmap.shift -3 0 gray).Rows[0], same [| 0x40uy; 0uy |])
    Assert.That((Bitmap.shift 9 0 gray).Rows[0], same [| 0uy; 0uy |])
