// Publishes a release: pushes master, waits for CI, tags, waits for the release on GitHub, then updates
// the ebuilds in td-overlay.
//
//     dotnet fsi tools/release.fsx          # version from Directory.Build.props
//     dotnet fsi tools/release.fsx 1.2.3    # writes the version there and commits it first
//
// CHANGELOG.md must have a section for the version. Started again after a failure, it goes on where it
// stopped. The overlay is taken from TD_OVERLAY or from ../td-overlay and skipped when there is none.

open System
open System.Diagnostics
open System.IO
open System.Net
open System.Net.Http
open System.Text.Json
open System.Text.RegularExpressions
open System.Threading

let repository = "techiedesu/NiimLiberator"
let root = Path.GetFullPath(Path.Combine(__SOURCE_DIRECTORY__, ".."))

let overlay =
    match Environment.GetEnvironmentVariable "TD_OVERLAY" with
    | null
    | "" -> Path.GetFullPath(Path.Combine(root, "..", "td-overlay"))
    | directory -> directory

let fail (reason: string) : 'T =
    eprintfn $"error: {reason}"
    exit 1

let step (text: string) = printfn $"\n== {text}"

let run (directory: string) (program: string) (arguments: string list) =
    use running =
        Process.Start(ProcessStartInfo(program, arguments, WorkingDirectory = directory))

    running.WaitForExit()

    if running.ExitCode <> 0 then
        let line = String.concat " " arguments
        fail $"{program} {line} failed with exit code {running.ExitCode}."

let read (directory: string) (arguments: string list) =
    use running =
        Process.Start(ProcessStartInfo("git", arguments, WorkingDirectory = directory, RedirectStandardOutput = true))

    let output = running.StandardOutput.ReadToEnd().Trim()
    running.WaitForExit()

    if running.ExitCode <> 0 then
        let line = String.concat " " arguments
        fail $"git {line} failed with exit code {running.ExitCode}."

    output

/// A push must neither fail halfway nor take along unfinished work.
let requireReady directory (paths: string list) =
    if read directory [ "branch"; "--show-current" ] <> "master" then
        fail $"{directory} is not on master."

    if read directory ([ "status"; "--porcelain"; "--" ] @ paths) <> "" then
        fail $"{directory} has uncommitted changes."

    run directory "git" [ "fetch"; "--quiet"; "origin" ]

    if read directory [ "rev-list"; "--count"; "HEAD..origin/master" ] <> "0" then
        fail $"{directory} is behind origin/master."

let client = new HttpClient(Timeout = TimeSpan.FromSeconds 30.0)
client.DefaultRequestHeaders.Add("User-Agent", "NiimLiberator-release")

/// `None` when there is no such thing yet, or GitHub cannot be reached at the moment.
let ask (path: string) =
    try
        use response =
            client.GetAsync($"https://api.github.com/repos/{repository}/{path}").GetAwaiter().GetResult()

        match response.StatusCode with
        | HttpStatusCode.OK ->
            let text = response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
            Some(JsonDocument.Parse(text).RootElement)
        | HttpStatusCode.NotFound -> None
        | HttpStatusCode.Forbidden
        | HttpStatusCode.TooManyRequests -> fail "GitHub allows no more requests now. Start again in an hour."
        | status ->
            printfn $"GitHub answers {int status}, trying again"
            None
    with
    | :? HttpRequestException
    | :? OperationCanceledException -> None

/// `branch` is the name of the branch or of the tag that was pushed.
let waitForCi (sha: string) (branch: string) =
    let clock = Stopwatch.StartNew()

    let rec poll (last: string) =
        if clock.Elapsed > TimeSpan.FromMinutes 45.0 then
            fail "CI has not finished in 45 minutes."

        let found =
            ask $"actions/runs?head_sha={sha}&event=push"
            |> Option.bind (fun answer ->
                answer.GetProperty("workflow_runs").EnumerateArray()
                |> Seq.tryFind (fun run -> run.GetProperty("head_branch").GetString() = branch))

        let state =
            match found with
            | None -> "not started"
            | Some run -> run.GetProperty("status").GetString()

        if state <> last then
            printfn $"CI for {branch}: {state}"

        match found with
        | Some run when state = "completed" ->
            let conclusion = run.GetProperty("conclusion").GetString()

            if conclusion <> "success" then
                let page = run.GetProperty("html_url").GetString()
                fail $"CI for {branch}: {conclusion}. See {page}"
        | _ ->
            // Without a token GitHub answers 60 times an hour.
            Thread.Sleep(TimeSpan.FromSeconds 75.0)
            poll state

    poll ""

