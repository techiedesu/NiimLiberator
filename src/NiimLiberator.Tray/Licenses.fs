/// The software of others inside the application and its installer.
module NiimLiberator.Tray.Licenses

open System
open System.IO
open Avalonia.Platform

type Component =
    {
        Name: string
        License: string
        Purpose: string
        Page: string
        /// A picture in Assets/Logos.
        Logo: string option
        /// Files in Assets/Licenses.
        Texts: string list
        /// Licenses of what the software itself contains: thousands of lines, so they open in an editor.
        Notices: string list
        /// NuGet packages, each with everything below its name. A test compares them with the build.
        Packages: string list
    }

let components =
    [ { Name = ".NET and ASP.NET Core"
        License = "MIT"
        Purpose = "Runtime and local print server"
        Page = "https://dot.net"
        Logo = Some "dotnet"
        Texts = [ "dotnet" ]
        Notices = [ "dotnet-notices"; "aspnetcore-notices" ]
        Packages = [ "Microsoft"; "System"; "runtime" ] }
      { Name = "F#"
        License = "MIT"
        Purpose = "Language library"
        Page = "https://github.com/dotnet/fsharp"
        Logo = Some "fsharp"
        Texts = [ "fsharp" ]
        Notices = []
        Packages = [ "FSharp.Core" ] }
      { Name = "Avalonia"
        License = "MIT"
        Purpose = "Window and tray icon"
        Page = "https://avaloniaui.net"
        Logo = Some "avalonia"
        Texts = [ "avalonia" ]
        Notices = [ "avalonia-notices" ]
        Packages =
          [ "Avalonia"
            "Avalonia.BuildServices"
            "Avalonia.Desktop"
            "Avalonia.FreeDesktop"
            "Avalonia.HarfBuzz"
            "Avalonia.Native"
            "Avalonia.Remote.Protocol"
            "Avalonia.Skia"
            "Avalonia.Themes.Fluent"
            "Avalonia.Win32"
            "Avalonia.X11" ] }
      { Name = "Avalonia.FuncUI"
        License = "MIT"
        Purpose = "Describes the window in F#"
        Page = "https://github.com/fsprojects/Avalonia.FuncUI"
        Logo = Some "funcui"
        Texts = [ "funcui" ]
        Notices = []
        Packages = [ "Avalonia.FuncUI" ] }
      { Name = "Elmish"
        License = "Apache 2.0"
        Purpose = "State of the window"
        Page = "https://github.com/elmish/elmish"
        Logo = Some "elmish"
        Texts = [ "elmish"; "apache-2.0" ]
        Notices = []
        Packages = [ "Elmish" ] }
      { Name = "SkiaSharp and HarfBuzzSharp"
        License = "MIT"
        Purpose = "Drawing and text, with the libraries Skia and HarfBuzz"
        Page = "https://github.com/mono/SkiaSharp"
        Logo = Some "skiasharp"
        Texts = [ "skiasharp"; "skia" ]
        Notices = [ "skia-notices" ]
        Packages = [ "SkiaSharp"; "HarfBuzzSharp" ] }
      { Name = "ANGLE"
        License = "BSD 3-Clause"
        Purpose = "Drawing with the graphics card"
        Page = "https://chromium.googlesource.com/angle/angle"
        Logo = None
        Texts = [ "angle" ]
        Notices = []
        Packages = [ "Avalonia.Angle.Windows.Natives" ] }
      { Name = "MicroCom"
        License = "MIT"
        Purpose = "Calls to Windows"
        Page = "https://github.com/kekekeks/MicroCom"
        Logo = None
        Texts = [ "microcom" ]
        Notices = []
        Packages = [ "MicroCom.Runtime" ] }
      { Name = "Tmds.DBus"
        License = "MIT"
        Purpose = "Part of Avalonia for Linux"
        Page = "https://github.com/tmds/Tmds.DBus"
        Logo = Some "tmds-dbus"
        Texts = [ "tmds-dbus" ]
        Notices = []
        Packages = [ "Tmds.DBus.Protocol" ] }
      { Name = "Serilog"
        License = "Apache 2.0"
        Purpose = "Logs"
        Page = "https://serilog.net"
        Logo = Some "serilog"
        Texts = [ "apache-2.0" ]
        Notices = []
        Packages = [ "Serilog" ] }
      { Name = "TDesu.FSharp"
        License = "Unlicense"
        Purpose = "Helpers for F#"
        Page = "https://github.com/techiedesu/TDesu.FSharp"
        Logo = None
        Texts = [ "tdesu-fsharp" ]
        Notices = []
        Packages = [ "TDesu.FSharp" ] }
      { Name = "niimbluelib"
        License = "MIT"
        Purpose = "The print protocol follows it"
        Page = "https://github.com/MultiMote/niimbluelib"
        Logo = None
        Texts = [ "niimbluelib" ]
        Notices = []
        Packages = [] }
      { Name = "Inno Setup"
        License = "Inno Setup License"
        Purpose = "Installer"
        Page = "https://jrsoftware.org/isinfo.php"
        Logo = Some "inno-setup"
        Texts = [ "inno-setup" ]
        Notices = []
        Packages = [] } ]

let private read (name: string) =
    use reader =
        new StreamReader(AssetLoader.Open(Uri $"avares://NiimLiberator.Tray/Assets/Licenses/{name}.txt"))

    reader.ReadToEnd().Trim()

/// Paragraphs instead of lines of a fixed width, so that the window can break them where it likes.
/// A short line ends on purpose: it is a title or a copyright.
let reflow (text: string) =
    let paragraph (lines: string list) =
        let rec join (lines: string list) =
            match lines with
            | line :: next :: rest when line.Length > 50 && not (next.StartsWith "Copyright") ->
                match join (next :: rest) with
                | joined :: others -> $"{line} {joined}" :: others
                | [] -> [ line ]
            | line :: rest -> line :: join rest
            | [] -> []

        join lines |> String.concat "\n"

    text.Split "\n\n"
    |> Seq.map (fun part ->
        part.Split('\n', StringSplitOptions.TrimEntries ||| StringSplitOptions.RemoveEmptyEntries)
        |> List.ofArray
        |> paragraph)
    |> Seq.filter (fun part -> part <> "")
    |> String.concat "\n\n"

let text (part: Component) =
    part.Texts |> List.map (read >> reflow) |> String.concat "\n\n\n"

let notices (part: Component) =
    part.Notices |> List.map read |> String.concat "\n\n\n"
