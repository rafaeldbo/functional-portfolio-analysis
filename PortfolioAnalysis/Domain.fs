namespace PortfolioAnalysis

open System
open FsToolkit.ErrorHandling
open PortfolioAnalysis.Models
open PortfolioAnalysis.Utils

/// Funções utilitárias para construção e leitura de `AssetId`.
module AssetId =
    /// <summary>
    /// Cria um AssetId a partir de texto, aplicando normalização.
    /// Ordem:
    ///
    /// 1) valida nulo/vazio/branco, 2) aplica trim e uppercase, 3) encapsula no tipo de domínio.
    /// </summary>
    /// <param name="value">Texto bruto do identificador de ativo.</param>
    /// <returns>Ok com AssetId válido ou Error com falha de validação.</returns>
    let create (value: string) : Result<AssetId, string> =
        match String.IsNullOrWhiteSpace value with
        | true -> Error (sprintf "Identificador de ativo inválido: '%s'." value)
        | false -> Ok (value.Trim().ToUpperInvariant())

/// Funções utilitárias para criação e leitura de `DailyReturn`.
module DailyReturn =
    /// Cria um `DailyReturn` válido, rejeitando `NaN` e infinito.
    let create (value: float) : Result<DailyReturn, string> =
        match Double.IsNaN value || Double.IsInfinity value with
        | true -> Error (sprintf "Retorno diário inválido: %f." value)
        | false -> Ok value

