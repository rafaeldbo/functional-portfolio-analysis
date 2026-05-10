namespace PortfolioAnalysis.Data

open System
open System.Collections.Generic
open System.Globalization
open System.IO
open FsToolkit.ErrorHandling
open PortfolioAnalysis
open PortfolioAnalysis.Models
open PortfolioAnalysis.Utils

[<RequireQualifiedAccess>]
module AssetsDataset =

    let private validateUniformLengths
        (returnsByAsset: Map<AssetId, DailyReturn list>)
        : Result<int, string> =
        let entries = returnsByAsset |> Map.toList

        match entries with
        | [] -> Error "Nenhum ativo foi informado."
        | (headAsset, headReturns) :: tailEntries ->
            let expectedLength = List.length headReturns

            if expectedLength = 0 then
                Error (sprintf "Ativo sem retornos diários: %s." headAsset)
            else
                let hasInvalid = List.exists (fun value -> Double.IsNaN value || Double.IsInfinity value)
                result {
                    if hasInvalid headReturns then
                        return! Error (sprintf "Retorno inválido detectado para %s." headAsset)
                    let inconsistentAsset =
                        tailEntries
                        |> List.tryPick (fun (asset, returns) ->
                            if List.isEmpty returns then
                                Some (sprintf "Ativo sem retornos diários: %s." asset)
                            elif List.length returns <> expectedLength then
                                Some
                                    (sprintf
                                        "Quantidade de retornos inconsistente para %s. Esperado %d, recebido %d."
                                        asset expectedLength (List.length returns)
                                    )
                            elif hasInvalid returns then
                                Some (sprintf "Retorno inválido detectado para %s." asset)
                            else
                                None
                        )
                    return!
                        match inconsistentAsset with
                        | Some message -> Error message
                        | None -> Ok expectedLength
                }

    let validate
        (returnsByAsset: Map<AssetId, DailyReturn list>)
        : Result<Map<AssetId, DailyReturn list>, string> =
        validateUniformLengths returnsByAsset
        |> Result.map (fun _ -> returnsByAsset)

    let toCsvLines
        (returnsByAsset: Map<AssetId, DailyReturn list>)
        : Result<string list, string> =
        result {
            let! validReturns = validate returnsByAsset
            let! returnsLength = validateUniformLengths validReturns

            let assets =
                validReturns
                |> Map.toList
                |> List.map fst
                |> List.sort

            let header = String.concat "," assets

            let rows =
                [ 0 .. returnsLength - 1 ]
                |> List.map (fun index ->
                    let values =
                        assets
                        |> List.map (fun asset ->
                            validReturns
                            |> Map.find asset
                            |> List.item index
                            |> fun value -> value.ToString("R", CultureInfo.InvariantCulture))

                    String.concat "," values)

            return header :: rows
        }

    let saveCsv
        (outputPath: string)
        (returnsByAsset: Map<AssetId, DailyReturn list>)
        : Result<string, string> =
        result {
            let! lines = toCsvLines returnsByAsset

            try
                let targetDirectory = Path.GetDirectoryName outputPath

                if String.IsNullOrWhiteSpace targetDirectory |> not then
                    Directory.CreateDirectory targetDirectory |> ignore

                File.WriteAllLines(outputPath, lines)
                return outputPath
            with ex ->
                return! Error (sprintf "Falha ao salvar CSV de retornos: %s" ex.Message)
        }

    let private parseAssetsRow
        (headerLine: string)
        : Result<AssetId list, string> =
        let columns =
            headerLine.Split(',')
            |> Array.map (fun value -> value.Trim())
            |> Array.toList

        match columns with
        | [] -> Error "Cabeçalho CSV ausente."
        | [ _ ] -> Error "O cabeçalho CSV precisa conter ao menos dois ativos."
        | rawAssets ->
            result {
                let! assets =
                    rawAssets
                    |> List.map AssetId.create
                    |> sequenceResults

                let duplicated =
                    assets
                    |> List.countBy id
                    |> List.tryFind (fun (_, count) -> count > 1)
                    |> Option.map fst

                match duplicated with
                | Some duplicatedAsset ->
                    return! Error (sprintf "Ativo duplicado no cabeçalho: %s." duplicatedAsset)
                | None ->
                    return assets
            }

    let private parseRawReturn
        (rawReturn: string)
        : Result<DailyReturn, string> =
        match Double.TryParse(rawReturn, NumberStyles.Float, CultureInfo.InvariantCulture) with
        | true, parsedValue -> DailyReturn.create parsedValue
        | false, _ -> Error (sprintf "Retorno inválido %s" rawReturn)

    let private parseDatasetRow
        (assets: AssetId list)
        (returnRow: string)
        : Result<DailyReturn list, string> =
        let rawReturns =
            returnRow.Split ','
            |> Array.map (fun value -> value.Trim())
            |> Array.toList

        let expectedValues = List.length assets
        let actualValues = List.length rawReturns

        if actualValues <> expectedValues then
            Error (sprintf "Quantidade de colunas invalida. Esperado %d, recebido %d." expectedValues actualValues)
        else
            rawReturns
            |> List.map parseRawReturn
            |> sequenceResults

    let fromCsvLines
        (lines: string list)
        : Result<Map<AssetId, DailyReturn list>, string> =
        match lines with
        | [] -> Error "Cabeçalho CSV ausente."
        | headerLine :: dataLines ->
            result {
                let! assets = parseAssetsRow headerLine

                let! parsedRows =
                    dataLines
                    |> List.map (parseDatasetRow assets)
                    |> sequenceResults

                if List.isEmpty parsedRows then
                    return! Error "Não há dados suficientes para retornos diários."

                let byAsset = Dictionary<AssetId, ResizeArray<DailyReturn>>()

                assets
                |> List.iter (fun asset -> byAsset[asset] <- ResizeArray())

                parsedRows
                |> List.iter (fun row ->
                    List.zip assets row
                    |> List.iter (fun (asset, dailyReturn) -> byAsset[asset].Add(dailyReturn)))

                let returnsByAsset =
                    assets
                    |> List.map (fun asset -> asset, byAsset[asset] |> Seq.toList)
                    |> Map.ofList

                return! validate returnsByAsset
            }

    let readCsv
        (inputPath: string)
        : Result<Map<AssetId, DailyReturn list>, string> =
        try
            File.ReadAllLines inputPath
            |> Array.toList
            |> fromCsvLines
        with ex ->
            Error (sprintf "Falha de I/O ao ler CSV de retornos: %s" ex.Message)
