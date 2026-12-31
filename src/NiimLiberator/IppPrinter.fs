namespace NiimLiberator

open System
open System.Collections.Concurrent
open System.Diagnostics
open System.Threading
open System.Threading.Tasks
open Microsoft.Extensions.Logging
open NiimLiberator.Ipp

[<RequireQualifiedAccess>]
module private Operation =
    [<Literal>]
    let PrintJob = 0x02

    [<Literal>]
    let ValidateJob = 0x04

    [<Literal>]
    let CreateJob = 0x05

    [<Literal>]
    let SendDocument = 0x06

    [<Literal>]
    let CancelJob = 0x08

    [<Literal>]
    let GetJobAttributes = 0x09

    [<Literal>]
    let GetJobs = 0x0A

    [<Literal>]
    let GetPrinterAttributes = 0x0B

[<RequireQualifiedAccess>]
module private Status =
    [<Literal>]
    let Ok = 0x0000

    [<Literal>]
    let NotPossible = 0x0404

    [<Literal>]
    let NotFound = 0x0406

    [<Literal>]
    let DocumentFormatError = 0x0411

    [<Literal>]
    let OperationNotSupported = 0x0501

    [<Literal>]
    let DeviceError = 0x0504

[<RequireQualifiedAccess>]
type private JobState =
    | Pending
    | Printing
    /// Waits until the user deals with the printer.
    | Stopped of PrinterException
    | Canceled
    | Aborted
    | Completed

    member this.IsFinished =
        match this with
        | Pending
        | Printing
        | Stopped _ -> false
        | Canceled
        | Aborted
        | Completed -> true

/// What the print dialog calls quality.
[<RequireQualifiedAccess>]
type private Quality =
    | Draft
    | Normal
    /// Shades of gray, meant for photos; text and QR codes are crisper without them.
    | High

type private Job =
    { Id: int
      Name: string
      Copies: int
      Quality: Quality
      Cancellation: CancellationTokenSource
      Printed: int
      Total: int
      State: JobState }

/// An unfinished job, for showing it to the user.
type ActiveJob =
    {
        Id: int
        Name: string
        Printed: int
        Total: int
        /// Why the job waits for the user; absent while it goes on.
        Waiting: PrinterProblem option
    }

