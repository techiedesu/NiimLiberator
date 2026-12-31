/// What surrounds the program on this computer: autostart, logs, and the printer of the system.
module NiimLiberator.Tray.Installation

open System
open System.Diagnostics
open System.IO
open System.Net.Sockets
open System.Text
open System.Threading
open System.Threading.Tasks
open Microsoft.Win32
open NiimLiberator
open TDesu.FSharp
open TDesu.FSharp.Operators

[<Literal>]
let PrinterName = "Niimbot B21 Pro"

/// Starts without showing the window.
[<Literal>]
let BackgroundArgument = "--background"

let logs = Path.Combine(Config.directory, "logs")

module private Windows =
    [<Literal>]
    let private RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run"

    [<Literal>]
    let private RunEntry = "NiimLiberator"

    let startsAtLogon () =
        use run = Registry.CurrentUser.OpenSubKey RunKey
        not (isNull run) && not (isNull (run.GetValue RunEntry))

    let setStartsAtLogon enabled =
        use run = Registry.CurrentUser.CreateSubKey RunKey

        if enabled then
            run.SetValue(RunEntry, $"\"{Environment.ProcessPath}\" {BackgroundArgument}")
        else
            run.DeleteValue(RunEntry, false)

    /// Runs a script; the error is its message. An elevated process has no output to read, so the message
    /// comes back in a file.
    let private powershell elevated (script: string) : Task<Result<unit, string>> =
        task {
            let report = Path.GetTempFileName()

            let guarded =
                $"$ProgressPreference = 'SilentlyContinue'; $ErrorActionPreference = 'Stop'
try {{ {script} }} catch {{ [IO.File]::WriteAllText('{report}', \"$_\"); exit 1 }}"

            let encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes guarded)

            let start =
                ProcessStartInfo(
                    "powershell.exe",
                    $"-NoProfile -EncodedCommand {encoded}",
                    UseShellExecute = elevated,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    CreateNoWindow = true
                )

            if elevated then
                start.Verb <- "runas"

            try
                try
                    use running = Process.Start start
                    do! running.WaitForExitAsync()

                    return
                        if running.ExitCode = 0 then
                            Ok()
                        else
                            Error(File.ReadAllText report)
                with :? ComponentModel.Win32Exception as error ->
                    // The user has said no to the administrator prompt.
                    return Error error.Message
            finally
                File.Delete report
        }

    let printerExists () : Task<bool> =
        task {
            let! found = powershell false $"Get-Printer -Name '{PrinterName}' | Out-Null"
            return found.IsOk
        }

    /// Windows asks the printer what it can do, so the server must be running. It also remembers the answer:
    /// a changed printer has to be added anew.
    let addPrinter (config: Config) =
        task {
            let! exists = printerExists ()

            let remove =
                if exists then
                    $"Remove-Printer -Name '{PrinterName}'; "
                else
                    ""

            let address = $"http://127.0.0.1:{config.IppPort}/ipp/print"
            return! powershell true $"{remove}Add-Printer -Name '{PrinterName}' -IppURL '{address}'"
        }

    let removePrinter () =
        task {
            match! printerExists () with
            | false -> return Ok()
            | true -> return! powershell true $"Remove-Printer -Name '{PrinterName}'"
        }

module private Linux =
    /// CUPS allows no spaces here; programs show `PrinterName` beside it.
    [<Literal>]
    let private Queue = "Niimbot_B21_Pro"

    let private autostart =
        Path.Combine(
            Environment.GetFolderPath Environment.SpecialFolder.ApplicationData,
            "autostart",
            "niimliberator.desktop"
        )

    /// Desktops switch an entry off with `Hidden` instead of deleting it.
    let startsAtLogon () =
        File.Exists autostart
        && not (File.ReadAllLines autostart |> Array.contains "Hidden=true")

    /// The rules of the Desktop Entry Specification for an argument in quotes.
    let private quote (argument: string) =
        let escaped =
            argument
            |> String.collect (function
                | '"'
                | '`'
                | '$'
                | '\\' as symbol -> $@"\{symbol}"
                | '%' -> "%%"
                | symbol -> string symbol)

        // The value of a key has escapes of its own.
        let escaped = escaped.Replace(@"\", @"\\")
        $"\"{escaped}\""

    /// A distribution starts the program with a script, which names itself here: the program alone would not
    /// find .NET, and its directory may change with every version.
    let private program =
        Environment.GetEnvironmentVariable "NIIMLIBERATOR_LAUNCHER"
        |> Option.ofString
        |> Option.defaultValue Environment.ProcessPath

    let setStartsAtLogon enabled =
        if enabled then
            %Directory.CreateDirectory(Path.GetDirectoryName autostart)

            File.WriteAllLines(
                autostart,
                [ "[Desktop Entry]"
                  "Type=Application"
                  "Name=NiimLiberator"
                  "Icon=niimliberator"
                  $"Exec={quote program} {BackgroundArgument}" ]
            )
        else
            File.Delete autostart

    /// Runs a program; the error is what it has written to stderr.
    let private run (program: string) (arguments: string list) : Task<Result<unit, string>> =
        task {
            let start =
                ProcessStartInfo(program, arguments, RedirectStandardOutput = true, RedirectStandardError = true)

            try
                use running = Process.Start start
                let output = running.StandardOutput.ReadToEndAsync()
                let! errors = running.StandardError.ReadToEndAsync()
                let! _ = output
                do! running.WaitForExitAsync()

                return
                    if running.ExitCode = 0 then
                        Ok()
                    else
                        match errors.Trim() with
                        | "" -> Error $"{program} failed with exit code {running.ExitCode}."
                        | errors -> Error errors
            with :? ComponentModel.Win32Exception ->
                return Error $"{program} is not installed."
        }

    /// polkit asks the user for the password.
    let private lpadmin arguments = run "pkexec" ("lpadmin" :: arguments)

    let printerExists () : Task<bool> =
        task {
            let! found = run "lpstat" [ "-v"; Queue ]
            return found.IsOk
        }

    /// CUPS asks the printer what it can do, so the server must be running. It also remembers the answer:
    /// a changed printer has to be added anew, which replaces the old one.
    let addPrinter (config: Config) =
        lpadmin
            [ "-p"
              Queue
              "-D"
              PrinterName
              "-v"
              $"ipp://127.0.0.1:{config.IppPort}/ipp/print"
              "-m"
              "everywhere"
              // A document that cannot be printed must not stop the queue for the ones after it.
              "-o"
              "printer-error-policy=abort-job"
              "-E" ]

    let removePrinter () =
        task {
            match! printerExists () with
            | false -> return Ok()
            | true -> return! lpadmin [ "-x"; Queue ]
        }

let private onWindows = OperatingSystem.IsWindows()

let startsAtLogon () =
    if onWindows then
        Windows.startsAtLogon ()
    else
        Linux.startsAtLogon ()

let setStartsAtLogon enabled =
    if onWindows then
        Windows.setStartsAtLogon enabled
    else
        Linux.setStartsAtLogon enabled

let systemPrinterExists () =
    if onWindows then
        Windows.printerExists ()
    else
        Linux.printerExists ()

/// The server must be running.
let addSystemPrinter (config: Config) =
    if onWindows then
        Windows.addPrinter config
    else
        Linux.addPrinter config

let removeSystemPrinter () =
    if onWindows then
        Windows.removePrinter ()
    else
        Linux.removePrinter ()

let openPage (address: string) =
    use _ = Process.Start(ProcessStartInfo(address, UseShellExecute = true))
    ()

/// Opens a text in the editor of the user.
let openText (name: string) (text: string) =
    let directory = Path.Combine(Path.GetTempPath(), "NiimLiberator")
    Directory.CreateDirectory directory |> ignore
    let file = Path.Combine(directory, $"{name}.txt")
    File.WriteAllText(file, text)
    openPage file

let openLogs () =
    Directory.CreateDirectory logs |> ignore
    use _ = Process.Start(ProcessStartInfo(logs, UseShellExecute = true))
    ()

/// Lets a second start of the program show the window of the first one.
[<AbstractClass>]
type SingleInstance() =
    abstract IsFirst: bool
    abstract ShowOther: unit -> unit
    abstract OnShow: (unit -> unit) -> unit
    abstract Dispose: unit -> unit

    interface IDisposable with
        member this.Dispose() = this.Dispose()

type private WindowsInstance() =
    inherit SingleInstance()
    let mutable first = false

    let signal =
        new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\NiimLiberator.Tray", &first)

    override _.IsFirst = first
    override _.ShowOther() = signal.Set() |> ignore

    override _.OnShow action =
        ThreadPool.RegisterWaitForSingleObject(signal, (fun _ _ -> action ()), null, Timeout.Infinite, false)
        |> ignore

    override _.Dispose() = signal.Dispose()

/// Linux has no named events. An abstract socket does the same: only one process can have the name, and it
/// is free again as soon as that process is gone, even after a crash. To connect is to ask for the window.
type private LinuxInstance() =
    inherit SingleInstance()

    let address =
        UnixDomainSocketEndPoint $"\000NiimLiberator.Tray.{Environment.UserName}"

    let create () =
        new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified)

    let listener = create ()

    let first =
        try
            listener.Bind address
            listener.Listen()
            true
        with :? SocketException as error when error.SocketErrorCode = SocketError.AddressAlreadyInUse ->
            false

    override _.IsFirst = first

    override _.ShowOther() =
        use caller = create ()
        caller.Connect address

    override _.OnShow action =
        task {
            try
                while true do
                    use! _ = listener.AcceptAsync()
                    action ()
            with
            | :? SocketException
            | :? ObjectDisposedException -> () // The program is closing.
        }
        |> ignore

    override _.Dispose() = listener.Dispose()

let singleInstance () : SingleInstance =
    if onWindows then
        new WindowsInstance()
    else
        new LinuxInstance()
