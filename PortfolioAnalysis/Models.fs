namespace PortfolioAnalysis

open System
open MathNet.Numerics.LinearAlgebra

module Models =
    /// Identificador de ativo no domínio, encapsulado para evitar uso direto de `string`.
    type AssetId = string

    /// Retorno diário de um ativo, encapsulado para garantir invariantes.
    type DailyReturn = float

    /// Ponto de preço ajustado para uma data.
    type PricePoint =
        {
            /// Data do preço.
            Date: DateOnly
            /// Preço de fechamento ajustado.
            AdjustedClose: decimal
        }

    /// Série temporal de preços para um ativo.
    type AssetSeries =
        {
            /// Identificador do ativo.
            Asset: AssetId
            /// Lista de pontos de preço em ordem temporal esperada pelo consumidor.
            Prices: PricePoint list
        }


    /// Peso individual de um ativo no portfólio.
    type Weight = float

    /// Vetor de pesos usado no núcleo numérico.
    type WeightVector = Vector<Weight>

    /// Índice de Sharpe.
    type Sharpe = float

    /// Vetor de retornos diários da carteira.
    type ReturnVector = Vector<float>

    /// Matriz de retornos/covariância usada no núcleo numérico.
    type ReturnMatrix = Matrix<float>

    /// Modo de execução da avaliação das combinações.
    type SimulationMode =
        | Serial
        | Parallel

    /// Configurações que impactam diretamente o resultado da simulação.
    type SimulationConfigs =
        {
            /// Quantidade de ativos por carteira (20 no cenário principal do enunciado).
            RequiredAssetCount: int
            /// Quantidade de vetores de pesos testados por combinação de ativos.
            SimulationsPerCombination: int
            /// Limite opcional de combinações para permitir amostragem do espaço de busca.
            MaxCombinations: int option
            /// Taxa livre de risco anual usada no Sharpe.
            RiskFreeRate: float
            /// Tolerância numérica para validação da soma dos pesos.
            WeightTolerance: float
            /// Semente base para tornar a simulação reproduzível.
            Seed: uint64
            /// Definição de peso mínimo permitido por ativo para evitar concentração excessiva. --- IGNORE ---
            MinWeightPerAsset: float
            /// Definição de peso máximo permitido por ativo para garantir diversidade na carteira.
            MaxWeightPerAsset: float
        }

    /// Configurações operacionais da execução (não alteram a função objetivo da simulação).
    type ExecutorConfig =
        {
            /// Quantidade de combinações avaliadas por lote.
            CombinationChunkSize: int
            /// Define se a avaliação por lote é serial ou paralela.
            Mode: SimulationMode
            /// Grau de paralelismo aplicado ao processamento de lotes.
            NumberWorkers: int
            /// Periodicidade de checkpoint em quantidade de lotes reduzidos.
            CheckpointEveryChunks: int
        }

    /// Representação de uma carteira, composta por uma lista de ativos e seus pesos correspondentes.
    type Portfolio =
        {
            Assets: AssetId list
            Weights: WeightVector
        }

    /// Resultado final da melhor carteira encontrada na simulação.
    type SimulationResult =
        {
            Assets: AssetId list
            Weights: WeightVector
            Sharpe: Sharpe
        }

    /// Estatísticas de um conjunto de ativos, pré-processadas para reuso em múltiplas avaliações de portfólio.
    type Statistics =
        {
            AnnualizedMeanByAsset: Vector<float>
            Covariance: ReturnMatrix
        }

    /// Estrutura preparada com estatísticas do universo de ativos para reuso.
    type Universe =
        {
            Assets: AssetId list
            IndexByAsset: Map<AssetId, int>
            Statistics: Statistics
        }

