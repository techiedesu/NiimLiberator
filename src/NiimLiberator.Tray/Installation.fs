/// What surrounds the program on this computer: autostart, logs, and the Windows printer.
module NiimLiberator.Tray.Installation

open System
open System.Diagnostics
open System.IO
open System.Text
open System.Threading
open System.Threading.Tasks
open Microsoft.Win32
open NiimLiberator

[<Literal>]
let PrinterName = "Niimbot B21 Pro"

/// Starts without showing the window.
[<Literal>]
let BackgroundArgument = "--background"

[<Literal>]
let private RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run"

[<Literal>]
let private RunEntry = "NiimLiberator"

let logs = Path.Combine(Config.directory, "logs")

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

let windowsPrinterExists () : Task<bool> =
    task {
        let! found = powershell false $"Get-Printer -Name '{PrinterName}' | Out-Null"
        return found.IsOk
    }

/// Windows asks the printer what it can do, so the server must be running. It also remembers the answer:
/// a changed printer has to be added anew.
let addWindowsPrinter (config: Config) =
    task {
        let! exists = windowsPrinterExists ()

        let remove =
            if exists then
                $"Remove-Printer -Name '{PrinterName}'; "
            else
                ""

        let address = $"http://127.0.0.1:{config.IppPort}/ipp/print"
        return! powershell true $"{remove}Add-Printer -Name '{PrinterName}' -IppURL '{address}'"
    }

let removeWindowsPrinter () =
    task {
        match! windowsPrinterExists () with
        | false -> return Ok()
        | true -> return! powershell true $"Remove-Printer -Name '{PrinterName}'"
    }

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
type SingleInstance() =
    let mutable first = false

    let signal =
        new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\NiimLiberator.Tray", &first)

    member _.IsFirst = first
    member _.ShowOther() = signal.Set() |> ignore

    member _.OnShow(action: unit -> unit) =
        ThreadPool.RegisterWaitForSingleObject(signal, (fun _ _ -> action ()), null, Timeout.Infinite, false)
        |> ignore

    interface IDisposable with
        member _.Dispose() = signal.Dispose()
