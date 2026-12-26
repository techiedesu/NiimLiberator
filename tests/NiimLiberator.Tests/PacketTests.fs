module NiimLiberator.Tests.PacketTests

open System.Collections.Generic
open NiimLiberator
open NUnit.Framework

[<Test>]
let ``encodes a known frame`` () =
    let expected = [| 0x55uy; 0x55uy; 0x21uy; 0x01uy; 0x03uy; 0x23uy; 0xAAuy; 0xAAuy |]
    Assert.That(Packet.encode 0x21uy [| 3uy |], same expected)

[<Test>]
let ``waits for the rest of a packet`` () =
    let frame = Packet.encode 0x02uy [| 1uy; 2uy |]
    let buffer = List<byte>(frame[..4])
    Assert.That(Packet.tryTake(buffer).IsNone)
    buffer.AddRange frame[5..]
    Assert.That((Packet.tryTake buffer).Value.Data, same [| 1uy; 2uy |])
    Assert.That(buffer, Is.Empty)

[<Test>]
let ``skips garbage and a corrupt packet`` () =
    let corrupt = Packet.encode 0x02uy [| 1uy |]
    corrupt[4] <- 9uy

    let buffer =
        List<byte>([| 0uy; 0xFFuy; yield! corrupt; yield! Packet.encode 0x14uy [| 7uy |] |])

    let packet = (Packet.tryTake buffer).Value
    Assert.That(packet.Command, same 0x14uy)
    Assert.That(packet.Data, same [| 7uy |])
