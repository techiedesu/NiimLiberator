namespace NiimLiberator

open System
open System.IO
open System.Threading
open System.Threading.Tasks

type PrinterProblem =
    { Trouble: PrinterTrouble
      Message: string }

    static member Of(error: PrinterException) =
        { Trouble = error.Trouble
          Message = error.Message }

/// What is known about the printer without asking it.
type PrinterSnapshot =
    {
        Status: PrinterStatus option
        ReadAt: DateTimeOffset option
        /// What went wrong the last time; absent after a success.
        Problem: PrinterProblem option
    }

/// Gives one caller at a time access to the printer. The port is held only while a job runs, so the
/// vendor's own application can use the printer in between.
type PrintService(config: Config, connect: unit -> Stream) =
    let gate = new SemaphoreSlim(1, 1)

    let mutable snapshot =
        { Status = None
          ReadAt = None
          Problem = None }

    let autoOff =
        match config.AutoOff with
        | AutoOff.Keep -> None
        | AutoOff.After15Minutes -> Some 1
        | AutoOff.After30Minutes -> Some 2
        | AutoOff.AfterHour -> Some 3
        | AutoOff.Never -> Some 4

    let remember (printer: PrinterClient) =
        let status = printer.Status()

        let status =
            match autoOff with
            | Some wanted when wanted <> status.AutoOff ->
                printer.SetAutoOff wanted
                { status with AutoOff = wanted }
            | _ -> status

        snapshot <-
            { Status = Some status
              ReadAt = Some DateTimeOffset.Now
              Problem = None }

        status

    /// Counts the labels that are left. They are already out, so a failure here must not fail the job.
    let rememberAfterPrinting printer =
        try
            remember printer |> ignore
        with
        | :? PrinterException
        | :? IOException
        | :? TimeoutException -> ()

    let withPrinter (cancellation: CancellationToken) (work: PrinterClient -> 'T) =
        task {
            do! gate.WaitAsync cancellation

            try
                // Serial I/O blocks, and a label takes seconds.
                return!
                    Task.Run(fun () ->
                        try
                            try
                                use stream = connect ()
                                work (PrinterClient stream)
                            with
                            | :? IOException
                            | :? TimeoutException
                            | :? UnauthorizedAccessException as error ->
                                raise (PrinterException("The connection to the printer was lost.", error))
                        with :? PrinterException as error ->
                            snapshot <-
                                { snapshot with
                                    Problem = Some(PrinterProblem.Of error) }

                            reraise ())
            finally
                gate.Release() |> ignore
        }

    static member MaxCopies = 100

    member _.Snapshot = snapshot

    member _.Status cancellation = withPrinter cancellation remember

    /// Prints labels one after another and reports each one that is out, so that a job interrupted by
    /// trouble with the printer can go on from the right place.
    member _.PrintPages(pages: Bitmap list, fast: bool, printed: unit -> unit, cancellation) =
        withPrinter cancellation (fun printer ->
            let dots (mm: decimal) =
                int (round (mm * decimal printer.Model.Dpi / 25.4m))

            for page in pages do
                cancellation.ThrowIfCancellationRequested()
                let page = page |> Bitmap.shift (dots config.ShiftRight) (dots config.ShiftDown)
                printer.Print(page, config.Density, fast)
                printed ()

            rememberAfterPrinting printer)

    /// Applies the auto-off setting. The longest timer of the printer may still be an hour, so for
    /// `Never` the printer is also addressed now and then.
    member this.KeepAwake(cancellation: CancellationToken) =
        task {
            let mutable again = config.AutoOff <> AutoOff.Keep

            while again do
                try
                    let! _ = this.Status cancellation
                    ()
                with :? PrinterException ->
                    ()

                again <- config.AutoOff = AutoOff.Never

                if again then
                    do! Task.Delay(TimeSpan.FromMinutes 5.0, cancellation)
        }

    interface IDisposable with
        member _.Dispose() = gate.Dispose()
