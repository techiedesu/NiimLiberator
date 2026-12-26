module NiimLiberator.Tests.BitmapTests

open NiimLiberator
open NUnit.Framework

[<Test>]
let ``packs eight dots per byte, the leftmost first`` () =
    let pack = Bitmap.packer Tone.BlackAndWhite 128 9
    let line = [| 0uy; 127uy; 128uy; 255uy; 255uy; 255uy; 255uy; 255uy; 0uy |]
    Assert.That(pack line, same [| 0b11000000uy; 0b10000000uy |])
