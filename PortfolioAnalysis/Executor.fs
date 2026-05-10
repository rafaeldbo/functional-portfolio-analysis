namespace PortfolioAnalysis

open System.Collections.Generic
open PortfolioAnalysis.Models
open PortfolioAnalysis.Utils

/// <summary>
/// Orquestra a execução das simulações em modo serial ou paralelo,
/// agregando progresso e melhor resultado global.
/// </summary>
module Executor =
    /// <summary>
    /// Estado de progresso exposto ao chamador durante a execução.
    /// </summary>
    type SimulationProgress =
        {
            /// <summary>Fronteira segura de combinações processadas para retomada.</summary>
            ProcessedCombinations: int
            /// <summary>Melhor resultado global conhecido até o ponto atual.</summary>
            BestGlobal: SimulationResult option
        }

    type private ReductionState =
        {
            ProcessedChunkCount: int
            Progress: SimulationProgress
        }

    /// <summary>
    /// Unidade de trabalho processada por um worker.
    /// </summary>
    type private WorkChunk =
        {
            /// <summary>Índice sequencial do lote dentro da execução.</summary>
            SequenceIndex: int
            /// <summary>Índice global inicial das combinações deste lote.</summary>
            ChunkOffset: int
            /// <summary>Combinações de ativos a serem avaliadas neste lote.</summary>
            Combinations: AssetId list array
        }

    /// <summary>
    /// Mensagens aceitas pelo distribuidor de trabalho.
    /// </summary>
    type private DistributorMessage =
        /// <summary>Solicita o próximo lote disponível na fila.</summary>
        | TryDequeue of AsyncReplyChannel<WorkChunk option>

    /// <summary>
    /// Mensagens aceitas pelo agregador de resultados.
    /// </summary>
    type private AggregatorMessage =
        /// <summary>Publica resultado de um lote concluído por um worker.</summary>
        | ChunkEvaluated of WorkChunk * SimulationResult option
        /// <summary>Solicita snapshot do estado agregado atual.</summary>
        | GetSnapshot of AsyncReplyChannel<SimulationProgress>

    /// <summary>
    /// Constrói um valor de progresso de forma centralizada.
    /// </summary>
    /// <param name="processedCombinations">Fronteira contígua de combinações processadas.</param>
    /// <param name="bestGlobal">Melhor resultado global conhecido.</param>
    /// <returns>Snapshot de progresso consolidado.</returns>
    let private buildProgress
        (processedCombinations: int)
        (bestGlobal: SimulationResult option)
        : SimulationProgress =
        {
            ProcessedCombinations = processedCombinations
            BestGlobal = bestGlobal
        }

    /// <summary>
    /// Executa a simulação com redução incremental de progresso.
    ///
    /// Fluxo:
    /// 1) gera lotes de combinações,
    /// 2) processa em modo serial ou paralelo,
    /// 3) consolida progresso para checkpoint,
    /// 4) retorna melhor resultado global.
    /// </summary>
    /// <param name="simulationConfig">Configuração funcional da simulação.</param>
    /// <param name="executorConfig">Configuração operacional do executor.</param>
    /// <param name="resumeFromCombinationIndex">Índice global inicial para retomada.</param>
    /// <param name="universe">Universo com estatísticas pré-calculadas.</param>
    /// <param name="onProgress">Callback de progresso/checkpoint.</param>
    /// <param name="initialBestGlobal">Melhor resultado inicial restaurado de checkpoint.</param>
    /// <returns>Melhor resultado global encontrado, quando existir.</returns>
    let private simulationWithReducer
        (simulationConfig: SimulationConfigs)
        (executorConfig: ExecutorConfig)
        (resumeFromCombinationIndex: int)
        (universe: Universe)
        (onProgress: SimulationProgress -> unit)
        (initialBestGlobal: SimulationResult option)
        : SimulationResult option =
        let parallelism =
            match executorConfig.Mode with
            | Serial -> 1
            | Parallel -> max 1 executorConfig.NumberWorkers

        let evaluateChunkOfUniverse = Simulations.evaluateChunkOfCombinationsOfAssets simulationConfig universe

        let resumeChunkCount =
            if executorConfig.CombinationChunkSize > 0 then
                resumeFromCombinationIndex / executorConfig.CombinationChunkSize
            else
                0

        let workChunks =
            Simulations.chooseCombinationsFrom simulationConfig universe.Assets resumeFromCombinationIndex
            |> Seq.chunkBySize executorConfig.CombinationChunkSize
            |> Seq.mapi (fun chunkIndex chunk ->
                {
                    SequenceIndex = chunkIndex + resumeChunkCount
                    ChunkOffset = resumeFromCombinationIndex + (chunkIndex * executorConfig.CombinationChunkSize)
                    Combinations = chunk
                })

        /// Reduz um resultado de lote no estado acumulado e dispara checkpoint quando necessário.
        let reduceOne
            (acc: ReductionState)
            (processedCombinations: int)
            (bestInChunk: SimulationResult option)
            : ReductionState =
            let processedChunkCount = acc.ProcessedChunkCount + 1
            let bestGlobal = pickBest acc.Progress.BestGlobal bestInChunk
            let progress = buildProgress processedCombinations bestGlobal

            if processedChunkCount % executorConfig.CheckpointEveryChunks = 0 then
                onProgress progress

            {
                ProcessedChunkCount = processedChunkCount
                Progress = progress
            }

        /// Estado inicial respeitando possível retomada por checkpoint.
        let initialState : ReductionState =
            {
                ProcessedChunkCount = resumeChunkCount
                Progress = buildProgress resumeFromCombinationIndex initialBestGlobal
            }

        /// Caminho serial: processa e reduz cada lote na ordem natural.
        let processSerial () : SimulationProgress =
            workChunks
            |> Seq.fold (fun state workChunk ->
                let bestInChunk = evaluateChunkOfUniverse workChunk.Combinations workChunk.ChunkOffset
                let chunkEnd = workChunk.ChunkOffset + Array.length workChunk.Combinations
                reduceOne state chunkEnd bestInChunk) initialState
            |> fun state -> state.Progress

        /// Caminho paralelo com mailbox:
        /// - distribuidor entrega lotes para workers sob demanda,
        /// - agregador consolida resultados fora de ordem,
        /// - fronteira contígua garante retomada segura por combinação.
        let processParallel () : SimulationProgress =
            let distributor =
                MailboxProcessor.Start(fun inbox ->
                    let chunksEnumerator = workChunks.GetEnumerator()

                    let rec loop () =
                        async {
                            let! message = inbox.Receive()

                            match message with
                            | TryDequeue reply ->
                                let nextChunk =
                                    if chunksEnumerator.MoveNext() then
                                        Some chunksEnumerator.Current
                                    else
                                        None

                                reply.Reply nextChunk
                                return! loop ()
                        }

                    loop ())

            let aggregator =
                MailboxProcessor.Start(fun inbox ->
                    // Armazena o índice final dos lotes concluídos ainda não contíguos.
                    let completedChunkEnds = Dictionary<int, int>()

                    let rec loop
                        (state: ReductionState)
                        (nextContiguousChunk: int)
                        (contiguousProcessedCombinations: int)
                        =
                        async {
                            let! message = inbox.Receive()

                            match message with
                            | ChunkEvaluated (workChunk, bestInChunk) ->
                                let chunkEnd = workChunk.ChunkOffset + Array.length workChunk.Combinations
                                completedChunkEnds[workChunk.SequenceIndex] <- chunkEnd

                                // Avança a fronteira somente enquanto houver sequência contígua concluída.
                                let mutable frontierChunk = nextContiguousChunk
                                let mutable frontierCombinations = contiguousProcessedCombinations
                                let mutable keepAdvancing = true

                                while keepAdvancing do
                                    match completedChunkEnds.TryGetValue frontierChunk with
                                    | true, endExclusive ->
                                        frontierCombinations <- endExclusive
                                        completedChunkEnds.Remove frontierChunk |> ignore
                                        frontierChunk <- frontierChunk + 1
                                    | false, _ ->
                                        keepAdvancing <- false

                                let nextState = reduceOne state frontierCombinations bestInChunk
                                return! loop nextState frontierChunk frontierCombinations
                            | GetSnapshot reply ->
                                reply.Reply state.Progress
                                return! loop state nextContiguousChunk contiguousProcessedCombinations
                        }

                    loop initialState resumeChunkCount resumeFromCombinationIndex)

            /// Worker que consome lotes continuamente até esgotar a fila.
            let worker (_: int) =
                let rec workLoop () =
                    async {
                        let! nextChunk = distributor.PostAndAsyncReply TryDequeue

                        match nextChunk with
                        | None ->
                            return ()
                        | Some workChunk ->
                            let bestInChunk = evaluateChunkOfUniverse workChunk.Combinations workChunk.ChunkOffset
                            aggregator.Post(ChunkEvaluated(workChunk, bestInChunk))
                            return! workLoop ()
                    }

                workLoop ()

            [| 1 .. parallelism |]
            |> Array.map worker
            |> Async.Parallel
            |> Async.RunSynchronously
            |> ignore

            // Snapshot final do estado consolidado.
            aggregator.PostAndReply GetSnapshot

        /// Escolhe estratégia conforme modo configurado.
        let finalState =
            match executorConfig.Mode with
            | Serial -> processSerial ()
            | Parallel -> processParallel ()

        let completedState =
            buildProgress
                finalState.ProcessedCombinations
                finalState.BestGlobal

        onProgress completedState

        finalState.BestGlobal

    /// <summary>
    /// Ponto de entrada de execução com callback de progresso.
    ///
    /// Valida parâmetros, prepara estatísticas do universo e delega para o executor.
    /// </summary>
    /// <param name="simulationConfig">Configuração funcional da simulação.</param>
    /// <param name="executorConfig">Configuração operacional da execução.</param>
    /// <param name="resumeFromCombinationIndex">Índice de combinação para retomada.</param>
    /// <param name="onProgress">Callback de progresso.</param>
    /// <param name="initialBestGlobal">Melhor resultado inicial (opcional).</param>
    /// <param name="returnsByAsset">Mapa de retornos por ativo.</param>
    /// <returns>
    /// Ok com melhor resultado global opcional ou Error com mensagem de validação/execução.
    /// </returns>
    let runWithProgress
        (simulationConfig: SimulationConfigs)
        (executorConfig: ExecutorConfig)
        (resumeFromCombinationIndex: int)
        (onProgress: SimulationProgress -> unit)
        (initialBestGlobal: SimulationResult option)
        (returnsByAsset: Map<AssetId, DailyReturn list>)
        : Result<SimulationResult option, string> =
        Configurations.validateBeforeSimulation simulationConfig executorConfig (Some resumeFromCombinationIndex) returnsByAsset
        |> Result.map (fun _ ->
            let universeStatistics = Calculations.calculateUniverseStatistics returnsByAsset
            simulationWithReducer simulationConfig executorConfig resumeFromCombinationIndex universeStatistics onProgress initialBestGlobal)

    /// <summary>
    /// Reconstrói o melhor resultado persistido em checkpoint quando os dados ainda são compatíveis.
    /// </summary>
    /// <param name="riskFreeRate">Taxa livre de risco anual.</param>
    /// <param name="returnsByAsset">Mapa de retornos por ativo.</param>
    /// <param name="assets">Lista de ativos da carteira do checkpoint.</param>
    /// <param name="weights">Vetor de pesos da carteira do checkpoint.</param>
    /// <returns>
    /// Some com resultado reconstruído quando consistente, ou None quando incompatível/inválido.
    /// </returns>
    let restoreCheckpointBestGlobal
        (riskFreeRate: float)
        (returnsByAsset: Map<AssetId, DailyReturn list>)
        (assets: AssetId list)
        (weights: WeightVector)
        : SimulationResult option =
        if List.length assets <> weights.Count then
            None
        elif assets |> List.forall (fun asset -> Map.containsKey asset returnsByAsset) |> not then
            None
        else
            let universe = Calculations.calculateUniverseStatistics returnsByAsset
            let statistics = Calculations.extractStatisticsOfAssets universe assets

            match Calculations.evaluatePortfolio riskFreeRate weights statistics.AnnualizedMeanByAsset statistics.Covariance with
            | Error _ -> None
            | Ok sharpe -> Some { Assets = assets ; Weights = weights ; Sharpe = sharpe }