let props = Path.Combine(root, "Directory.Build.props")
let versionTag = Regex "<Version>(.+?)</Version>"

requireReady root []

let version =
    let current = versionTag.Match(File.ReadAllText props).Groups[1].Value

    match fsi.CommandLineArgs |> Array.skip 1 with
    | [||] -> current
    | [| wanted |] when Regex.IsMatch(wanted, @"^\d+\.\d+\.\d+$") -> wanted
    | _ -> fail "Usage: dotnet fsi tools/release.fsx [version]"

let tag = $"v{version}"

let hasNotes =
    File.ReadAllLines(Path.Combine(root, "CHANGELOG.md"))
    |> Array.skipWhile (fun line -> line.Trim() <> $"## {version}")
    |> Array.mapi (fun index line -> index, line)
    |> Array.takeWhile (fun (index, line) -> index = 0 || not (line.StartsWith "## "))
    |> Array.exists (fun (_, line) -> line.StartsWith "- ")

if not hasNotes then
    fail $"CHANGELOG.md says nothing about {version}."

let text = File.ReadAllText props

if versionTag.Match(text).Groups[1].Value <> version then
    File.WriteAllText(props, versionTag.Replace(text, $"<Version>{version}</Version>"))
    run root "git" [ "commit"; "--quiet"; "-m"; $"Version {version}"; "--"; "Directory.Build.props" ]

let tagged =
    read root [ "ls-remote"; "--tags"; "origin"; $"refs/tags/{tag}" ] <> ""

if tagged then
    printfn $"{tag} is on GitHub already."
    run root "git" [ "fetch"; "--quiet"; "origin"; "tag"; tag ]
else
    step $"master for {tag}"
    run root "git" [ "push"; "origin"; "master" ]
    waitForCi (read root [ "rev-parse"; "HEAD" ]) "master"

    step $"tag {tag}"

    if read root [ "tag"; "--list"; tag ] = "" then
        run root "git" [ "tag"; "-a"; tag; "-m"; $"NiimLiberator {version}" ]
    elif read root [ "rev-parse"; tag + "^{commit}" ] <> read root [ "rev-parse"; "HEAD" ] then
        fail $"{tag} exists here, but on another commit."

    run root "git" [ "push"; "origin"; tag ]

step $"release {tag}"
let released = ask $"releases/tags/{tag}"

if released.IsNone then
    waitForCi (read root [ "rev-parse"; tag + "^{commit}" ]) tag

match released |> Option.orElseWith (fun () -> ask $"releases/tags/{tag}") with
| None -> fail "CI is done, but there is no release."
| Some release ->
    for asset in release.GetProperty("assets").EnumerateArray() do
        let name = asset.GetProperty("name").GetString()
        printfn $"  {name}"

    let page = release.GetProperty("html_url").GetString()
    printfn $"{page}"

let prepare =
    Path.Combine(overlay, "scripts", "create-niimliberator-new-release.sh")

if not (File.Exists prepare) then
    printfn $"\nNo overlay in {overlay}, the ebuilds are left as they are."
else
    step $"ebuild in {overlay}"
    let package = "net-print/niimliberator"
    requireReady overlay [ package ]
    run overlay prepare [ version ]

    if read overlay [ "status"; "--porcelain"; "--"; package ] <> "" then
        run overlay "git" [ "add"; "--"; package ]
        run overlay "git" [ "commit"; "--quiet"; "-m"; $"Add niimliberator-{version}.ebuild"; "--"; package ]

    run overlay "git" [ "push"; "origin"; "master" ]

printfn $"\nNiimLiberator {version} is out."
