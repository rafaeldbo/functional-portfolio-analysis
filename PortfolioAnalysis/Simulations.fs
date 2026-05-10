namespace PortfolioAnalysis

open System
open MathNet.Numerics.LinearAlgebra
open PortfolioAnalysis.Models
open PortfolioAnalysis.Utils

/// Motor de simulação de carteiras com processamento em lotes e execução paralela opcional.
module Simulations =
    let private vectorBuilder = Vector<Weight>.Build

    /// <summary>
    /// Calcula a quantidade de combinações C(n, k) com aritmética inteira.
    ///
    /// Ordem:
    /// 1) trata limites inválidos de entrada,
    /// 2) reduz k para min(k, n-k) para estabilidade numérica,
    /// 3) acumula produto e divisão exata em cada passo.
    /// </summary>
    /// <param name="n">Total de elementos do conjunto.</param>
    /// <param name="k">Quantidade de elementos por combinação.</param>
    /// <returns>Quantidade total de combinações como int64.</returns>
    let private countCombinations (n: int) (k: int) : int64 =
        tryCountCombinationsInt64 n k
        |> Option.defaultValue Int64.MaxValue

    /// <summary>
    /// Reconstrói a combinação lexicográfica associada a um índice global.
    ///
    /// Ordem:
    /// 1) percorre posição por posição da combinação,
    /// 2) escolhe o candidato cujo bloco contém o índice restante,
    /// 3) atualiza o índice residual para a próxima posição.
    /// </summary>
    /// <param name="n">Total de elementos do conjunto.</param>
    /// <param name="k">Quantidade de elementos por combinação.</param>
    /// <param name="rank">Índice global da combinação no ordenamento lexicográfico.</param>
    /// <returns>Array com os índices dos elementos selecionados.</returns>
    let private unrankCombinationIndices (n: int) (k: int) (rank: int64) : int array =
        let indices = Array.zeroCreate<int> k

        let rec fill (position: int) (startIndex: int) (remainingRank: int64) : unit =
            if position = k then
                ()
            else
                let maxCandidate = n - (k - position)

                let rec chooseCandidate (candidate: int) (currentRank: int64) : int * int64 =
                    if candidate > maxCandidate then
                        maxCandidate, currentRank
                    else
                        let combinationsWithPrefix = countCombinations (n - candidate - 1) (k - position - 1)

                        if currentRank < combinationsWithPrefix then
                            candidate, currentRank
                        else
                            chooseCandidate (candidate + 1) (currentRank - combinationsWithPrefix)

                let selected, nextRank = chooseCandidate startIndex remainingRank
                indices[position] <- selected
                fill (position + 1) (selected + 1) nextRank

        fill 0 0 rank
        indices

    /// <summary>
    /// Avança para a próxima combinação lexicográfica in-place.
    ///
    /// Ordem:
    /// 1) localiza pivô que ainda pode ser incrementado,
    /// 2) incrementa o pivô,
    /// 3) reconstrói sufixo mínimo crescente.
    /// </summary>
    /// <param name="indices">Combinação atual representada por índices ordenados.</param>
    /// <param name="n">Total de elementos do conjunto.</param>
    /// <param name="k">Quantidade de elementos por combinação.</param>
    /// <returns>True quando há próxima combinação; false quando chegou ao fim.</returns>
    let private moveToNextCombinationIndices (indices: int array) (n: int) (k: int) : bool =
        let rec findPivot (position: int) : int option =
            if position < 0 then
                None
            elif indices[position] < n - k + position then
                Some position
            else
                findPivot (position - 1)

        match findPivot (k - 1) with
        | None -> false
        | Some pivot ->
            indices[pivot] <- indices[pivot] + 1

            for position in (pivot + 1) .. (k - 1) do
                indices[position] <- indices[position - 1] + 1

            true

    /// <summary>
    /// Gera combinações de ativos dentro de uma janela de índices globais.
    ///
    /// Ordem:
    /// 1) posiciona no índice inicial com unrank,
    /// 2) materializa a combinação corrente,
    /// 3) avança até o limite exclusivo da janela.
    /// </summary>
    /// <param name="assets">Array de ativos do universo em ordem determinística.</param>
    /// <param name="requiredAssetCount">Quantidade de ativos por combinação.</param>
    /// <param name="startIndexInclusive">Índice inicial da janela (inclusivo).</param>
    /// <param name="endIndexExclusive">Índice final da janela (exclusivo).</param>
    /// <returns>Sequência preguiçosa de combinações na ordem lexicográfica.</returns>
    let private chooseCombinationsByIndexWindow
        (assets: AssetId array)
        (requiredAssetCount: int)
        (startIndexInclusive: int64)
        (endIndexExclusive: int64)
        : seq<AssetId list> =
        seq {
            let n = assets.Length
            let k = requiredAssetCount

            if k >= 0 && k <= n && startIndexInclusive < endIndexExclusive then
                let indices = unrankCombinationIndices n k startIndexInclusive
                let mutable keepRunning = true
                let mutable currentIndex = startIndexInclusive

                while keepRunning && currentIndex < endIndexExclusive do
                    yield indices |> Array.map (fun i -> assets[i]) |> Array.toList
                    currentIndex <- currentIndex + 1L

                    if currentIndex < endIndexExclusive then
                        keepRunning <- moveToNextCombinationIndices indices n k
        }

    /// <summary>
    /// Gera combinações a partir de um índice global inicial, respeitando limite opcional.
    ///
    /// Ordem:
    /// 1) calcula total planejado de combinações,
    /// 2) aplica deslocamento inicial de retomada,
    /// 3) delega geração para janela indexada.
    /// </summary>
    /// <param name="config">Configuração da simulação.</param>
    /// <param name="assets">Lista de ativos disponíveis.</param>
    /// <param name="startIndexInclusive">Índice global inicial (inclusive).</param>
    /// <returns>Sequência de combinações a partir do ponto de retomada.</returns>
    let chooseCombinationsFrom
        (config: SimulationConfigs)
        (assets: AssetId list)
        (startIndexInclusive: int)
        : seq<AssetId list> =
        let n = List.length assets
        let k = config.RequiredAssetCount
        let totalCombinations = countCombinations n k

        let plannedCombinations =
            config.MaxCombinations
            |> Option.filter (fun limit -> limit > 0)
            |> Option.map int64
            |> Option.map (fun limit -> min totalCombinations limit)
            |> Option.defaultValue totalCombinations

        let startIndex = int64 (max 0 startIndexInclusive)

        if startIndex >= plannedCombinations then
            Seq.empty
        else
            chooseCombinationsByIndexWindow (assets |> List.toArray) k startIndex plannedCombinations

    let validateAssetsReturns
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
    /// Deriva semente inteira determinística para o PRNG de uma combinação.
    ///
    /// Ordem:
    /// 1) combina seed base e índice de combinação,
    /// 2) retorna inteiro hash estável para o stream da combinação.
    /// </summary>
    /// <param name="baseSeed">Semente base da simulação.</param>
    /// <param name="combinationIndex">Índice global da combinação.</param>
    /// <returns>Semente inteira derivada.</returns>
    let private deriveCombinationSeed (baseSeed: uint64) (combinationIndex: int) : int =
        HashCode.Combine(baseSeed, combinationIndex, 0x9E3779B9)

    /// <summary>
    /// Gera um vetor de pesos válidos.
    ///
    /// Ordem:
    /// 1) distribui soma restante slot a slot respeitando limites,
    /// 2) fecha último peso com restante exato,
    /// 3) retorna o vetor de pesos gerado.
    /// </summary>
    /// <param name="config">Configuração da simulação.</param>
    /// <param name="random">Gerador pseudo-aleatório já inicializado.</param>
    let private fillValidWeightVector
        (config: SimulationConfigs)
        (random: Random)
        : WeightVector =
        let target = vectorBuilder.Dense config.RequiredAssetCount
        let availableSlack = config.MaxWeightPerAsset - config.MinWeightPerAsset
        let totalSlack = 1.0 - (float config.RequiredAssetCount * config.MinWeightPerAsset)
        let lastIndex = config.RequiredAssetCount - 1

        let rec fillLoop (index: int) (remainingSlack: Weight) : unit =
            if index = lastIndex then
                target[index] <- config.MinWeightPerAsset + remainingSlack
            else
                let remainingSlots = config.RequiredAssetCount - index
                let minSlackForCurrent = max 0.0 (remainingSlack - (float (remainingSlots - 1) * availableSlack))
                let maxSlackForCurrent = min availableSlack remainingSlack
                let sampled = random.NextDouble()
                let slackForCurrent = minSlackForCurrent + sampled * (maxSlackForCurrent - minSlackForCurrent)
                target[index] <- config.MinWeightPerAsset + slackForCurrent
                fillLoop (index + 1) (remainingSlack - slackForCurrent)

        fillLoop 0 totalSlack
        target


    /// <summary>
    /// Avalia várias simulações de pesos para uma combinação de ativos.
    ///
    /// Ordem:
    /// 1) gera pesos aleatórios por iteração, 
    /// 2) valida pesos,
    /// 3) avalia métricas, 
    /// 4) agrega apenas o melhor resultado válido.
    /// </summary>
    /// <param name="config">Configuração da simulação.</param>
    /// <param name="combinationIndex">Índice global da combinação.</param>
    /// <param name="combinationOfAssets">Lista de ativos da combinação atual.</param>
    /// <param name="statistics">Estatísticas pré-calculadas para os ativos da combinação.</param>
    /// <returns>Some com melhor resultado válido da combinação ou None se nenhum candidato válido.</returns>
    let private evaluateCombinationOfAssets
        (config: SimulationConfigs)
        (statistics: Statistics)
        (combinationOfAssets: AssetId list)
        (combinationIndex: int)
        : SimulationResult option =
        let random = Random (deriveCombinationSeed config.Seed combinationIndex)

        let rec simulationLoop (simulationIndex: int) (bestResult: SimulationResult option) : SimulationResult option =
            if simulationIndex = config.SimulationsPerCombination then
                bestResult
            else
                let weights = fillValidWeightVector config random

                let nextBest =
                    match Calculations.evaluatePortfolio config.RiskFreeRate weights statistics.AnnualizedMeanByAsset statistics.Covariance with
                    | Error _ -> bestResult
                    | Ok sharpe ->
                        match bestResult with
                        | Some currentBest when currentBest.Sharpe >= sharpe -> bestResult
                        | _ ->
                            Some
                                {
                                    Assets = combinationOfAssets
                                    Weights = weights
                                    Sharpe = sharpe
                                }
                simulationLoop (simulationIndex + 1) nextBest
        simulationLoop 0 None

    /// <summary>
    /// Processa um lote de combinações em modo serial ou paralelo.
    ///
    /// Ordem:
    /// 1) resolve índice global de cada combinação,
    /// 2) extrai matriz de retornos por combinação,
    /// 3) avalia candidatos, 
    /// 4) agrega melhor resultado do lote.
    /// </summary>
    /// <param name="config">Configuração da simulação.</param>
    /// <param name="returnsByAsset">Mapa de retornos diários por ativo.</param>
    /// <param name="chunkIndex">Índice global do lote no universo de combinações.</param>
    /// <param name="chunkOfCombinationsOfAssets">Array de combinações a processar no lote.</param>
    /// <returns>Melhor resultado encontrado no lote ou None.</returns>
    let evaluateChunkOfCombinationsOfAssets
        (config: SimulationConfigs)
        (universe: Universe)
        (chunkOfCombinationsOfAssets: AssetId list array)
        (chunkIndex: int)
        : SimulationResult option =
        chunkOfCombinationsOfAssets
            |> Array.mapi (fun index combinationOfAssets ->
                    let globalIndex = chunkIndex + index
                    let statistics = Calculations.extractStatisticsOfAssets universe combinationOfAssets
                    evaluateCombinationOfAssets config statistics combinationOfAssets globalIndex
                )
            |> Array.fold pickBest None

    /// <summary>
    /// Executa a simulação de forma funcional, sem callbacks e sem mailbox.
    ///
    /// Ordem:
    /// 1) valida entradas,
    /// 2) prepara estatísticas do universo,
    /// 3) gera lotes de combinações,
    /// 4) avalia em modo serial ou paralelo,
    /// 5) reduz para o melhor resultado global.
    /// </summary>
    /// <param name="simulationConfig">Configurações funcionais da simulação.</param>
    /// <param name="executorConfig">Configurações operacionais de execução.</param>
    /// <param name="returnsByAsset">Mapa de retornos diários por ativo.</param>
    /// <returns>
    /// Ok com melhor resultado opcional ou Error com motivo de falha de validação.
    /// </returns>
    let run
        (simulationConfig: SimulationConfigs)
        (executorConfig: ExecutorConfig)
        (returnsByAsset: Map<AssetId, DailyReturn list>)
        : Result<SimulationResult option, string> =
        Configurations.validateBeforeSimulation simulationConfig executorConfig None returnsByAsset
        |> Result.map (fun _ ->
            let universe = Calculations.calculateUniverseStatistics returnsByAsset
            let evaluateChunk = evaluateChunkOfCombinationsOfAssets simulationConfig universe

            let workChunks =
                chooseCombinationsFrom simulationConfig universe.Assets 0
                |> Seq.chunkBySize executorConfig.CombinationChunkSize
                |> Seq.mapi (fun chunkIndex chunk ->
                    let chunkOffset = chunkIndex * executorConfig.CombinationChunkSize
                    chunkOffset, chunk)

            match executorConfig.Mode with
            | Serial ->
                workChunks
                |> Seq.fold (fun acc (chunkOffset, chunk) ->
                    let bestInChunk = evaluateChunk chunk chunkOffset
                    pickBest acc bestInChunk) None
            | Parallel ->
                workChunks
                |> Seq.chunkBySize (max 1 executorConfig.NumberWorkers)
                |> Seq.fold (fun acc window ->
                    window
                    |> Array.map (fun (chunkOffset, chunk) ->
                        async { return evaluateChunk chunk chunkOffset })
                    |> Async.Parallel
                    |> Async.RunSynchronously
                    |> Array.fold pickBest acc) None)