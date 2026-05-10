open System
open Argu

open PortfolioAnalysis
open PortfolioAnalysis.Data
open Download
open Simulate
open Backtest

module DownloadCommand = Download.Command
module SimulateCommand = Simulate.Command
module BacktestCommand = Backtest.Command

let private defaultSimulationConfig = Configurations.defaultSimulationConfigs
let private defaultExecutorConfig = Configurations.defaultExecutorConfig
let private defaultYahooSettings = YahooFinanceSettings.defaults DateOnly.MinValue DateOnly.MinValue

[<RequireQualifiedAccess>]
type DownloadArgs =
    | [<MainCommand; ExactlyOnce>] Index of string
    | [<AltCommandLine("-o"); AltCommandLine("--out")>] Output_Csv of string
    | [<AltCommandLine("-s"); AltCommandLine("--start")>] Start_Date of string
    | [<AltCommandLine("-e"); AltCommandLine("--end")>] End_Date of string
    | [<AltCommandLine("-i")>] Interval of string
    | [<AltCommandLine("-r"); AltCommandLine("--retries")>] Max_Retries of int
    | [<AltCommandLine("-b"); AltCommandLine("--boff")>] Initial_Backoff_Ms of int
    | [<AltCommandLine("-p"); AltCommandLine("--par-dwn")>] Max_Parallel_Downloads of int
    | [<AltCommandLine("-t"); AltCommandLine("--timeout")>] Timeout_Seconds of int
    | [<AltCommandLine("-u"); AltCommandLine("--agent")>] User_Agent of string

    interface IArgParserTemplate with
        member this.Usage =
            match this with
            | Index _ -> "Índice de mercado obrigatório (posicional). Ex.: dow-jones."
            | Output_Csv _ -> "Arquivo CSV de saída (opcional). Padrão: {index}_{start}_{end}_{interval}.csv."
            | Start_Date _ -> "Data inicial obrigatória no formato yyyy-MM-dd."
            | End_Date _ -> "Data final obrigatória no formato yyyy-MM-dd."
            | Interval _ -> sprintf "Intervalo de candles aceito pela Yahoo Finance (ex.: 1d, 1wk). Padrão: %s." defaultYahooSettings.Interval
            | Max_Retries _ -> sprintf "Número máximo de tentativas para erros HTTP temporários. Padrão: %d." defaultYahooSettings.MaxRetries
            | Initial_Backoff_Ms _ -> sprintf "Backoff inicial em milissegundos para retentativas exponenciais. Padrão: %d." defaultYahooSettings.InitialBackoffMs
            | Max_Parallel_Downloads _ -> sprintf "Quantidade máxima de downloads paralelos. Padrão: %d." defaultYahooSettings.MaxParallelDownloads
            | Timeout_Seconds _ -> sprintf "Timeout do HttpClient em segundos. Padrão: %d." defaultYahooSettings.TimeoutSeconds
            | User_Agent _ -> sprintf "User-Agent enviado nas requisições HTTP. Padrão: %s." defaultYahooSettings.UserAgent