module Configurations =
    type SimulationConfigOptions =
        {
            RequiredAssetCount: int option
            SimulationsPerCombination: int option
            MaxCombinations: int option
            RiskFreeRate: float option
            WeightTolerance: float option
            Seed: uint64 option
            MinWeightPerAsset: float option
            MaxWeightPerAsset: float option
        }

    type ExecutorConfigOptions =
        {
            CombinationChunkSize: int option
            Mode: SimulationMode option
            NumberWorkers: int option
            CheckpointEveryChunks: int option
        }

    let defaultSimulationConfigs : SimulationConfigs =
        {
            RequiredAssetCount = 20
            SimulationsPerCombination = 1000
            MaxCombinations = None
            RiskFreeRate = 0.04
            WeightTolerance = 1e-8
            Seed = 42UL
            MinWeightPerAsset = 0.0
            MaxWeightPerAsset = 0.2
        }

    let defaultExecutorConfig : ExecutorConfig =
        {
            CombinationChunkSize = 256
            Mode = Parallel
            NumberWorkers = 6
            CheckpointEveryChunks = 1000
        }

    let parseSimulationModeOrDefault
        (value: string option)
        (defaultMode: SimulationMode)
        : Result<SimulationMode, string> =
        match value with
        | None -> Ok defaultMode
        | Some text ->
            match text.Trim().ToLowerInvariant() with
            | "serial" -> Ok Serial
            | "parallel" -> Ok Parallel
            | _ -> Error (sprintf "Modo de simulação inválido: '%s'. Valores aceitos: serial | parallel." text)

    let private validateAssetsReturnsForSimulation
        (assets: AssetId list)
        (returnsByAsset: Map<AssetId, DailyReturn list>)
        : bool =
        let rec loop (remainingAssets: AssetId list) (expectedLength: int option) =
            match remainingAssets with
            | [] -> Option.isSome expectedLength
            | asset :: tail ->
                match Map.tryFind asset returnsByAsset with
                | None -> false
                | Some dailyReturns ->
                    let currentLength = List.length dailyReturns

                    if currentLength <= 1 then
                        false
                    else
                        match expectedLength with
                        | None -> loop tail (Some currentLength)
                        | Some expected when expected = currentLength -> loop tail expectedLength
                        | Some _ -> false

        loop assets None

    /// <summary>
    /// Executa validações unificadas antes da simulação.
    ///
    /// Ordem:
    /// 1) valida parâmetros funcionais e operacionais,
    /// 2) valida universo e consistência das séries,
    /// 3) valida restrições de pesos e cardinalidade.
    /// </summary>
    /// <param name="simulationConfig">Configuração funcional da simulação.</param>
    /// <param name="executorConfig">Configuração operacional da execução.</param>
    /// <param name="resumeFromCombinationIndex">Índice opcional para retomada.</param>
    /// <param name="returnsByAsset">Mapa de retornos por ativo.</param>
    /// <returns>
    /// Ok com `(universeOfAssets, assetsAmount)` ou Error com mensagem de validação.
    /// </returns>
    let validateBeforeSimulation
        (simulationConfig: SimulationConfigs)
        (executorConfig: ExecutorConfig)
        (resumeFromCombinationIndex: int option)
        (returnsByAsset: Map<AssetId, DailyReturn list>)
        : Result<AssetId list * int, string> =
        let universeOfAssets = returnsByAsset |> Map.toList |> List.map fst
        let assetsAmount = List.length universeOfAssets
        let resumeIndex = resumeFromCombinationIndex |> Option.defaultValue 0

        if simulationConfig.RequiredAssetCount <= 0
           || simulationConfig.SimulationsPerCombination <= 0
           || executorConfig.CombinationChunkSize <= 0
           || executorConfig.NumberWorkers <= 0
           || executorConfig.CheckpointEveryChunks <= 0
           || resumeIndex < 0 then
            Error "Nenhuma carteira valida foi encontrada."
        elif simulationConfig.MinWeightPerAsset < 0.0
             || simulationConfig.MaxWeightPerAsset <= 0.0
             || simulationConfig.MinWeightPerAsset > simulationConfig.MaxWeightPerAsset then
            Error "Nenhuma carteira valida foi encontrada."
        elif Map.isEmpty returnsByAsset then
            Error "Universo de ativos vazio."
        elif not (validateAssetsReturnsForSimulation universeOfAssets returnsByAsset) then
            Error "Nenhuma carteira valida foi encontrada."
        elif List.isEmpty universeOfAssets then
            Error "Universo de ativos vazio."
        elif assetsAmount < simulationConfig.RequiredAssetCount then
            Error
                (sprintf
                    "Quantidade de ativos insuficiente. Necessário: %d. Disponível: %d."
                    simulationConfig.RequiredAssetCount
                    assetsAmount)
        elif float simulationConfig.RequiredAssetCount * simulationConfig.MinWeightPerAsset > 1.0 then
            Error "Nenhuma carteira válida foi encontrada."
        elif float simulationConfig.RequiredAssetCount * simulationConfig.MaxWeightPerAsset < 1.0 then
            Error "Nenhuma carteira válida foi encontrada."
        else
            Ok (universeOfAssets, assetsAmount)

    let computeTotalCombinations
        (simulationConfig: SimulationConfigs)
        (assetsAmount: int)
        : int option =
        let plannedCombinationsInt64 =
            tryCountCombinationsInt64 assetsAmount simulationConfig.RequiredAssetCount
            |> Option.map (fun total ->
                simulationConfig.MaxCombinations
                |> Option.filter (fun limit -> limit > 0)
                |> Option.map int64
                |> Option.map (fun limit -> min total limit)
                |> Option.defaultValue total)

        plannedCombinationsInt64
        |> Option.bind (fun plannedCombinations ->
            if plannedCombinations > int64 Int32.MaxValue then
                None
            else
                Some (int plannedCombinations))

    let computeTotalChunks
        (simulationConfig: SimulationConfigs)
        (executorConfig: ExecutorConfig)
        (assetsAmount: int)
        : int option =
        let plannedCombinations =
            computeTotalCombinations simulationConfig assetsAmount
            |> Option.map int64

        plannedCombinations
        |> Option.bind (fun combinations ->
            let chunkSize = int64 executorConfig.CombinationChunkSize

            if chunkSize <= 0L then
                None
            else
                let totalChunks = (combinations + chunkSize - 1L) / chunkSize

                if totalChunks > int64 Int32.MaxValue then
                    None
                else
                    Some (int totalChunks))

    let createSimulationConfigs
        (options: SimulationConfigOptions)
        : Result<SimulationConfigs, string> =
        let defaults = defaultSimulationConfigs
        let requiredAssetCount = options.RequiredAssetCount |> Option.defaultValue defaults.RequiredAssetCount
        let simulationsPerCombination = options.SimulationsPerCombination |> Option.defaultValue defaults.SimulationsPerCombination
        let riskFreeRate = options.RiskFreeRate |> Option.defaultValue defaults.RiskFreeRate
        let weightTolerance = options.WeightTolerance |> Option.defaultValue defaults.WeightTolerance
        let seed = options.Seed |> Option.defaultValue defaults.Seed
        let minWeightPerAsset = options.MinWeightPerAsset |> Option.defaultValue defaults.MinWeightPerAsset
        let maxWeightPerAsset = options.MaxWeightPerAsset |> Option.defaultValue defaults.MaxWeightPerAsset
        let maxCombinations = options.MaxCombinations |> Option.orElse defaults.MaxCombinations

        result {
            let! validRequiredAssetCount = ensurePositiveInt "assets" requiredAssetCount
            let! validSimulationsPerCombination = ensurePositiveInt "simulations-per-combination" simulationsPerCombination
            let! validRiskFreeRate = ensureNonNegativeFloat "risk-free" riskFreeRate
            let! validTolerance = ensurePositiveFloat "tolerance" weightTolerance
            let! validMinWeight = ensureNonNegativeFloat "min-weight" minWeightPerAsset
            let! validMaxWeight = ensurePositiveFloat "max-weight" maxWeightPerAsset

            match maxCombinations with
            | Some limit when limit <= 0 ->
                return! Error (sprintf "O parâmetro 'max-comb' deve ser maior que zero. Valor recebido: %d." limit)
            | _ -> ()

            if validMinWeight > validMaxWeight then
                return! Error "O parâmetro 'min-weight' não pode ser maior que 'max-weight'."

            if float validRequiredAssetCount * validMinWeight > 1.0 then
                return! Error "Configuração inválida: assets * min-weight não pode exceder 1.0."

            if float validRequiredAssetCount * validMaxWeight < 1.0 then
                return! Error "Configuração inválida: assets * max-weight precisa ser >= 1.0."

            return
                {
                    RequiredAssetCount = validRequiredAssetCount
                    SimulationsPerCombination = validSimulationsPerCombination
                    MaxCombinations = maxCombinations
                    RiskFreeRate = validRiskFreeRate
                    WeightTolerance = validTolerance
                    Seed = seed
                    MinWeightPerAsset = validMinWeight
                    MaxWeightPerAsset = validMaxWeight
                }
        }

    let createExecutorConfig
        (options: ExecutorConfigOptions)
        : Result<ExecutorConfig, string> =
        let defaults = defaultExecutorConfig
        result {
            let combinationChunkSize = options.CombinationChunkSize |> Option.defaultValue defaults.CombinationChunkSize
            let mode = options.Mode |> Option.defaultValue defaults.Mode
            let numberWorkers = options.NumberWorkers |> Option.defaultValue defaults.NumberWorkers
            let checkpointEveryChunks = options.CheckpointEveryChunks |> Option.defaultValue defaults.CheckpointEveryChunks

            let! validCombinationChunkSize = ensurePositiveInt "chunk-size" combinationChunkSize
            let! numberWorkers = ensurePositiveInt "workers" numberWorkers
            let! checkpointEveryChunks = ensurePositiveInt "checkpoint-every" checkpointEveryChunks

            return {
                CombinationChunkSize = validCombinationChunkSize
                Mode = mode
                NumberWorkers = numberWorkers
                CheckpointEveryChunks = checkpointEveryChunks
            }
        }