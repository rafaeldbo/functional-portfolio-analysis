module Backtest

open System
open System.IO
open System.Text.Json
open FsToolkit.ErrorHandling
open MathNet.Numerics.LinearAlgebra
open PortfolioAnalysis
open PortfolioAnalysis.Models

[<RequireQualifiedAccess>]
module Command =

    type Request =
        {
            InputCsv: string
            CheckpointJson: string
        }

    let private printBacktestResult (portfolio: Portfolio) (riskFreeRate: float) (returns: float) (volatility: float) (sharpe: float) =
        printfn "=== BACKTESTING RESULT ==="
        printfn "Ativos na carteira: %s" (String.Join(", ", portfolio.Assets))
        printfn "Taxa Livre de Risco (Anual): %.2f%%" (riskFreeRate * 100.0)
        printfn ""
        printfn "Performance no Backtest:"
        printfn "- Retorno Anualizado Esperado: %.2f%%" (returns * 100.0)
        printfn "- Volatilidade Anualizada: %.2f%%" (volatility * 100.0)
        printfn "- Sharpe Ratio: %.8f" sharpe
        printfn "==========================="

    let run (request: Request) : int =
        let executionResult = result {
            let! (_, _, configOpt, portfolioOpt) = Checkpoint.readResumeCheckpointData request.CheckpointJson
            let! portfolio = 
                portfolioOpt 
                |> Option.toResult "A carteira otimizada (bestGlobal) não estava presente no checkpoint."
            
            let riskFreeRate = 
                match configOpt with
                | Some cfg -> configOpt.Value.RiskFreeRate
                | None -> 0.05
            
            // Ler dados de mercado
            let! returnsByAsset = Data.AssetsDataset.readCsv request.InputCsv
            
            // Verificar se todos os ativos da carteira estão no dataset
            let missingAssets = 
                portfolio.Assets 
                |> List.filter (fun a -> not (Map.containsKey a returnsByAsset))
            
            if not missingAssets.IsEmpty then
                return! Error (sprintf "Os seguintes ativos não foram encontrados no %s: %s" request.InputCsv (String.Join(", ", missingAssets)))

            // Filtrar dataset para conter apenas os ativos da carteira selecionada
            let filteredReturns = 
                portfolio.Assets
                |> List.map (fun a -> a, Map.find a returnsByAsset)
                |> Map.ofList

            let universe = Calculations.calculateUniverseStatistics filteredReturns
            let combStats = Calculations.extractStatisticsOfAssets universe portfolio.Assets

            let annualizedReturn = portfolio.Weights * combStats.AnnualizedMeanByAsset
            let! annualizedVolatility = Calculations.annualizedPortifolioVolatility portfolio.Weights combStats.Covariance
            let! sharpe = Calculations.sharpeRatio riskFreeRate annualizedReturn annualizedVolatility

            return (portfolio, riskFreeRate, annualizedReturn, annualizedVolatility, sharpe)
        }

        match executionResult with
        | Error msg -> 
            eprintfn "Falha no backtest: %s" msg
            1
        | Ok printBacktestResult
            0
