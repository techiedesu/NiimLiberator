/// The binary encoding of the Internet Printing Protocol (RFC 8010).
module NiimLiberator.Ipp

open System
open System.Buffers.Binary
open System.Collections.Generic
open System.IO
open System.Text

type Value =
    | Integer of int
    | Enum of int
    | Boolean of bool
    | Range of lowest: int * highest: int
    | Dpi of int
    | Text of string
    | Name of string
    | Keyword of string
    | Uri of string
    | Charset of string
    | Language of string
    | MimeType of string
    | Collection of (string * Value) list

type Attribute = string * Value list

[<RequireQualifiedAccess>]
type Group =
    | Job
    | Printer

type Request =
    {
        Version: byte * byte
        Operation: int
        Id: int
        /// The first value of each attribute, not decoded.
        Attributes: IReadOnlyDictionary<string, byte[]>
        Document: byte[]
    }

    member this.Text name =
        match this.Attributes.TryGetValue name with
        | true, value -> Some(Encoding.UTF8.GetString value)
        | _ -> None

    member this.Integer name =
        match this.Attributes.TryGetValue name with
        | true, value when value.Length = 4 -> Some(BinaryPrimitives.ReadInt32BigEndian(ReadOnlySpan value))
        | _ -> None

[<Literal>]
let private EndOfAttributes = 0x03uy

/// Tags below this one separate groups, the rest are types of values.
[<Literal>]
let private FirstValueTag = 0x10uy

/// `None` when the message is damaged.
let parse (message: byte[]) =
    let attributes = Dictionary<string, byte[]>()

    let sized at =
        if at + 2 > message.Length then
            None
        else
            let length =
                int (BinaryPrimitives.ReadUInt16BigEndian(ReadOnlySpan(message, at, 2)))

            let next = at + 2 + length

            if next > message.Length then
                None
            else
                Some(message[at + 2 .. next - 1], next)

    let rec read at =
        if at >= message.Length then
            None
        elif message[at] = EndOfAttributes then
            Some(at + 1)
        elif message[at] < FirstValueTag then
            read (at + 1)
        else
            match sized (at + 1) with
            | None -> None
            | Some(name, at) ->
                match sized at with
                | None -> None
                | Some(value, at) ->
                    // Further values and members of collections have no name.
                    if name.Length > 0 then
                        attributes.TryAdd(Encoding.UTF8.GetString name, value) |> ignore

                    read at

    if message.Length < 9 then
        None
    else
        read 8
        |> Option.map (fun document ->
            { Version = message[0], message[1]
              Operation = int (BinaryPrimitives.ReadUInt16BigEndian(ReadOnlySpan(message, 2, 2)))
              Id = BinaryPrimitives.ReadInt32BigEndian(ReadOnlySpan(message, 4, 4))
              Attributes = attributes
              Document = message[document..] })

let private int32 (value: int) =
    let bytes = Array.zeroCreate<byte> 4
    BinaryPrimitives.WriteInt32BigEndian(Span bytes, value)
    bytes

let private writeSized (output: Stream) (bytes: byte[]) =
    output.WriteByte(byte (bytes.Length >>> 8))
    output.WriteByte(byte bytes.Length)
    output.Write(ReadOnlySpan bytes)

let private writeRaw (output: Stream) (tag: byte) (name: string) (value: byte[]) =
    output.WriteByte tag
    writeSized output (Encoding.UTF8.GetBytes name)
    writeSized output value

let rec private writeValue output name value =
    let text tag (value: string) =
        writeRaw output tag name (Encoding.UTF8.GetBytes value)

    match value with
    | Integer value -> writeRaw output 0x21uy name (int32 value)
    | Boolean value -> writeRaw output 0x22uy name [| Convert.ToByte value |]
    | Enum value -> writeRaw output 0x23uy name (int32 value)
    | Dpi value -> writeRaw output 0x32uy name [| yield! int32 value; yield! int32 value; 3uy |]
    | Range(lowest, highest) -> writeRaw output 0x33uy name [| yield! int32 lowest; yield! int32 highest |]
    | Text value -> text 0x41uy value
    | Name value -> text 0x42uy value
    | Keyword value -> text 0x44uy value
    | Uri value -> text 0x45uy value
    | Charset value -> text 0x47uy value
    | Language value -> text 0x48uy value
    | MimeType value -> text 0x49uy value
    | Collection members ->
        writeRaw output 0x34uy name [||]

        for member', value in members do
            writeRaw output 0x4Auy "" (Encoding.UTF8.GetBytes member')
            writeValue output "" value

        writeRaw output 0x37uy "" [||]

let private writeAttribute output ((name, values): Attribute) =
    values
    |> List.iteri (fun index value -> writeValue output (if index = 0 then name else "") value)

let respond (request: Request) (status: int) (message: string option) (groups: (Group * Attribute list) list) =
    use output = new MemoryStream()
    let major, minor = request.Version
    output.Write(ReadOnlySpan [| major; minor; byte (status >>> 8); byte status; yield! int32 request.Id |])
    output.WriteByte 0x01uy
    writeAttribute output ("attributes-charset", [ Charset "utf-8" ])
    writeAttribute output ("attributes-natural-language", [ Language "en" ])

    message
    |> Option.iter (fun message -> writeAttribute output ("status-message", [ Text message ]))

    for group, attributes in groups do
        output.WriteByte(
            match group with
            | Group.Job -> 0x02uy
            | Group.Printer -> 0x04uy
        )

        attributes |> List.iter (writeAttribute output)

    output.WriteByte EndOfAttributes
    output.ToArray()
