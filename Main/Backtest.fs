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

    let private readBestPortfolio (checkpointFile: string) : Result<Portfolio * float, string> =
        if not (File.Exists checkpointFile) then
            Error (sprintf "Arquivo de checkpoint não encontrado: %s" checkpointFile)
        else
            try
                let content = File.ReadAllText checkpointFile
                use doc = JsonDocument.Parse content
                let root = doc.RootElement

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
                        |> Vector<Weight>.Build.DenseOfArray
                    
                    let riskFreeRate =
                        match root.TryGetProperty "simulationConfig" with
                        | true, config when config.ValueKind = JsonValueKind.Object ->
                            match config.TryGetProperty "riskFreeRate" with
                            | true, rf -> rf.GetDouble()
                            | _ -> 0.05
                        | _ -> 0.05

                    Ok ({ Assets = assets; Weights = weights }, riskFreeRate)
                | _ -> Error "Campo 'bestGlobal' ausente no checkpoint."
            with ex ->
                Error (sprintf "Falha ao ler checkpoint: %s" ex.Message)

    let private printBacktestResult (originalSharpe: string) (portfolio: Portfolio) (riskFreeRate: float) (returns: float) (volatility: float) (sharpe: float) =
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
            let! (portfolio, riskFreeRate) = readBestPortfolio request.CheckpointJson
            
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
        | Ok (port, rf, ret, vol, sharpe) ->
            printBacktestResult "N/A" port rf ret vol sharpe
            0
