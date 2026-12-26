namespace NiimLiberator

open System.Collections.Generic

/// One frame of the Niimbot protocol: `55 55 command length data checksum AA AA`.
[<Struct>]
type Packet = { Command: byte; Data: byte[] }

[<RequireQualifiedAccess>]
module Packet =
    /// Everything in a frame except the data.
    [<Literal>]
    let private Overhead = 7

    let private checksum (command: byte) (data: byte[]) =
        data |> Array.fold (^^^) (command ^^^ byte data.Length)

    let encode (command: byte) (data: byte[]) =
        [| 0x55uy
           0x55uy
           command
           byte data.Length
           yield! data
           checksum command data
           0xAAuy
           0xAAuy |]

    /// A frame with a two-byte length, used only for rows in shades of gray.
    let encodeLong (command: byte) (data: byte[]) =
        let high, low = byte (data.Length >>> 8), byte data.Length

        [| 0x55uy
           0x55uy
           command
           high
           low
           yield! data
           data |> Array.fold (^^^) (command ^^^ high ^^^ low)
           0xAAuy
           0xAAuy |]

    /// Takes the first complete packet out of the buffer, dropping whatever precedes it.
    let rec tryTake (buffer: List<byte>) =
        while buffer.Count >= 2 && not (buffer[0] = 0x55uy && buffer[1] = 0x55uy) do
            buffer.RemoveAt 0

        if buffer.Count < 4 || buffer.Count < int buffer[3] + Overhead then
            ValueNone
        else
            let command = buffer[2]
            let length = int buffer[3]
            let data = buffer.GetRange(4, length).ToArray()

            if
                buffer[4 + length] = checksum command data
                && buffer[5 + length] = 0xAAuy
                && buffer[6 + length] = 0xAAuy
            then
                buffer.RemoveRange(0, length + Overhead)
                ValueSome { Command = command; Data = data }
            else
                buffer.RemoveRange(0, 2)
                tryTake buffer
