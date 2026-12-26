/// Looks for newer releases on GitHub and installs them when the user agrees.
///
/// Updating is a convenience: without a connection, or when GitHub answers something unexpected, the
/// reason goes to the log and the program works on.
module NiimLiberator.Tray.Updates

open System
open System.Diagnostics
open System.IO
open System.Net.Http
open System.Reflection
open System.Security.Cryptography
open System.Text.Json
open System.Threading
open System.Threading.Tasks
open Microsoft.Extensions.Logging

type Installer = { Address: Uri; Sha256: string }

/// One line of the changelog, for example `Added`, "Shift the print".
type Change = { Kind: string; Text: string }

type Update =
    {
        Version: Version
        Page: Uri
        /// Absent when the user has to download the new version by hand.
        Installer: Installer option
        /// Everything that is new since the running version, the latest release first.
        Changes: Change list
    }

[<Literal>]
let private Releases =
    "https://api.github.com/repos/techiedesu/NiimLiberator/releases?per_page=30"

/// Assemblies have four numbers, releases three.
let private threeNumbers (version: Version) =
    Version(version.Major, version.Minor, max 0 version.Build)

let current = Assembly.GetExecutingAssembly().GetName().Version |> threeNumbers

/// The installer leaves its uninstaller beside the program; the portable program is alone.
let private isInstalled () =
    File.Exists(Path.Combine(AppContext.BaseDirectory, "unins000.exe"))

[<return: Struct>]
let private (|GitHub|_|) (text: string) =
    match Uri.TryCreate(text, UriKind.Absolute) with
    | true, address when address.Scheme = Uri.UriSchemeHttps && address.Host = "github.com" -> ValueSome address
    | _ -> ValueNone

[<return: Struct>]
let private (|Release|_|) (tag: string) =
    match Version.TryParse(tag.TrimStart 'v') with
    | true, version -> ValueSome(threeNumbers version)
    | _ -> ValueNone

[<return: Struct>]
let private (|Sha256|_|) (digest: string) =
    match digest.Split ':' with
    | [| "sha256"; hash |] -> ValueSome hash
    | _ -> ValueNone

/// The field as text, empty when it is missing or null.
let private (?) (element: JsonElement) (name: string) =
    match element.TryGetProperty name with
    | true, value when value.ValueKind = JsonValueKind.String -> value.GetString()
    | _ -> ""

/// Reads the notes of a release: `### Added` and the like, each followed by a list.
let changes (notes: string) =
    let plain (text: string) =
        text.Replace("**", "").Replace("`", "").Trim()

    (("", []), notes.Split('\n', StringSplitOptions.TrimEntries))
    ||> Array.fold (fun (kind, found) line ->
        match line with
        | _ when line.StartsWith "### " -> plain line[4..], found
        | _ when line.StartsWith "- " && kind <> "" -> kind, { Kind = kind; Text = plain line[2..] } :: found
        | _ -> kind, found)
    |> snd
    |> List.rev

let private installer (release: JsonElement) =
    release.GetProperty("assets").EnumerateArray()
    |> Seq.tryPick (fun asset ->
        match asset?name, asset?browser_download_url, asset?digest with
        | name, GitHub address, Sha256 hash when name.StartsWith "NiimLiberator-Setup-" ->
            Some { Address = address; Sha256 = hash }
        | _ -> None)

/// Finds the newest of the releases. `None` when it is not newer than `current`.
let parse (current: Version) (releases: string) =
    use json = JsonDocument.Parse releases
    let is (name: string) (release: JsonElement) = release.GetProperty(name).GetBoolean()

    let newer =
        [ for release in json.RootElement.EnumerateArray() do
              if not (release |> is "draft" || release |> is "prerelease") then
                  match release?tag_name, release?html_url with
                  | Release version, GitHub page when version > current -> version, page, release
                  | _ -> () ]
        |> List.sortByDescending (fun (version, _, _) -> version)

    match newer with
    | [] -> None
    | (version, page, latest) :: _ ->
        Some
            { Version = version
              Page = page
              Installer = installer latest
              Changes = newer |> List.collect (fun (_, _, release) -> changes release?body) }

type Updater(client: HttpClient, log: ILogger) =
    /// Gives up sooner than the user would wonder; the next check comes in a few hours.
    let checkTimeout = TimeSpan.FromSeconds 20.0
    let downloadTimeout = TimeSpan.FromMinutes 15.0

    /// Never fails: whatever goes wrong, there is just no update.
    member _.Find() : Task<Update option> =
        task {
            try
                use timeout = new CancellationTokenSource(checkTimeout)
                use request = new HttpRequestMessage(HttpMethod.Get, Releases)
                request.Headers.Add("User-Agent", "NiimLiberator")
                request.Headers.Add("Accept", "application/vnd.github+json")
                use! response = client.SendAsync(request, timeout.Token)

                let! releases =
                    response.EnsureSuccessStatusCode().Content.ReadAsStringAsync timeout.Token

                return parse current releases
            with error ->
                log.LogInformation("Could not check for updates: {Reason}", error.Message)
                return None
        }

    /// Downloads the installer and checks it. Returns the path or the reason for the user.
    member _.Download(installer: Installer) : Task<Result<string, string>> =
        task {
            try
                let directory = Directory.CreateTempSubdirectory "NiimLiberator-"
                let file = Path.Combine(directory.FullName, "NiimLiberator-Setup.exe")

                try
                    use timeout = new CancellationTokenSource(downloadTimeout)

                    let! hash =
                        task {
                            use! response =
                                client.GetAsync(
                                    installer.Address,
                                    HttpCompletionOption.ResponseHeadersRead,
                                    timeout.Token
                                )

                            use! source =
                                response.EnsureSuccessStatusCode().Content.ReadAsStreamAsync timeout.Token

                            use target = File.Create file
                            do! source.CopyToAsync(target, timeout.Token)
                            target.Position <- 0L
                            return! SHA256.HashDataAsync(target, timeout.Token)
                        }

                    if Convert.ToHexString(hash).Equals(installer.Sha256, StringComparison.OrdinalIgnoreCase) then
                        return Ok file
                    else
                        directory.Delete true
                        log.LogWarning "The downloaded update does not match its checksum."
                        return Error "The downloaded update is damaged. Try again later."
                with error ->
                    directory.Delete true
                    log.LogWarning("Could not download the update: {Reason}", error.Message)
                    return Error "The update could not be downloaded. Check the internet connection and try again."
            with error ->
                log.LogWarning(error, "Could not store the update")
                return Error $"The update could not be stored: {error.Message}"
        }

    /// Starts the installer, which closes this program and starts the new one, or opens the download page.
    member this.Install(update: Update, atLogon: bool) : Task<Result<unit, string>> =
        task {
            let start (target: string) (arguments: string) =
                try
                    use _ = Process.Start(ProcessStartInfo(target, arguments, UseShellExecute = true))
                    Ok()
                with error ->
                    log.LogWarning(error, "Could not start {Target}", target)
                    Error $"Windows could not open {target}: {error.Message}"

            match update.Installer with
            | Some installer when isInstalled () ->
                match! this.Download installer with
                | Error reason -> return Error reason
                | Ok file ->
                    // The Windows printer is already there; autostart stays as the user has set it.
                    let tasks = if atLogon then "autostart" else ""
                    return start file $"/SILENT /NORESTART /TASKS=\"{tasks}\" /RUN=--updated"
            | _ -> return start (string update.Page) ""
        }
