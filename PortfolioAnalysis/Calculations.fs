namespace PortfolioAnalysis

open System
open FsToolkit.ErrorHandling
open MathNet.Numerics.LinearAlgebra
open PortfolioAnalysis.Models

/// Funções puras para cálculo de métricas de portfolio.
module Calculations =
    /// Número de dias úteis utilizado para anualização.
    let tradingDaysPerYear = 252.0
    let private sqrtTradingDaysPerYear = sqrt tradingDaysPerYear

    let private matrixBuilder = Matrix<float>.Build
    let private vectorBuilder = Vector<float>.Build

    /// mu = media(r * w) * 252, equivalente a w' * mu_anual_por_ativo.
    let private annualizedPortfolioReturn
        (weights: WeightVector)
        (annualizedMeanByAsset: Vector<float>)
        : float =
        weights * annualizedMeanByAsset

    /// variância = w' * C * w.
    let private portfolioVariance
        (weights: WeightVector)
        (covariance: ReturnMatrix)
        : float =
        weights * covariance * weights

    /// Monta a matriz de retornos no formato do enunciado: linhas = tempo, colunas = ativos.
    let private buildReturnsMatrix (returnsByAsset: Map<AssetId, DailyReturn list>) : AssetId list * ReturnMatrix =
        let assets, returnColumns =
            returnsByAsset
            |> Map.toList
            |> List.map (fun (asset, returns) -> asset, returns |> List.toArray)
            |> List.unzip

        let returnsMatrix =
            match returnColumns with
            | [] -> matrixBuilder.Dense(0, 0)
            | _ -> matrixBuilder.DenseOfColumnArrays returnColumns

        assets, returnsMatrix

    /// Calcula o vetor de retorno anualizado esperado por ativo.
    let private calculateAnnualizedMeanByAsset (returnsMatrix: ReturnMatrix) : Vector<float> =
        match returnsMatrix.RowCount, returnsMatrix.ColumnCount with
        | _, 0 -> vectorBuilder.Dense(0)
        | 0, assetCount -> vectorBuilder.Dense(assetCount, 0.0)
        | _ ->
            let dailyMeanByAsset = returnsMatrix.ColumnSums() / float returnsMatrix.RowCount
            dailyMeanByAsset * tradingDaysPerYear

    /// Calcula matriz de covariância entre ativos (colunas da matriz de retornos).
    let private calculateAssetCovariance (returnsMatrix: ReturnMatrix) : ReturnMatrix =
        match returnsMatrix.RowCount, returnsMatrix.ColumnCount with
        | _, 0 -> matrixBuilder.Dense(0, 0)
        | 0, assetCount
        | 1, assetCount -> matrixBuilder.Dense(assetCount, assetCount, 0.0)
        | _ ->
            let observations = returnsMatrix.RowCount
            let columnMeans = returnsMatrix.ColumnSums() / float observations

            // Centraliza os retornos subtraindo a média de cada coluna (ativo).
            let centeredReturns =
                matrixBuilder.Dense(
                    returnsMatrix.RowCount,
                    returnsMatrix.ColumnCount,
                    fun row col -> returnsMatrix[row, col] - columnMeans[col]
                )

            centeredReturns.Transpose() * centeredReturns / float (observations - 1)

    /// Prepara o Universo com estatísticas anuais a partir dos retornos diários por ativo.
    let calculateUniverseStatistics
        (returnsByAsset: Map<AssetId, DailyReturn list>)
        : Universe =
        let assets, returnsMatrix = buildReturnsMatrix returnsByAsset
        let annualizedMeanByAsset = calculateAnnualizedMeanByAsset returnsMatrix
        let covariance = calculateAssetCovariance returnsMatrix

        let indexByAsset =
            assets
            |> List.mapi (fun index asset -> asset, index)
            |> Map.ofList

        {
            Assets = assets
            IndexByAsset = indexByAsset
            Statistics =
                {
                    AnnualizedMeanByAsset = annualizedMeanByAsset
                    Covariance = covariance
                }
        }

    /// <summary>
    /// Extrai estatísticas de uma combinação a partir do Universo com estatísticas preparadas.
    /// </summary>
    /// <param name="universe">Universo com estatísticas preparadas.</param>
    /// <param name="assetsToExtract">Ativos da combinação na ordem desejada.</param>
    /// <returns>Estatísticas da combinação na mesma ordem dos ativos.</returns>
    let extractStatisticsOfAssets
        (universe: Universe)
        (assetsToExtract: AssetId list)
        : Statistics =
        let indices =
            assetsToExtract
            |> List.map (fun asset -> Map.find asset universe.IndexByAsset)
            |> List.toArray

        let annualizedMeanByAsset =
            indices
            |> Array.map (fun index -> universe.Statistics.AnnualizedMeanByAsset[index])
            |> vectorBuilder.DenseOfArray

        let covariance =
            matrixBuilder.Dense(
                indices.Length,
                indices.Length,
                fun row col -> universe.Statistics.Covariance[indices[row], indices[col]])

        {
            AnnualizedMeanByAsset = annualizedMeanByAsset
            Covariance = covariance
        }

    /// Calcula volatilidade anualizada a partir da variância do portfolio.
    /// Volatilidade anualizada = sqrt(variância) * sqrt(252).
    let annualizedPortifolioVolatility
        (weights: WeightVector)
        (covariance: ReturnMatrix)
        : Result<float, string> =
        if covariance.RowCount <> covariance.ColumnCount || weights.Count <> covariance.RowCount then
            Error "Dimensão inválida entre vetor de pesos e matriz de covariância."
        else
            let variance = portfolioVariance weights covariance

            if Double.IsNaN variance || Double.IsInfinity variance || variance < 0.0 then
                Error (sprintf "Volatilidade inválida para cálculo de Sharpe: %.8f." variance)
            else
                (sqrt variance) * sqrtTradingDaysPerYear |> Ok

    /// Calcula Sharpe ratio anualizado. Formula (mu - rf) / sigma
    let sharpeRatio (riskFreeRate: float) (annualizedReturn: float) (annualizedVolatility: float) : Result<float, string> =
        if annualizedVolatility <= 0.0 || Double.IsNaN annualizedVolatility || Double.IsInfinity annualizedVolatility then
            Error (sprintf "Volatilidade inválida para cálculo de Sharpe: %.8f." annualizedVolatility)
        else
            Ok ((annualizedReturn - riskFreeRate) / annualizedVolatility)

    /// <summary>
    /// Avalia portfolio a partir de pesos e estatísticas anuais pré-processadas.
    ///
    /// Ordem:
    /// 1) calcula retorno (mu) anualizado, 
    /// 2) calcula volatilidade (sigma) anualizada,
    /// 3) calcula Sharpe,
    /// </summary>
    /// <param name="riskFreeRate">Taxa livre de risco anual.</param>
    /// <param name="weightVector">Vetor de pesos do portfolio.</param>
    /// <param name="annualizedMeanByAsset">Vetor de retorno anualizado esperado por ativo.</param>
    /// <param name="covariance">Matriz de covariância dos ativos.</param>
    /// <returns>Ok com Sharpe ratio ou Error com falha no pipeline de cálculo.</returns>
    let evaluatePortfolio
        (riskFreeRate: float)
        (weightVector: WeightVector)
        (annualizedMeanByAsset: Vector<float>)
        (covariance: ReturnMatrix)
        : Result<Sharpe, string> =
        if weightVector.Count <> annualizedMeanByAsset.Count then
            Error "Dimensão inválida entre vetor de pesos e vetor de retorno anualizado por ativo."
        else
            result {
                let annualizedReturn = annualizedPortfolioReturn weightVector annualizedMeanByAsset
                let! annualizedVolatility = annualizedPortifolioVolatility weightVector covariance
                return! sharpeRatio riskFreeRate annualizedReturn annualizedVolatility
            }
