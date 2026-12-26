namespace NiimLiberator.Tests

open System
open System.Collections.Concurrent
open System.Collections.Generic
open System.IO
open NiimLiberator
open NUnit.Framework

/// A B21 Pro on the other end of the cable: answers like the real one and records what it was sent.
type FakePrinter(?modelId: int, ?statusError: byte, ?progress: byte) =
    inherit Stream()
    let modelId = defaultArg modelId 785
    let statusError = defaultArg statusError 0uy
    let incoming = List<byte>()
    let outgoing = Queue<byte>()
    // Tests look at it while the service prints in the background.
    let packets = ConcurrentQueue<Packet>()

    let answer (packet: Packet) =
        match packet.Command with
        | 0x85uy -> None
        | 0xDCuy when packet.Data = [| 4uy |] -> Some(0xD9uy, [| 32uy; 32uy; 4uy; 80uy; 0uy; 0uy; 1uy; 0uy; 0uy |])
        | 0xDCuy -> None
        | 0x40uy when packet.Data = [| 8uy |] -> Some(0x48uy, [| byte (modelId >>> 8); byte modelId |])
        | 0x40uy -> Some(0x40uy + packet.Data[0], [| 1uy |])
        // The reply of a real printer with a roll of 50x30 mm labels.
        | 0x59uy -> Some(0x69uy, Convert.FromHexString "004601a901003c0168024e01f40000000000")
        | 0x21uy
        | 0x23uy
        | 0x27uy as command -> Some(command + 16uy, [| 1uy |])
        // A label that never gets further than `progress`.
        | 0xA3uy when progress.IsSome -> Some(0xB3uy, [| 0uy; 0uy; progress.Value; 0uy; 0uy; 0uy; 0uy; 0uy |])
        | 0xA3uy -> Some(0xB3uy, [| 0uy; 1uy; 100uy; 100uy; 0uy; 0uy; statusError; 0uy; 0uy; 0uy |])
        | command -> Some(command + 1uy, [| 1uy |])

    member _.Packets = List.ofSeq packets

    member _.Sent command =
        [ for packet in packets do
              if packet.Command = command then
                  packet.Data ]

    override _.Write(buffer: byte[], offset, count) =
        incoming.AddRange(ArraySegment(buffer, offset, count))

        // Rows in shades of gray come in longer frames and get no answer.
        if incoming.Count > 6 && incoming[2] = 0x8Duy then
            let length = int incoming[3] * 256 + int incoming[4]

            packets.Enqueue
                { Command = 0x8Duy
                  Data = incoming.GetRange(5, length).ToArray() }

            incoming.Clear()

        match Packet.tryTake incoming with
        | ValueNone -> ()
        | ValueSome packet ->
            packets.Enqueue packet

            answer packet
            |> Option.iter (fun (command, data) -> Packet.encode command data |> Array.iter outgoing.Enqueue)

    override _.Read(buffer: byte[], offset, count) =
        if outgoing.Count = 0 then
            raise (TimeoutException())

        let taken = min count outgoing.Count

        for at in 0 .. taken - 1 do
            buffer[offset + at] <- outgoing.Dequeue()

        taken

    override _.CanRead = true
    override _.CanWrite = true
    override _.CanSeek = false
    override _.Length = raise (NotSupportedException())

    override _.Position
        with get () = raise (NotSupportedException())
        and set _ = raise (NotSupportedException())

    override _.Flush() = ()
    override _.Seek(_, _) = raise (NotSupportedException())
    override _.SetLength _ = raise (NotSupportedException())

/// Breaks the connection as soon as `failed` says so.
type FailingStream(inner: Stream, failed: unit -> bool) =
    inherit Stream()

    let check () =
        if failed () then
            raise (IOException "The cable is unplugged.")

    override _.Read(buffer: byte[], offset, count) =
        check ()
        inner.Read(buffer, offset, count)

    override _.Write(buffer: byte[], offset, count) = inner.Write(buffer, offset, count)
    override _.CanRead = true
    override _.CanWrite = true
    override _.CanSeek = false
    override _.Length = inner.Length

    override _.Position
        with get () = inner.Position
        and set value = inner.Position <- value

    override _.Flush() = inner.Flush()
    override _.Seek(offset, origin) = inner.Seek(offset, origin)
    override _.SetLength value = inner.SetLength value

[<AutoOpen>]
module Constraints =
    /// `Is.EqualTo` for any type: its generic overloads are ambiguous to F# for arrays and lists.
    let same (expected: obj) = Is.EqualTo expected