[<RequireQualifiedAccess>]
type SimulateRunArgs =
    | [<MainCommand; ExactlyOnce>] Input_Csv of string
    | [<AltCommandLine("-rf"); AltCommandLine("--risk-free")>] Risk_Free_Rate of float
    | [<AltCommandLine("-a"); AltCommandLine("--assets")>] Required_Asset_Count of int
    | [<AltCommandLine("-sc"); AltCommandLine("--sim-comb")>] Simulations_Combination of int
    | [<AltCommandLine("-cs"); AltCommandLine("--chunk-size")>] Combination_Chunk_Size of int
    | [<AltCommandLine("-mc"); AltCommandLine("--max-comb")>] Max_Combinations of int
    | [<AltCommandLine("-t"); AltCommandLine("--tol")>] Weight_Tolerance of float
    | [<AltCommandLine("-sd")>] Seed of uint64
    | [<AltCommandLine("-md"); AltCommandLine("--mode")>] Simulation_Mode of string
    | [<AltCommandLine("-w"); AltCommandLine("--workers")>] Number_Workers of int
    | [<AltCommandLine("-cp"); AltCommandLine("--checkpoint-every")>] Checkpoint_Every_Chunks of int
    | [<AltCommandLine("-cpp"); AltCommandLine("--checkpoint-path")>] Checkpoint_File of string

    interface IArgParserTemplate with
        member this.Usage =
            match this with
            | Input_Csv _ -> "Arquivo CSV de entrada obrigatório (posicional)."
            | Risk_Free_Rate _ -> sprintf "Taxa livre de risco anual usada no Sharpe. Padrão: %.6f." defaultSimulationConfig.RiskFreeRate
            | Required_Asset_Count _ -> sprintf "Quantidade de ativos por carteira na simulação. Padrão: %d." defaultSimulationConfig.RequiredAssetCount
            | Simulations_Combination _ -> sprintf "Quantidade de carteiras candidatas por combinação. Padrão: %d." defaultSimulationConfig.SimulationsPerCombination
            | Combination_Chunk_Size _ -> sprintf "Tamanho do lote de combinações processadas por vez. Padrão: %d." defaultExecutorConfig.CombinationChunkSize
            | Max_Combinations _ -> "Limite opcional de combinações avaliadas. Padrão: sem limite."
            | Weight_Tolerance _ -> sprintf "Tolerância numérica para validação da soma dos pesos. Padrão: %g." defaultSimulationConfig.WeightTolerance
            | Seed _ -> sprintf "Semente para reprodutibilidade da simulação. Padrão: %d." defaultSimulationConfig.Seed
            | Simulation_Mode _ -> sprintf "Modo de execução da simulação: serial ou parallel. Padrão: %s." (defaultExecutorConfig.Mode.ToString().ToLowerInvariant())
            | Number_Workers _ -> sprintf "Quantidade de workers para paralelismo no nível de lote. Padrão: %d." defaultExecutorConfig.NumberWorkers
            | Checkpoint_Every_Chunks _ -> sprintf "Periodicidade de checkpoint em lotes reduzidos. Padrão: %d." defaultExecutorConfig.CheckpointEveryChunks
            | Checkpoint_File _ -> "Caminho do arquivo de checkpoint JSON."

[<RequireQualifiedAccess>]
type SimulateResumeArgs =
    | [<MainCommand; ExactlyOnce>] Checkpoint_File of string
    | [<AltCommandLine("-w"); AltCommandLine("--workers")>] Number_Workers of int
    | [<AltCommandLine("-cs"); AltCommandLine("--chunk-size")>] Combination_Chunk_Size of int
    | [<AltCommandLine("-md"); AltCommandLine("--mode")>] Simulation_Mode of string
    | [<AltCommandLine("-cp"); AltCommandLine("--checkpoint-every")>] Checkpoint_Every_Chunks of int

    interface IArgParserTemplate with
        member this.Usage =
            match this with
            | Checkpoint_File _ -> "Caminho do arquivo de checkpoint JSON para retomar a simulação."
            | Number_Workers _ -> sprintf "Quantidade de workers para paralelismo no nível de lote. Padrão: %d." defaultExecutorConfig.NumberWorkers
            | Combination_Chunk_Size _ -> sprintf "Tamanho do lote de combinações processadas por vez. Padrão: %d." defaultExecutorConfig.CombinationChunkSize
            | Simulation_Mode _ -> sprintf "Modo de execução da simulação: serial ou parallel. Padrão: %s." (defaultExecutorConfig.Mode.ToString().ToLowerInvariant())
            | Checkpoint_Every_Chunks _ -> sprintf "Periodicidade de checkpoint em lotes reduzidos. Padrão: %d." defaultExecutorConfig.CheckpointEveryChunks

[<RequireQualifiedAccess>]
type SimulateArgs =
    | [<CliPrefix(CliPrefix.None); SubCommand>] Run of ParseResults<SimulateRunArgs>
    | [<CliPrefix(CliPrefix.None); SubCommand>] Resume of ParseResults<SimulateResumeArgs>

    interface IArgParserTemplate with
        member this.Usage =
            match this with
            | Run _ -> "Inicia uma nova simulação."
            | Resume _ -> "Retoma a simulação usando os dados de um checkpoint."


[<RequireQualifiedAccess>]
type BacktestArgs =
    | [<MainCommand; ExactlyOnce>] Input_Csv of string
    | [<AltCommandLine("-p"); AltCommandLine("--portfolio")>] Portfolio_File of string

    interface IArgParserTemplate with
        member this.Usage =
            match this with
            | Input_Csv _ -> "Arquivo CSV do novo conjunto de dados (ex.: Q1/2025)."
            | Portfolio_File _ -> "Caminho do arquivo JSON contendo os pesos da carteira otimizada."

