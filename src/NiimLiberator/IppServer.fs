namespace NiimLiberator

open System
open System.IO
open System.Threading
open System.Threading.Tasks
open Microsoft.AspNetCore.Builder
open Microsoft.AspNetCore.Http
open Microsoft.Extensions.DependencyInjection
open Microsoft.Extensions.Hosting
open Microsoft.Extensions.Logging
open TDesu.FSharp.Operators

type ServerState =
    { Printer: PrinterSnapshot
      Jobs: ActiveJob list }

/// The end of the system print queue: Windows and CUPS print without a vendor driver only to network printers,
/// so the application is one, on this computer alone.
///
/// There is no authentication. The server listens on 127.0.0.1, host filtering stops DNS rebinding, and a
/// web page cannot send `application/ipp` to another origin without a CORS permission nobody gets.
type IppServer private (app: WebApplication, service: PrintService, printer: IppPrinter) =
    static let contentType = "application/ipp"

    static let answer (printer: IppPrinter) (context: HttpContext) =
        task {
            if context.Request.ContentType <> contentType then
                context.Response.StatusCode <- StatusCodes.Status415UnsupportedMediaType
            else
                use body = new MemoryStream()
                do! context.Request.Body.CopyToAsync(body, context.RequestAborted)

                match Ipp.parse (body.ToArray()) with
                | None -> context.Response.StatusCode <- StatusCodes.Status400BadRequest
                | Some request ->
                    let response = printer.Handle(request, $"ipp://{context.Request.Host}/ipp/print")
                    context.Response.ContentType <- contentType
                    do! context.Response.Body.WriteAsync(response, context.RequestAborted)
        }
        :> Task

    /// Assembles the server without starting it.
    static member Create(builder: WebApplicationBuilder, config: Config, connect: unit -> Stream) =
        builder.Configuration["AllowedHosts"] <- "127.0.0.1;localhost"

        %builder.Services.Configure<HostOptions>(fun (options: HostOptions) ->
            options.ShutdownTimeout <- TimeSpan.FromSeconds 2.0)

        let app = builder.Build()
        let service = new PrintService(config, connect)

        let log =
            app.Services.GetRequiredService<ILoggerFactory>().CreateLogger "NiimLiberator"

        let printer = IppPrinter(config, service, log)
        // Windows offers this page in the properties of the printer.
        %app.MapGet("/", RequestDelegate(fun context -> context.Response.WriteAsync "NiimLiberator"))
        %app.MapPost("/ipp/print", RequestDelegate(answer printer))

        %app.Lifetime.ApplicationStarted.Register(fun () ->
            service.KeepAwake app.Lifetime.ApplicationStopping |> ignore)

        new IppServer(app, service, printer)

    /// Fails with `IOException` when the port is taken.
    static member Start(config: Config, connect, configureLogging: ILoggingBuilder -> unit) : Task<IppServer> =
        task {
            let builder = WebApplication.CreateBuilder()
            configureLogging builder.Logging
            let server: IppServer = IppServer.Create(builder, config, connect)
            server.App.Urls.Clear()
            server.App.Urls.Add $"http://127.0.0.1:{config.IppPort}"

            try
                do! server.App.StartAsync()
                return server
            with _ ->
                do! (server :> IAsyncDisposable).DisposeAsync()

                return
                    raise (
                        IOException
                            $"Port {config.IppPort} is used by another program. Choose another one in the settings."
                    )
        }

    member _.App: WebApplication = app

    member _.State =
        { Printer = service.Snapshot
          Jobs = printer.ActiveJobs }

    /// Asks the printer; what comes of it, good or bad, is in `State`.
    member _.Refresh(cancellation: CancellationToken) : Task<unit> =
        task {
            try
                let! _ = service.Status cancellation
                ()
            with :? PrinterException ->
                ()
        }

    member _.Print(label: Bitmap) : Task<unit> =
        service.PrintPages([ label ], false, ignore, CancellationToken.None)

    /// `false` when there is no such unfinished job.
    member _.Cancel(job: int) = printer.Cancel job

    interface IAsyncDisposable with
        member _.DisposeAsync() =
            task {
                do! app.StopAsync()
                do! app.DisposeAsync()
                (service :> IDisposable).Dispose()
            }
            |> ValueTask
