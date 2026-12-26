/// Looks up the loaded roll in the public catalogue of Niimbot: its name and what the label looks like.
///
/// Only the barcode of the product is sent, which is the same for all rolls of a kind. The answer is
/// kept on disk. Without a connection there is just no name and no picture.
module NiimLiberator.Tray.Rolls

open System
open System.IO
open System.Net.Http
open System.Text
open System.Text.Json
open System.Threading
open System.Threading.Tasks
open Microsoft.Extensions.Logging
open NiimLiberator.Tray.Updates

type Roll =
    {
        Name: string
        /// File with the empty label as it looks before printing.
        Picture: string option
    }

[<Literal>]
let private Address =
    "https://print.niimbot.com/api/template/getCloudTemplateByOneCode"

[<Literal>]
let private MaxAnswer = 5_000_000L

[<return: Struct>]
let private (|Niimbot|_|) (text: string) =
    match Uri.TryCreate(text, UriKind.Absolute) with
    | true, address when address.Scheme = Uri.UriSchemeHttps && address.Host.EndsWith ".niimbot.com" ->
        ValueSome address
    | _ -> ValueNone

/// Reads the answer of the catalogue: the English name and the address of the picture. `None` when
/// the catalogue does not know the roll.
let parse (answer: string) =
    use json = JsonDocument.Parse answer

    match json.RootElement.TryGetProperty "data" with
    | true, data when data.ValueKind = JsonValueKind.Object ->
        data.GetProperty("labelNames").EnumerateArray()
        |> Seq.tryPick (fun name ->
            match name?languageCode, name?name with
            | "en", text when text <> "" -> Some text
            | _ -> None)
        |> Option.map (fun name ->
            // Rolls with several designs have one address for each, separated by commas.
            match data?backgroundImage.Split(',')[0] with
            | Niimbot address -> name, Some address
            | _ -> name, None)
    | _ -> None

type Catalogue(client: HttpClient, directory: string, log: ILogger) =
    let timeout = TimeSpan.FromSeconds 20.0

    let send (request: HttpRequestMessage) cancellation =
        task {
            use! response =
                client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation)

            let content = response.EnsureSuccessStatusCode().Content
            do! content.LoadIntoBufferAsync(MaxAnswer, cancellation)
            return! content.ReadAsByteArrayAsync cancellation
        }

    /// Never fails: whatever goes wrong, the roll is just unknown.
    member _.Find(barcode: string) : Task<Roll option> =
        task {
            try
                // The barcode comes from a tag and becomes the name of a file.
                if barcode = "" || not (Seq.forall Char.IsAsciiDigit barcode) then
                    return None
                else
                    let name = Path.Combine(directory, barcode + ".txt")
                    let picture = Path.Combine(directory, barcode + ".png")

                    let known () =
                        { Name = File.ReadAllText name
                          Picture = if File.Exists picture then Some picture else None }

                    if File.Exists name then
                        return Some(known ())
                    else
                        use limit = new CancellationTokenSource(timeout)
                        use request = new HttpRequestMessage(HttpMethod.Post, Address)
                        // The catalogue refuses requests without it.
                        request.Headers.Add("niimbot-user-agent", "AppVersionName/999.0.0")

                        request.Content <-
                            new StringContent(
                                JsonSerializer.Serialize {| oneCode = barcode |},
                                Encoding.UTF8,
                                "application/json"
                            )

                        let! answer = send request limit.Token

                        match parse (Encoding.UTF8.GetString answer) with
                        | None -> return None
                        | Some(title, address) ->
                            Directory.CreateDirectory directory |> ignore

                            match address with
                            | Some address ->
                                use request = new HttpRequestMessage(HttpMethod.Get, address)
                                let! image = send request limit.Token
                                File.WriteAllBytes(picture, image)
                            | None -> ()

                            // Written last: it tells that the roll is complete.
                            File.WriteAllText(name, title)
                            return Some(known ())
            with error ->
                log.LogInformation("Could not look up the roll: {Reason}", error.Message)
                return None
        }
