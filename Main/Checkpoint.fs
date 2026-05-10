module Checkpoint

open System
open System.IO
open System.Text.Json
open FsToolkit.ErrorHandling
open MathNet.Numerics.LinearAlgebra
open PortfolioAnalysis
open PortfolioAnalysis.Models

type CheckpointConfig =
    {
        RequiredAssetCount: int
        SimulationsPerCombination: int
        MaxCombinations: int option
        RiskFreeRate: float
        Seed: uint64
        MinWeightPerAsset: float
        MaxWeightPerAsset: float
        InputCsv: string
    }

type CheckpointMessage =
    | WriteCheckpoint of Executor.SimulationProgress * float
    | StopCheckpointWriter of AsyncReplyChannel<unit>

let private vectorBuilder = Vector<Weight>.Build

let readResumeCheckpointData
    (checkpointFile: string)
    : Result<int * float * CheckpointConfig option * Portfolio option, string> =
    if not (File.Exists checkpointFile) then
        Error (sprintf "Arquivo de checkpoint nao encontrado: %s" checkpointFile)
    else
        try
            let content = File.ReadAllText checkpointFile
            use doc = JsonDocument.Parse content
            let root = doc.RootElement

            match root.TryGetProperty "processedCombinations" with
            | true, combinationValue when combinationValue.ValueKind = JsonValueKind.Number ->
                match combinationValue.TryGetInt32() with
                | true, processedCombinations ->
                    let simulationConfig =
                        match root.TryGetProperty "simulationConfig" with
                        | true, essential when essential.ValueKind = JsonValueKind.Object ->
                            let requiredAssetCount = essential.GetProperty("requiredAssetCount").GetInt32()
                            let simulationsPerCombination = essential.GetProperty("simulationsPerCombination").GetInt32()
                            let riskFreeRate = essential.GetProperty("riskFreeRate").GetDouble()
                            let seed = essential.GetProperty("seed").GetUInt64()
                            let minWeightPerAsset = essential.GetProperty("minWeightPerAsset").GetDouble()
                            let maxWeightPerAsset = essential.GetProperty("maxWeightPerAsset").GetDouble()
                            let maxCombinationsElement = essential.GetProperty("maxCombinations")

                            let maxCombinations =
                                if maxCombinationsElement.ValueKind = JsonValueKind.Null then
                                    None
                                else
                                    Some (maxCombinationsElement.GetInt32())
                                    
                            let inputCsv = 
                                match essential.TryGetProperty("inputCsv") with
                                | true, prop when prop.ValueKind = JsonValueKind.String -> prop.GetString()
                                | _ -> ""

                            Some
                                {
                                    RequiredAssetCount = requiredAssetCount
                                    SimulationsPerCombination = simulationsPerCombination
                                    MaxCombinations = maxCombinations
                                    RiskFreeRate = riskFreeRate
                                    Seed = seed
                                    MinWeightPerAsset = minWeightPerAsset
                                    MaxWeightPerAsset = maxWeightPerAsset
                                    InputCsv = inputCsv
                                }
                        | _ -> None

                    let bestPortfolio =
                        match root.TryGetProperty "bestGlobal" with
                        | true, best when best.ValueKind = JsonValueKind.Object ->
                            let assets =
                                best.GetProperty("assets")
                                |> fun element -> element.EnumerateArray()
                                |> Seq.choose (fun v -> v.GetString() |> Option.ofObj)
                                |> Seq.toList

                            let weights =
                                best.GetProperty("weights")
                                |> fun element -> element.EnumerateArray()
                                |> Seq.map (fun v -> v.GetDouble())
                                |> Seq.toArray
                                |> vectorBuilder.DenseOfArray

                            Some
                                {
                                    Assets = assets
                                    Weights = weights
                                }
                        | _ -> None

                    let elapsedSeconds =
                        match root.TryGetProperty "elapsedSeconds" with
                        | true, elapsed when elapsed.ValueKind = JsonValueKind.Number -> elapsed.GetDouble()
                        | _ -> 0.0

                    Ok (processedCombinations, elapsedSeconds, simulationConfig, bestPortfolio)
                | false, _ -> Error "Campo 'processedCombinations' invalido no checkpoint."
            | _ -> Error "Campo 'processedCombinations' ausente no checkpoint."
        with ex ->
            Error (sprintf "Falha ao ler checkpoint: %s" ex.Message)

let private checkpointPayload
    (simulationConfig: CheckpointConfig)
    (elapsedSeconds: float)
    (state: Executor.SimulationProgress) =
    let bestGlobalPayload =
        state.BestGlobal
        |> Option.map (fun best ->
            {| assets = best.Assets
               weights = best.Weights |> Seq.toArray |})

    let simulationConfigPayload =
        {| requiredAssetCount = simulationConfig.RequiredAssetCount
           simulationsPerCombination = simulationConfig.SimulationsPerCombination
           maxCombinations = simulationConfig.MaxCombinations
           riskFreeRate = simulationConfig.RiskFreeRate
           seed = simulationConfig.Seed
           minWeightPerAsset = simulationConfig.MinWeightPerAsset
           maxWeightPerAsset = simulationConfig.MaxWeightPerAsset
           inputCsv = simulationConfig.InputCsv |}

    let payload =
        {| processedCombinations = state.ProcessedCombinations
           elapsedSeconds = elapsedSeconds
           bestGlobal = bestGlobalPayload
           simulationConfig = simulationConfigPayload |}

    payload

let createCheckpointAgent
    (checkpointPath: string)
    (simulationConfig: CheckpointConfig)
    : MailboxProcessor<CheckpointMessage> =
    MailboxProcessor.Start(fun inbox ->
        let rec loop () =
            async {
                let! message = inbox.Receive()

                match message with
                | WriteCheckpoint (state, elapsedSeconds) ->
                    try
                        let directory = Path.GetDirectoryName(checkpointPath)

                        if not (String.IsNullOrWhiteSpace directory) then
                            Directory.CreateDirectory(directory) |> ignore

                        let payload = checkpointPayload simulationConfig elapsedSeconds state
                        let content = JsonSerializer.Serialize(payload)
                        do! File.WriteAllTextAsync(checkpointPath, content) |> Async.AwaitTask
                    with ex ->
                        printfn "Falha ao gravar checkpoint: %s" ex.Message

                    return! loop ()
                | StopCheckpointWriter reply ->
                    reply.Reply()
            }

        loop ())