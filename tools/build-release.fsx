// Builds what a release consists of, for the system it runs on. Needs the .NET SDK.
//
// Windows: artifacts/NiimLiberator-Setup-<version>.exe and artifacts/NiimLiberator-Portable-<version>.exe
// Linux:   artifacts/NiimLiberator-Linux-x64-<version>.tar.gz
//
//     dotnet fsi tools/build-release.fsx            # version from Directory.Build.props
//     dotnet fsi tools/build-release.fsx 1.2.3
//
// Inno Setup is taken from a pinned NuGet package and is not installed on the computer.

open System
open System.Diagnostics
open System.IO
open System.IO.Compression
open System.Net.Http
open System.Security.Cryptography
open System.Xml.Linq

let innoVersion = "7.1.1"
let innoSha256 = "116CC1548C861F2F9BB9AEF9B3017ED834E49804B6435853A8B6BA2E8F76BA67"

let root = Path.GetFullPath(Path.Combine(__SOURCE_DIRECTORY__, ".."))
let artifacts = Path.Combine(root, "artifacts")

let run (program: string) (arguments: string list) =
    use running = Process.Start(program, arguments)
    running.WaitForExit()

    if running.ExitCode <> 0 then
        failwith $"{Path.GetFileName program} failed with exit code {running.ExitCode}."

// Avalonia reports every build to its authors otherwise.
Environment.SetEnvironmentVariable("AVALONIA_TELEMETRY_OPTOUT", "1")

let version =
    match fsi.CommandLineArgs |> Array.skip 1 with
    | [||] ->
        let props = XDocument.Load(Path.Combine(root, "Directory.Build.props"))
        props.Descendants "Version" |> Seq.head |> _.Value
    | [| version |] -> version
    | _ -> failwith "Usage: dotnet fsi tools/build-release.fsx [version]"

let compiler () =
    let directory = Path.Combine(artifacts, $"innosetup-{innoVersion}")
    let compiler = Path.Combine(directory, "tools", "ISCC.exe")

    if not (File.Exists compiler) then
        use client = new HttpClient()

        let url =
            $"https://api.nuget.org/v3-flatcontainer/tools.innosetup/{innoVersion}/tools.innosetup.{innoVersion}.nupkg"

        let package = client.GetByteArrayAsync(url).GetAwaiter().GetResult()

        if Convert.ToHexString(SHA256.HashData package) <> innoSha256 then
            failwith "The Inno Setup package does not match its pinned checksum."

        use archive = new ZipArchive(new MemoryStream(package))
        archive.ExtractToDirectory(directory, overwriteFiles = true)

    compiler

let staging = Path.Combine(artifacts, "app")
let portable = Path.Combine(artifacts, "portable")
let build = Path.Combine(artifacts, "build")

for directory in [ staging; portable; build ] do
    if Directory.Exists directory then
        Directory.Delete(directory, true)

/// Self-contained, so that no .NET has to be installed.
///
/// Built in a directory of its own: an incremental build with another version keeps the old library,
/// and the program then cannot start.
let publish runtime output options =
    run
        "dotnet"
        ([ "publish"
           Path.Combine(root, "src", "NiimLiberator.Tray")
           "-c"
           "Release"
           "-r"
           runtime
           "--self-contained"
           "true"
           "-p:DebugType=none"
           $"-p:Version={version}"
           "--artifacts-path"
           build
           "-o"
           output ]
         @ options)

    // Fails the build if the program cannot even start.
    let extension = if OperatingSystem.IsWindows() then ".exe" else ""
    run (Path.Combine(output, $"NiimLiberator.Tray{extension}")) [ "--version" ]

let publishPortable runtime =
    publish
        runtime
        portable
        [ "-p:PublishSingleFile=true"
          "-p:IncludeNativeLibrariesForSelfExtract=true"
          "-p:EnableCompressionInSingleFile=true" ]

if OperatingSystem.IsWindows() then
    publish "win-x64" staging []
    publishPortable "win-x64"

    File.Copy(
        Path.Combine(portable, "NiimLiberator.Tray.exe"),
        Path.Combine(artifacts, $"NiimLiberator-Portable-{version}.exe"),
        overwrite = true
    )

    run
        (compiler ())
        [ "/Qp"
          $"/DAppVersion={version}"
          $"/DStaging={staging}"
          $"/O{artifacts}"
          Path.Combine(root, "installer", "NiimLiberator.iss") ]
else
    publishPortable "linux-x64"

    run
        "tar"
        [ "-czf"
          Path.Combine(artifacts, $"NiimLiberator-Linux-x64-{version}.tar.gz")
          $"--transform=s|^|NiimLiberator-{version}/|"
          "-C"
          portable
          "NiimLiberator.Tray"
          "-C"
          Path.Combine(root, "installer", "linux")
          "install.sh"
          "niimliberator.desktop"
          "70-niimliberator.rules"
          "-C"
          Path.Combine(root, "docs", "images")
          "logo.svg"
          "-C"
          root
          "LICENSE" ]
