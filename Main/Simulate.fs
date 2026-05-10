module Simulate

open System
open System.Diagnostics
open System.IO
open FsToolkit.ErrorHandling
open PortfolioAnalysis
open PortfolioAnalysis.Models

/// <summary>
/// Implementa o subcomando simulate da CLI, incluindo checkpoint e progresso.
/// </summary>
[<RequireQualifiedAccess>]
module Command =

    type Request =
        | RunNew of RunNewOptions
        | Resume of ResumeOptions

    and RunNewOptions =
        {
            InputCsv: string
            RiskFreeRate: float option
            RequiredAssetCount: int option
            SimulationsPerCombination: int option
            CombinationChunkSize: int option
            MaxCombinations: int option
            WeightTolerance: float option
            Seed: uint64 option
            SimulationMode: string option
            NumberWorkers: int option
            CheckpointEveryChunks: int option
            CheckpointFile: string option
        }
        
    and ResumeOptions =
        {
            CheckpointFile: string
            SimulationMode: string option
            NumberWorkers: int option
            CombinationChunkSize: int option
            CheckpointEveryChunks: int option
        }

    let private toCheckpointConfig (inputCsv: string) (config: SimulationConfigs) : Checkpoint.CheckpointConfig =
        {
            RequiredAssetCount = config.RequiredAssetCount
            SimulationsPerCombination = config.SimulationsPerCombination
            MaxCombinations = config.MaxCombinations
            RiskFreeRate = config.RiskFreeRate
            Seed = config.Seed
            MinWeightPerAsset = config.MinWeightPerAsset
            MaxWeightPerAsset = config.MaxWeightPerAsset
            InputCsv = inputCsv
        }

    let private formatElapsed (elapsedSeconds: float) : string =
        let safeElapsed = max 0.0 elapsedSeconds
        let elapsed = TimeSpan.FromSeconds safeElapsed
        sprintf "%02d:%02d:%02d" elapsed.Hours elapsed.Minutes elapsed.Seconds

    let private estimateRemainingSeconds
        (processedCombinations: int)
        (totalCombinations: int option)
        (elapsedSeconds: float)
        : float option =
        match totalCombinations with
        | Some total when total <= 0 -> None
        | Some total when processedCombinations >= total -> Some 0.0
        | Some total when processedCombinations > 0 ->
            let remainingCombinations = total - processedCombinations
            let averageSecondsPerCombination = elapsedSeconds / float processedCombinations
            Some (averageSecondsPerCombination * float remainingCombinations)
        | _ -> None

    let private printCheckpointLog 
        (processedCombinations: int) 
        (totalCombinationsText: string) 
        (elapsedText: string) 
        (etaText: string)
        (bestSharpeText: string) 
        = printfn "[checkpoint] Progress: ProcessedCombinations=%d/%s Time=[%s < %s] BestSharpe=%s"
            processedCombinations
            totalCombinationsText
            elapsedText
            etaText
            bestSharpeText

    let private simulationFailure (message: string) : string =
        sprintf "Falha na simulação: %s" message

    let private handleProgressEvent
        (checkpointAgent: MailboxProcessor<Checkpoint.CheckpointMessage>)
        (totalCombinations: int option)
        (currentElapsedSeconds: unit -> float)
        (progress: Executor.SimulationProgress)
        : unit =
        let elapsedSeconds = currentElapsedSeconds ()

        let totalCombinationsText =
            totalCombinations
            |> Option.map string
            |> Option.defaultValue "N/A"

        let elapsedText = formatElapsed elapsedSeconds

        let etaText =
            estimateRemainingSeconds progress.ProcessedCombinations totalCombinations elapsedSeconds
            |> Option.map formatElapsed
            |> Option.defaultValue "N/A"

        let bestSharpeText =
            progress.BestGlobal
            |> Option.map (fun best -> sprintf "%.8f" best.Sharpe)
            |> Option.defaultValue "N/A"

        printCheckpointLog 
            progress.ProcessedCombinations
            totalCombinationsText
            elapsedText
            etaText
            bestSharpeText

        checkpointAgent.Post(Checkpoint.WriteCheckpoint (progress, elapsedSeconds))

    let private printSimulationResult (result: SimulationResult) : unit =
        printfn "Melhor carteira encontrada"
        printfn "- Sharpe anualizado: %.8f" result.Sharpe
        printfn "- Ativos e pesos:"
        result.Assets
        |> List.zip (result.Weights |> Seq.toList)
        |> List.iter (fun (weight, asset) ->
            printfn "  - %s: %.4f%%" asset (weight * 100.0))

    type private ResumeContext =
        {
            ResumeFromCombination: int
            ResumedElapsedSeconds: float
            CheckpointSimulationConfig: Checkpoint.CheckpointConfig option
            CheckpointBestPortfolio: Portfolio option
        }

    let private resolveResumeContext
        (checkpointFile: string)
        (resume: bool)
        : Result<ResumeContext, string> =
        if resume then
            Checkpoint.readResumeCheckpointData checkpointFile
            |> Result.map (fun (resumeFromCombination, resumedElapsedSeconds, checkpointSimulationConfig, checkpointBestPortfolio) ->
                {
                    ResumeFromCombination = max 0 resumeFromCombination
                    ResumedElapsedSeconds = resumedElapsedSeconds
                    CheckpointSimulationConfig = checkpointSimulationConfig
                    CheckpointBestPortfolio = checkpointBestPortfolio
                })
        else
            Ok
                {
                    ResumeFromCombination = 0
                    ResumedElapsedSeconds = 0.0
                    CheckpointSimulationConfig = None
                    CheckpointBestPortfolio = None
                }

    let private printExecutionConfiguration
        (inputCsv: string)
        (checkpointFile: string)
        (simulationConfig: SimulationConfigs)
        (executorConfig: ExecutorConfig)
        : unit =
        printfn "Configurações da simulação"
        printfn "- Assets CSV: %s" inputCsv
        printfn "- Checkpoint File: %s" checkpointFile
        printfn "- Required Asset Count: %d" simulationConfig.RequiredAssetCount
        printfn "- Simulations Per Combination: %d" simulationConfig.SimulationsPerCombination
        if simulationConfig.MaxCombinations.IsSome then
            printfn "- Max Combinations: %s" (simulationConfig.MaxCombinations.Value.ToString())
        printfn "- Risk-Free Rate: %.6f" simulationConfig.RiskFreeRate
        printfn "- Weight Tolerance: %.10f" simulationConfig.WeightTolerance
        printfn "- Random Seed: %d" simulationConfig.Seed
        printfn "- Min Weight Per Asset: %.6f" simulationConfig.MinWeightPerAsset
        printfn "- Max Weight Per Asset: %.6f" simulationConfig.MaxWeightPerAsset
        printfn "Configurações da Execução"
        printfn "- Execution Mode: %A" executorConfig.Mode
        printfn "- Number of Workers: %d" executorConfig.NumberWorkers
        printfn "- Combination Chunk Size: %d" executorConfig.CombinationChunkSize
        printfn "- Checkpoint Every Chunks: %d" executorConfig.CheckpointEveryChunks

    let private buildSimulationOptions
        (opts: RunNewOptions)
        : Configurations.SimulationConfigOptions =
        {
            RequiredAssetCount = opts.RequiredAssetCount
            SimulationsPerCombination = opts.SimulationsPerCombination
            MaxCombinations = opts.MaxCombinations
            RiskFreeRate = opts.RiskFreeRate
            WeightTolerance = opts.WeightTolerance
            Seed = opts.Seed
            MinWeightPerAsset = None
            MaxWeightPerAsset = None
        }
        
    let private buildResumeSimulationOptions
        (essential: Checkpoint.CheckpointConfig)
        : Configurations.SimulationConfigOptions =
        {
            RequiredAssetCount = Some essential.RequiredAssetCount
            SimulationsPerCombination = Some essential.SimulationsPerCombination
            MaxCombinations = essential.MaxCombinations
            RiskFreeRate = Some essential.RiskFreeRate
            WeightTolerance = None
            Seed = Some essential.Seed
            MinWeightPerAsset = Some essential.MinWeightPerAsset
            MaxWeightPerAsset = Some essential.MaxWeightPerAsset
        }

    let private buildExecutorOptions
        (opts: RunNewOptions)
        (mode: SimulationMode)
        : Configurations.ExecutorConfigOptions =
        {
            CombinationChunkSize = opts.CombinationChunkSize
            Mode = Some mode
            NumberWorkers = opts.NumberWorkers
            CheckpointEveryChunks = opts.CheckpointEveryChunks
        }
        
    let private buildResumeExecutorOptions
        (opts: ResumeOptions)
        (mode: SimulationMode)
        : Configurations.ExecutorConfigOptions =
        {
            CombinationChunkSize = opts.CombinationChunkSize
            Mode = Some mode
            NumberWorkers = opts.NumberWorkers
            CheckpointEveryChunks = opts.CheckpointEveryChunks
        }

    let private runExecution
        (inputCsv: string)
        (checkpointFile: string)
        (resumeContext: ResumeContext)
        (simulationConfig: SimulationConfigs)
        (executorConfig: ExecutorConfig)
        : Result<SimulationResult, string> =
        let checkpointAgent = Checkpoint.createCheckpointAgent checkpointFile (toCheckpointConfig inputCsv simulationConfig)
        let executionStopwatch = Stopwatch.StartNew()

        let currentElapsedSeconds () =
            resumeContext.ResumedElapsedSeconds + executionStopwatch.Elapsed.TotalSeconds

        let closeAgents () =
            checkpointAgent.PostAndReply Checkpoint.StopCheckpointWriter

        let executionResult =
            try
                Data.AssetsDataset.readCsv inputCsv
                |> Result.bind (fun returnsByAsset ->
                    let totalCombinations =
                        Configurations.computeTotalCombinations simulationConfig (Map.count returnsByAsset)

                    let checkpointBestGlobal =
                        resumeContext.CheckpointBestPortfolio
                        |> Option.bind (fun best ->
                            Executor.restoreCheckpointBestGlobal
                                simulationConfig.RiskFreeRate
                                returnsByAsset
                                best.Assets
                                best.Weights)

                    let initialProgress : Executor.SimulationProgress =
                        {
                            ProcessedCombinations = resumeContext.ResumeFromCombination
                            BestGlobal = checkpointBestGlobal
                        }

                    let onProgress =
                        handleProgressEvent
                            checkpointAgent
                            totalCombinations
                            currentElapsedSeconds

                    // Primeiro checkpoint para registrar estado inicial da execução.
                    onProgress initialProgress

                    Executor.runWithProgress
                        simulationConfig
                        executorConfig
                        resumeContext.ResumeFromCombination
                        onProgress
                        checkpointBestGlobal
                        returnsByAsset
                    |> Result.bind (fun bestGlobal ->
                        match bestGlobal with
                        | Some result -> Ok result
                        | None -> Error "Nenhuma carteira valida foi encontrada."))
            finally
                closeAgents ()

        executionResult

    let run (request: Request) : int =
        let runResult =
            result {
                match request with
                | RunNew opts ->
                    let defCheckpointName = sprintf "checkpoint-%s.json" (Path.GetFileNameWithoutExtension(opts.InputCsv))
                    let checkpointFile = opts.CheckpointFile |> Option.defaultValue defCheckpointName
                    let! resumeContext = resolveResumeContext checkpointFile false
                    let! mode = Configurations.parseSimulationModeOrDefault opts.SimulationMode Parallel
                    let! simulationConfig = Configurations.createSimulationConfigs (buildSimulationOptions opts)
                    let! executorConfig = Configurations.createExecutorConfig (buildExecutorOptions opts mode)

                    do printExecutionConfiguration opts.InputCsv checkpointFile simulationConfig executorConfig
                    return! runExecution opts.InputCsv checkpointFile resumeContext simulationConfig executorConfig
                | Resume opts ->
                    let checkpointFile = opts.CheckpointFile
                    let! resumeContext = resolveResumeContext checkpointFile true
                    match resumeContext.CheckpointSimulationConfig with
                    | None -> return! Error "Não foi possível carregar as configurações do arquivo de checkpoint."
                    | Some essential ->
                        let inputCsv = essential.InputCsv
                        if String.IsNullOrWhiteSpace inputCsv then
                            return! Error "Arquivo de checkpoint antigo não possui o caminho do InputCsv. Inicie uma nova simulação."
                        
                        let! mode = Configurations.parseSimulationModeOrDefault opts.SimulationMode Parallel
                        let! simulationConfig = Configurations.createSimulationConfigs (buildResumeSimulationOptions essential)
                        let! executorConfig = Configurations.createExecutorConfig (buildResumeExecutorOptions opts mode)

                        do printExecutionConfiguration inputCsv checkpointFile simulationConfig executorConfig
                        return! runExecution inputCsv checkpointFile resumeContext simulationConfig executorConfig
            }

        match runResult with
        | Error message ->
            eprintfn "%s" (simulationFailure message)
            1
        | Ok simulationResult ->
            printSimulationResult simulationResult
            0