type CliArgs =
    | [<CliPrefix(CliPrefix.None); SubCommand>] Download of ParseResults<DownloadArgs>
    | [<CliPrefix(CliPrefix.None); SubCommand>] Simulate of ParseResults<SimulateArgs>
    | [<CliPrefix(CliPrefix.None); SubCommand>] Backtest of ParseResults<BacktestArgs>

    interface IArgParserTemplate with
        member this.Usage =
            match this with
            | Download _ -> "Baixa dados da Yahoo Finance para os tickers do índice e salva em CSV."
            | Simulate _ -> "Executa a simulação de carteiras a partir de um arquivo CSV informado ou via checkpoint."
            | Backtest _ -> "Executa o backtest de uma carteira otimizada em um novo conjunto de dados."

let private mapDownloadRequest (args: ParseResults<DownloadArgs>) : DownloadCommand.Request =
    {
        Index = args.GetResult DownloadArgs.Index
        OutputCsv = args.TryGetResult DownloadArgs.Output_Csv
        StartDate = args.TryGetResult DownloadArgs.Start_Date
        EndDate = args.TryGetResult DownloadArgs.End_Date
        Interval = args.TryGetResult DownloadArgs.Interval
        MaxRetries = args.TryGetResult DownloadArgs.Max_Retries
        InitialBackoffMs = args.TryGetResult DownloadArgs.Initial_Backoff_Ms
        MaxParallelDownloads = args.TryGetResult DownloadArgs.Max_Parallel_Downloads
        TimeoutSeconds = args.TryGetResult DownloadArgs.Timeout_Seconds
        UserAgent = args.TryGetResult DownloadArgs.User_Agent
    }

let private mapSimulateRequest (args: ParseResults<SimulateArgs>) : SimulateCommand.Request =
    match args.GetSubCommand() with
    | SimulateArgs.Run runArgs ->
        SimulateCommand.Request.RunNew {
            InputCsv = runArgs.GetResult SimulateRunArgs.Input_Csv
            RiskFreeRate = runArgs.TryGetResult SimulateRunArgs.Risk_Free_Rate
            RequiredAssetCount = runArgs.TryGetResult SimulateRunArgs.Required_Asset_Count
            SimulationsPerCombination = runArgs.TryGetResult SimulateRunArgs.Simulations_Combination
            CombinationChunkSize = runArgs.TryGetResult SimulateRunArgs.Combination_Chunk_Size
            MaxCombinations = runArgs.TryGetResult SimulateRunArgs.Max_Combinations
            WeightTolerance = runArgs.TryGetResult SimulateRunArgs.Weight_Tolerance
            Seed = runArgs.TryGetResult SimulateRunArgs.Seed
            SimulationMode = runArgs.TryGetResult SimulateRunArgs.Simulation_Mode
            NumberWorkers = runArgs.TryGetResult SimulateRunArgs.Number_Workers
            CheckpointEveryChunks = runArgs.TryGetResult SimulateRunArgs.Checkpoint_Every_Chunks
            CheckpointFile = runArgs.TryGetResult SimulateRunArgs.Checkpoint_File
        }
    | SimulateArgs.Resume resumeArgs ->
        SimulateCommand.Request.Resume {
            CheckpointFile = resumeArgs.GetResult SimulateResumeArgs.Checkpoint_File
            NumberWorkers = resumeArgs.TryGetResult SimulateResumeArgs.Number_Workers
            CombinationChunkSize = resumeArgs.TryGetResult SimulateResumeArgs.Combination_Chunk_Size
            SimulationMode = resumeArgs.TryGetResult SimulateResumeArgs.Simulation_Mode
            CheckpointEveryChunks = resumeArgs.TryGetResult SimulateResumeArgs.Checkpoint_Every_Chunks
        }

let private mapBacktestRequest (args: ParseResults<BacktestArgs>) : BacktestCommand.Request =
    {
        InputCsv = args.GetResult BacktestArgs.Input_Csv
        CheckpointJson = args.GetResult BacktestArgs.Portfolio_File
    }

[<EntryPoint>]
let main argv =
    let errorHandler =
        ProcessExiter(
            colorizer =
                function
                | ErrorCode.HelpText -> None
                | _ -> Some ConsoleColor.Red
        )

    let parser =
        ArgumentParser.Create<CliArgs>(
            programName = "portfolio-cli",
            errorHandler = errorHandler
        )

    try
        let parsed = parser.ParseCommandLine(argv, raiseOnUsage = true)

        match parsed.GetSubCommand() with
        | Download downloadArgs -> DownloadCommand.run (mapDownloadRequest downloadArgs)
        | Simulate simulateArgs -> SimulateCommand.run (mapSimulateRequest simulateArgs)
        | Backtest backtestArgs -> BacktestCommand.run (mapBacktestRequest backtestArgs)
    with ex ->
        eprintfn "%s" ex.Message
        1