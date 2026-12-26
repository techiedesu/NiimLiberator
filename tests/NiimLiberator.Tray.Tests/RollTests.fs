module NiimLiberator.Tray.Tests.RollTests

open System
open System.IO
open System.Net
open System.Net.Http
open System.Threading.Tasks
open Microsoft.Extensions.Logging.Abstractions
open NiimLiberator.Tray
open NiimLiberator.Tray.Rolls
open NUnit.Framework

type private Web(answer: HttpRequestMessage -> HttpResponseMessage) =
    inherit HttpMessageHandler()
    member val Requests = 0 with get, set

    override this.SendAsync(request, _) =
        task {
            this.Requests <- this.Requests + 1
            return answer request
        }

let private known (picture: string) =
    $$"""{"data":{"backgroundImage":"{{picture}}","labelNames":[{"languageCode":"zh-cn","name":"白色"},{"languageCode":"en","name":"T50*30-220White"}] } }"""

let private reply (body: string) =
    new HttpResponseMessage(HttpStatusCode.OK, Content = new StringContent(body))

let private withCatalogue answer (work: Web -> Catalogue -> string -> Task<unit>) =
    task {
        let directory = Directory.CreateTempSubdirectory "rolls-"

        try
            let web = new Web(answer)
            do! work web (Catalogue(new HttpClient(web), directory.FullName, NullLogger.Instance)) directory.FullName
        finally
            directory.Delete true
    }

[<Test>]
let ``asks once and remembers the roll`` () =
    withCatalogue
        (fun request ->
            if request.Method = HttpMethod.Post then
                known "https://oss-print.niimbot.com/a.png,https://oss-print.niimbot.com/b.png"
                |> reply
            else
                reply "picture")
        (fun web catalogue _ ->
            task {
                let! first = catalogue.Find "10262260"
                Assert.That(first.Value.Name, same "T50*30-220White")
                Assert.That(File.ReadAllText first.Value.Picture.Value, same "picture")
                let! second = catalogue.Find "10262260"
                Assert.That(second, same first)
                Assert.That(web.Requests, same 2)
            })

[<Test>]
let ``takes pictures only from Niimbot`` () =
    let picture address =
        parse (known address) |> Option.get |> snd

    Assert.That((picture "https://oss-print.niimbot.com/a.png").IsSome)
    Assert.That(picture "https://evil.example/a.png", same None)
    Assert.That(picture "https://evilniimbot.com/a.png", same None)
    Assert.That(picture "http://oss-print.niimbot.com/a.png", same None)
    Assert.That(picture "", same None)

[<Test>]
let ``a tag cannot choose a file`` () =
    withCatalogue (fun _ -> reply (known "")) (fun web catalogue _ ->
        task {
            for barcode in [ ""; "..\\config"; "1/2"; "C:1" ] do
                let! found = catalogue.Find barcode
                Assert.That(found, same None)

            Assert.That(web.Requests, same 0)
        })

[<Test>]
let ``an unknown roll or a failure leaves nothing behind`` () =
    let answers: (HttpRequestMessage -> HttpResponseMessage) list =
        [ fun _ -> raise (HttpRequestException "No such host is known.")
          fun _ -> raise (TaskCanceledException())
          fun _ -> new HttpResponseMessage(HttpStatusCode.Forbidden)
          fun _ -> reply """{"data":null}"""
          fun _ -> reply """{"data":{"labelNames":5}}"""
          fun _ -> reply "[]"
          fun _ -> reply "<html>Sign in to the Wi-Fi</html>" ]

    task {
        for answer in answers do
            do!
                withCatalogue answer (fun _ catalogue directory ->
                    task {
                        let! found = catalogue.Find "10262260"
                        Assert.That(found, same None)
                        Assert.That(Directory.GetFiles directory, Is.Empty)
                    })
    }