/// Presents the printer to the operating system as an IPP Everywhere one, so that Windows prints to it
/// with its own class driver, and CUPS without any.
type IppPrinter(config: Config, service: PrintService, log: ILogger) =
    let started = Stopwatch.StartNew()
    let jobs = ConcurrentDictionary<int, Job>()
    let mutable lastJob = 0

    /// Finished jobs are kept only to answer questions about them.
    let keptJobs = 100

    /// Keeps the labels of different jobs from mixing.
    let turn = new SemaphoreSlim(1, 1)
    let retryDelay = TimeSpan.FromSeconds 2.0

    /// A forgotten job must not come out when the printer is switched on the next day.
    let patience = TimeSpan.FromMinutes 10.0

    let update (job: Job) =
        jobs[job.Id] <- job
        job

    let createJob (request: Request) =
        let id = Interlocked.Increment &lastJob
        jobs.TryRemove(id - keptJobs) |> ignore

        update
            { Id = id
              Name = request.Text "job-name" |> Option.defaultValue "Untitled"
              Copies =
                request.Integer "copies"
                |> Option.defaultValue 1
                |> max 1
                |> min PrintService.MaxCopies
              Quality =
                match request.Integer "print-quality" with
                | Some 3 -> Quality.Draft
                | Some 5 -> Quality.High
                | _ -> Quality.Normal
              Cancellation = new CancellationTokenSource()
              Printed = 0
              Total = 0
              State = JobState.Pending }

    let troubleKeyword (error: PrinterException) =
        match error.Trouble with
        | PrinterTrouble.CoverOpen -> "cover-open-error"
        | PrinterTrouble.OutOfLabels -> "media-empty-error"
        | PrinterTrouble.Unplugged
        | PrinterTrouble.PortBusy
        | PrinterTrouble.Silent
        | PrinterTrouble.Stalled
        | PrinterTrouble.Other -> "other-error"

    let cancel (job: Job) =
        // A job that has not got its document yet has nobody else to finish it.
        if job.State.IsPending then
            update { job with State = JobState.Canceled } |> ignore

        job.Cancellation.Cancel()

    let describeJob (address: string) (job: Job) =
        let state, reason =
            match job.State with
            | JobState.Pending -> 3, "job-incoming"
            | JobState.Printing -> 5, "job-printing"
            // Windows takes "processing-stopped" for a final error and never clears it.
            | JobState.Stopped _ -> 5, "printer-stopped"
            | JobState.Canceled -> 7, "job-canceled-by-user"
            | JobState.Aborted -> 8, "aborted-by-system"
            | JobState.Completed -> 9, "job-completed-successfully"

        Group.Job,
        [ "job-uri", [ Uri $"{address}/{job.Id}" ]
          "job-id", [ Integer job.Id ]
          "job-printer-uri", [ Uri address ]
          "job-name", [ Name job.Name ]
          "job-state", [ Enum state ]
          "job-state-reasons", [ Keyword reason ] ]

    /// The head is narrower than a 50 mm label; the rest of it cannot be printed on.
    let describeMedia (width, height) =
        let side =
            max 0 (int (ceil (float width * 100.0 - 576.0 / 300.0 * 2540.0) / 2.0) + 1)

        Collection
            [ "media-size", Collection [ "x-dimension", Integer(width * 100); "y-dimension", Integer(height * 100) ]
              "media-size-name", Keyword(IppPrinter.MediaName(width, height))
              "media-left-margin", Integer side
              "media-right-margin", Integer side
              "media-top-margin", Integer 0
              "media-bottom-margin", Integer 0
              "media-source", Keyword "main-roll"
              "media-type", Keyword "labels" ]

    let describeState () =
        let active =
            jobs.Values |> Seq.map _.State |> Seq.filter (_.IsFinished >> not) |> List.ofSeq

        let stopped =
            active
            |> List.tryPick (function
                | JobState.Stopped error -> Some error
                | _ -> None)

        [ yield!
              match stopped with
              | Some error ->
                  [ "printer-state", [ Enum 5 ]
                    "printer-state-reasons", [ Keyword(troubleKeyword error) ]
                    "printer-state-message", [ Text error.Message ] ]
              | None ->
                  [ "printer-state", [ Enum(if active |> List.exists _.IsPrinting then 4 else 3) ]
                    "printer-state-reasons", [ Keyword "none" ] ]
          "queued-job-count", [ Integer active.Length ] ]

    let describePrinter (address: string) =
        let sizes = config.Labels |> List.map (IppPrinter.MediaName >> Keyword)
        let media = config.Labels |> List.map describeMedia

        let margins =
            media
            |> List.collect (function
                | Collection members ->
                    members
                    |> List.choose (fun (name, value) -> if name = "media-left-margin" then Some value else None)
                | _ -> [])
            |> List.distinct

        Group.Printer,
        [ "printer-uri-supported", [ Uri address ]
          "uri-security-supported", [ Keyword "none" ]
          "uri-authentication-supported", [ Keyword "none" ]
          "printer-uuid", [ Uri "urn:uuid:6f0f7d0e-5b0b-4a57-9a52-1f3f0b21a785" ]
          "printer-name", [ Name "Niimbot B21 Pro" ]
          "printer-info", [ Text "Niimbot B21 Pro" ]
          "printer-make-and-model", [ Text "Niimbot B21 Pro" ]
          "printer-device-id", [ Text "MFG:NIIMBOT;MDL:B21 Pro;CMD:PWGRaster;" ]
          "printer-location", [ Text "USB" ]
          "printer-more-info", [ Uri(address.Replace("ipp://", "http://").Replace("/ipp/print", "/")) ]
          yield! describeState ()
          "printer-is-accepting-jobs", [ Boolean true ]
          "printer-up-time", [ Integer(int started.Elapsed.TotalSeconds + 1) ]
          "ipp-versions-supported", [ Keyword "1.1"; Keyword "2.0" ]
          "ipp-features-supported", [ Keyword "ipp-everywhere" ]
          "operations-supported",
          [ Enum Operation.PrintJob
            Enum Operation.ValidateJob
            Enum Operation.CreateJob
            Enum Operation.SendDocument
            Enum Operation.CancelJob
            Enum Operation.GetJobAttributes
            Enum Operation.GetJobs
            Enum Operation.GetPrinterAttributes ]
          "charset-configured", [ Charset "utf-8" ]
          "charset-supported", [ Charset "utf-8" ]
          "natural-language-configured", [ Language "en" ]
          "generated-natural-language-supported", [ Language "en" ]
          "compression-supported", [ Keyword "none" ]
          "pdl-override-supported", [ Keyword "attempted" ]
          "multiple-document-jobs-supported", [ Boolean false ]
          "document-format-default", [ MimeType "image/pwg-raster" ]
          "document-format-supported", [ MimeType "image/pwg-raster"; MimeType "application/octet-stream" ]
          "pwg-raster-document-resolution-supported", [ Dpi 300 ]
          "pwg-raster-document-type-supported", [ Keyword "sgray_8"; Keyword "srgb_8" ]
          "pwg-raster-document-sheet-back", [ Keyword "normal" ]
          "printer-resolution-default", [ Dpi 300 ]
          "printer-resolution-supported", [ Dpi 300 ]
          "color-supported", [ Boolean false ]
          "print-color-mode-default", [ Keyword "monochrome" ]
          "print-color-mode-supported", [ Keyword "monochrome" ]
          "print-quality-default", [ Enum 4 ]
          "print-quality-supported", [ Enum 3; Enum 4; Enum 5 ]
          "copies-default", [ Integer 1 ]
          "copies-supported", [ Range(1, PrintService.MaxCopies) ]
          "sides-default", [ Keyword "one-sided" ]
          "sides-supported", [ Keyword "one-sided" ]
          "orientation-requested-default", [ Enum 3 ]
          "orientation-requested-supported", [ Enum 3; Enum 4 ]
          "output-bin-default", [ Keyword "face-up" ]
          "output-bin-supported", [ Keyword "face-up" ]
          "job-creation-attributes-supported",
          [ Keyword "copies"
            Keyword "media"
            Keyword "media-col"
            Keyword "orientation-requested"
            Keyword "print-color-mode"
            Keyword "print-quality"
            Keyword "printer-resolution"
            Keyword "sides" ]
          "media-default", [ sizes.Head ]
          "media-supported", sizes
          "media-ready", sizes
          "media-col-default", [ media.Head ]
          "media-col-ready", media
          "media-col-database", media
          "media-col-supported",
          [ Keyword "media-size"
            Keyword "media-size-name"
            Keyword "media-left-margin"
            Keyword "media-right-margin"
            Keyword "media-top-margin"
            Keyword "media-bottom-margin"
            Keyword "media-source"
            Keyword "media-type" ]
          "media-size-supported",
          [ for width, height in config.Labels do
                Collection [ "x-dimension", Integer(width * 100); "y-dimension", Integer(height * 100) ] ]
          "media-left-margin-supported", margins
          "media-right-margin-supported", margins
          "media-top-margin-supported", [ Integer 0 ]
          "media-bottom-margin-supported", [ Integer 0 ]
          "media-source-supported", [ Keyword "main-roll" ]
          "media-type-supported", [ Keyword "labels" ] ]

    /// Prints in the background. While the printer is off, open, or empty the job waits, then goes on
    /// from the first label that has not come out.
    let run (job: Job) (labels: Bitmap list) =
        task {
            let cancellation = job.Cancellation.Token
            let mutable left = labels
            let mutable waiting = Stopwatch()

            let become state =
                update
                    { job with
                        State = state
                        Printed = job.Total - left.Length }
                |> ignore

            try
                do! turn.WaitAsync cancellation

                try
                    while not left.IsEmpty do
                        try
                            do!
                                service.PrintPages(
                                    left,
                                    (job.Quality = Quality.Draft),
                                    (fun () ->
                                        left <- left.Tail
                                        waiting.Reset()
                                        become JobState.Printing),
                                    cancellation
                                )
                        with :? PrinterException as error when
                            error.Trouble <> PrinterTrouble.Stalled && waiting.Elapsed < patience ->
                            if not waiting.IsRunning then
                                log.LogWarning("Job {Id} waits: {Reason}", job.Id, error.Message)
                                waiting.Start()

                            become (JobState.Stopped error)
                            do! Task.Delay(retryDelay, cancellation)
                finally
                    turn.Release() |> ignore

                log.LogInformation("Job {Id}: printed {Count} label(s)", job.Id, labels.Length)
                become JobState.Completed
            with
            | :? OperationCanceledException ->
                log.LogInformation("Job {Id} was cancelled", job.Id)
                become JobState.Canceled
            | error ->
                log.LogError(error, "Job {Id} failed", job.Id)
                become JobState.Aborted
        }

    let print (request: Request) address (job: Job) =
        let tone =
            match job.Quality with
            | Quality.Draft
            | Quality.Normal -> Tone.BlackAndWhite
            | Quality.High -> Tone.Grayscale

        match Raster.decode PrinterModel.B21Pro tone config.Threshold request.Document with
        | Error reason ->
            log.LogWarning("Job {Id} is rejected: {Reason}", job.Id, reason)
            let job = update { job with State = JobState.Aborted }
            respond request Status.DocumentFormatError (Some reason) [ describeJob address job ]
        | Ok pages ->
            let labels = List.replicate job.Copies pages |> List.concat

            let job =
                update
                    { job with
                        State = JobState.Printing
                        Total = labels.Length }

            Task.Run<unit>(fun () -> run job labels) |> ignore
            respond request Status.Ok None [ describeJob address job ]

    static member MediaName(width: int, height: int) =
        $"om_label-{width}x{height}mm_{width}x{height}mm"

    member _.ActiveJobs =
        [ for job in jobs.Values |> Seq.sortBy _.Id do
              if not job.State.IsFinished then
                  { ActiveJob.Id = job.Id
                    Name = job.Name
                    Printed = job.Printed
                    Total = job.Total
                    Waiting =
                      match job.State with
                      | JobState.Stopped error -> Some(PrinterProblem.Of error)
                      | _ -> None } ]

    /// `false` when there is no such unfinished job.
    member _.Cancel(id: int) =
        match jobs.TryGetValue id with
        | true, job when not job.State.IsFinished ->
            cancel job
            true
        | _ -> false

    /// `address` is the URI of the printer as the client sees it.
    member _.Handle(request: Request, address: string) : byte[] =
        log.LogDebug("IPP operation 0x{Operation:X2}", request.Operation)

        let reply status groups = respond request status None groups

        let withJob action =
            let id =
                request.Integer "job-id"
                |> Option.orElseWith (fun () ->
                    request.Text "job-uri"
                    |> Option.bind (fun uri ->
                        match Int32.TryParse(uri.Substring(uri.LastIndexOf '/' + 1)) with
                        | true, id -> Some id
                        | _ -> None))

            match id |> Option.map jobs.TryGetValue with
            | Some(true, job) -> action job
            | _ -> reply Status.NotFound []

        match request.Operation with
        | Operation.GetPrinterAttributes -> reply Status.Ok [ describePrinter address ]
        | Operation.ValidateJob -> reply Status.Ok []
        | Operation.PrintJob -> print request address (createJob request)
        | Operation.CreateJob -> reply Status.Ok [ describeJob address (createJob request) ]
        | Operation.SendDocument ->
            withJob (fun job ->
                if job.State.IsPending && request.Document.Length > 0 then
                    print request address job
                elif request.Document.Length = 0 then
                    // Closes a job whose document has already been sent.
                    reply Status.Ok [ describeJob address job ]
                else
                    reply Status.NotPossible [])
        | Operation.GetJobAttributes -> withJob (fun job -> reply Status.Ok [ describeJob address job ])
        | Operation.CancelJob ->
            withJob (fun job ->
                if job.State.IsFinished then
                    reply Status.NotPossible []
                else
                    cancel job
                    reply Status.Ok [])
        | Operation.GetJobs ->
            let finished = request.Text "which-jobs" = Some "completed"

            jobs.Values
            |> Seq.filter (fun job -> job.State.IsFinished = finished)
            |> Seq.sortBy _.Id
            |> Seq.map (describeJob address)
            |> List.ofSeq
            |> reply Status.Ok
        | _ -> reply Status.OperationNotSupported []
