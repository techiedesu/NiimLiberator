module NiimLiberator.Tray.Program

open System
open System.IO
open System.Net.Http
open Avalonia
open Microsoft.Extensions.Logging
open NiimLiberator
open Serilog
open Serilog.Events
open Serilog.Extensions.Logging
open TDesu.FSharp.Operators

let private createLogger () =
    LoggerConfiguration()
        .MinimumLevel.Information()
        .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
        .WriteTo.File(
            Path.Combine(Installation.logs, "niimliberator-.log"),
            rollingInterval = RollingInterval.Day,
            retainedFileCountLimit = 7,
            shared = true
        )
        .CreateLogger()

#nowarn 57 // Avalonia calls this option experimental.

/// The view has a title bar of its own; without this the window manager adds a second one.
let private x11 = X11PlatformOptions(EnableDrawnDecorations = true)

#warnon 57

/// Used by the installer while the program itself is not running.
let private addSystemPrinter (server: ServerHost) =
    task {
        match! Installation.systemPrinterExists () with
        | true -> return Ok()
        | false ->
            let config = Config.load Config.file

            match! server.Start config with
            | Error reason -> return Error reason
            | Ok() -> return! Installation.addSystemPrinter config
    }

[<EntryPoint; STAThread>]
let main args =
    use logger = createLogger ()

    let server = ServerHost(fun logging -> %logging.ClearProviders().AddSerilog(logger))

    /// Exit code 1 tells the installer that the system or the user refused.
    let finish (work: Threading.Tasks.Task<Result<unit, string>>) =
        match work.GetAwaiter().GetResult() with
        | Ok() -> 0
        | Error reason ->
            logger.Warning("System printer: {Reason}", reason)
            1

    try
        try
            match args with
            // The build starts it to see that nothing is missing.
            | [| "--version" |] ->
                printfn $"{Updates.current}"
                0
            | [| "--add-printer" |] -> finish (addSystemPrinter server)
            | [| "--remove-printer" |] -> finish (Installation.removeSystemPrinter ())
            | _ ->
                use instance = Installation.singleInstance ()

                if instance.IsFirst then
                    use client = new HttpClient(Timeout = Threading.Timeout.InfiniteTimeSpan)
                    use loggers = new SerilogLoggerFactory(logger)
                    let updater = Updates.Updater(client, loggers.CreateLogger "Updates")

                    let catalogue =
                        Rolls.Catalogue(client, Path.Combine(Config.directory, "rolls"), loggers.CreateLogger "Rolls")

                    AppBuilder
                        .Configure(fun () ->
                            App(
                                server,
                                updater,
                                catalogue,
                                instance,
                                Array.contains Installation.BackgroundArgument args,
                                loggers.CreateLogger "Window"
                            ))
                        .UsePlatformDetect()
                        .With(x11)
                        .StartWithClassicDesktopLifetime
                        [||]
                else
                    instance.ShowOther()
                    0
        with error ->
            logger.Fatal(error, "NiimLiberator stopped")
            1
    finally
        (server :> IAsyncDisposable).DisposeAsync().AsTask().GetAwaiter().GetResult()
