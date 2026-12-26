module NiimLiberator.Tray.Tests.UpdateTests

open System
open System.IO
open System.Net
open System.Net.Http
open System.Security.Cryptography
open System.Threading.Tasks
open Microsoft.Extensions.Logging.Abstractions
open NiimLiberator.Tray
open NiimLiberator.Tray.Updates
open NUnit.Framework

type private Web(answer: unit -> HttpResponseMessage) =
    inherit HttpMessageHandler()
    override _.SendAsync(_, _) = task { return answer () }

let private updater answer =
    Updater(new HttpClient(new Web(answer)), NullLogger.Instance)

let private reply (status: HttpStatusCode) (body: string) () =
    new HttpResponseMessage(status, Content = new StringContent(body))

let private release (tag: string) (asset: string) (notes: string) =
    $$"""{"tag_name":"{{tag}}","draft":false,"prerelease":false,"body":"{{notes}}",
    "html_url":"https://github.com/techiedesu/NiimLiberator/releases/tag/{{tag}}",
    "assets":[{"name":"NiimLiberator-Portable-9.9.9.exe","browser_download_url":"https://github.com/p.exe","digest":"sha256:00"},
    {{asset}}]}"""

let private list releases = $"""[{String.concat "," releases}]"""

let private setup (address: string) (digest: string) =
    $$"""{"name":"NiimLiberator-Setup-9.9.9.exe","browser_download_url":"{{address}}","digest":{{digest}}}"""

let private good = setup "https://github.com/s.exe" "\"sha256:ab\""

[<TestCase("v0.1.1", true)>]
[<TestCase("v0.2.0", true)>]
[<TestCase("v0.10.0", true)>]
[<TestCase("v0.1.0", false)>]
[<TestCase("v0.0.9", false)>]
[<TestCase("nightly", false)>]
let ``offers only a newer version`` (tag: string, offered: bool) =
    let found = parse (Version(0, 1, 0)) (list [ release tag good "" ])
    Assert.That(found.IsSome, same offered)

[<Test>]
let ``takes the installer only from GitHub and with a checksum`` () =
    let installer asset =
        (parse (Version(0, 1, 0)) (list [ release "v9.9.9" asset "" ])).Value.Installer

    Assert.That((installer good).Value.Sha256, same "ab")
    Assert.That(installer (setup "https://evil.example/s.exe" "\"sha256:ab\""), same None)
    Assert.That(installer (setup "http://github.com/s.exe" "\"sha256:ab\""), same None)
    Assert.That(installer (setup "https://github.com/s.exe" "null"), same None)

[<Test>]
let ``tells everything that is new since the running version`` () =
    let found =
        [ release "v0.1.1" good "### Fixed\\r\\n- Old `bug`"
          release "v0.1.3" good "Intro\\n### Added\\n- **Shift**\\n- Notes\\n### Removed\\n- Fax"
          release "v0.1.0" good "### Added\\n- Known already"
          (release "v0.2.0" good "### Added\\n- Not ready").Replace("\"prerelease\":false", "\"prerelease\":true") ]
        |> list
        |> parse (Version(0, 1, 0))

    let expected =
        [ { Kind = "Added"; Text = "Shift" }
          { Kind = "Added"; Text = "Notes" }
          { Kind = "Removed"; Text = "Fax" }
          { Kind = "Fixed"; Text = "Old bug" } ]

    Assert.That(found.Value.Version, same (Version(0, 1, 3)))
    Assert.That(found.Value.Changes, same expected)

[<Test>]
let ``a check never fails, whatever happens`` () =
    let answers: (unit -> HttpResponseMessage) list =
        [ fun () -> raise (HttpRequestException "No such host is known.")
          fun () -> raise (TaskCanceledException())
          fun () -> raise (IOException "The connection was reset.")
          reply HttpStatusCode.NotFound "{}"
          reply HttpStatusCode.Forbidden """{"message":"API rate limit exceeded"}"""
          reply HttpStatusCode.OK "<html>Sign in to the Wi-Fi</html>"
          reply HttpStatusCode.OK ""
          reply HttpStatusCode.OK "[]"
          reply HttpStatusCode.OK "{}"
          reply HttpStatusCode.OK """[{"tag_name":5,"html_url":null,"assets":7}]""" ]

    task {
        for answer in answers do
            let! found = (updater answer).Find()
            Assert.That(found, same None)
    }

[<Test>]
let ``only an intact installer is kept`` () =
    let content = "installer"
    let hash = Convert.ToHexString(SHA256.HashData(Text.Encoding.UTF8.GetBytes content))

    let download answer hash =
        (updater answer).Download
            { Address = Uri "https://github.com/s.exe"
              Sha256 = hash }

    task {
        match! download (reply HttpStatusCode.OK content) (hash.ToLowerInvariant()) with
        | Error reason -> Assert.Fail reason
        | Ok file ->
            Assert.That(File.ReadAllText file, same content)
            Directory.Delete(Path.GetDirectoryName file, true)

        let! damaged = download (reply HttpStatusCode.OK "something else") hash
        Assert.That(damaged.IsError)
        let! offline = download (fun () -> raise (HttpRequestException "offline")) hash
        Assert.That(offline.IsError)
        let! missing = download (reply HttpStatusCode.NotFound "") hash
        Assert.That(missing.IsError)
    }
