namespace PortfolioAnalysis.Benchmarks

open System
open BenchmarkDotNet.Attributes
open BenchmarkDotNet.Running
open PortfolioAnalysis.Models
open PortfolioAnalysis

[<MemoryDiagnoser>]
type BenchmarkSimulation () =

    let rng = Random 42
    let assets = [ for i in 1 .. 30 -> sprintf "Asset%d" i ]
    let dummyReturns = 
        assets 
        |> List.map (fun a -> 
            let returns = List.init 250 (fun _ -> (rng.NextDouble() - 0.45) * 0.02)
            a, returns)
        |> Map.ofList

    let simulationConfig : SimulationConfigs =
        {
            RequiredAssetCount = 5
            SimulationsPerCombination = 2000
            MaxCombinations = Some 500
            RiskFreeRate = 0.04
            WeightTolerance = 1e-8
            Seed = 42UL
            MinWeightPerAsset = 0.0
            MaxWeightPerAsset = 1.0
        }

    let serialConfig : ExecutorConfig =
        {
            CombinationChunkSize = 100
            Mode = Serial
            NumberWorkers = 1
            CheckpointEveryChunks = 1000
        }

    let parallelConfig : ExecutorConfig =
        {
            CombinationChunkSize = 100
            Mode = Parallel
            NumberWorkers = Environment.ProcessorCount
            CheckpointEveryChunks = 1000
        }

    let onProgress (p: Executor.SimulationProgress) = ()

    [<Benchmark(Baseline = true)>]
    member this.SerialExecution () =
        Executor.runWithProgress simulationConfig serialConfig 0 onProgress None dummyReturns
        |> ignore

    [<Benchmark>]
    member this.ParallelExecution () =
        Executor.runWithProgress simulationConfig parallelConfig 0 onProgress None dummyReturns
        |> ignore

module Program =
    [<EntryPoint>]
    let main argv =
        let summary = BenchmarkRunner.Run<BenchmarkSimulation>()
        0
