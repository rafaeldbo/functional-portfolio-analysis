namespace PortfolioAnalysis.Data

open System
open System.Net
open System.Net.Http
open FSharp.Data
open FsToolkit.ErrorHandling
open PortfolioAnalysis
open PortfolioAnalysis.Models
open PortfolioAnalysis.Utils

[<RequireQualifiedAccess>]
module YahooFinanceAPI =
    [<Literal>]
    let BaseEndpoint = "https://query1.finance.yahoo.com/v8/finance"

type YahooFinanceSettings =
    {
        StartDate: DateOnly
        EndDate: DateOnly
        Interval: string
        MaxRetries: int
        InitialBackoffMs: int
        MaxParallelDownloads: int
        TimeoutSeconds: int
        UserAgent: string
    }

type YahooFinanceSettingsOptions =
    {
        Interval: string option
        MaxRetries: int option
        InitialBackoffMs: int option
        MaxParallelDownloads: int option
        TimeoutSeconds: int option
        UserAgent: string option
    }

[<RequireQualifiedAccess>]
module YahooFinanceSettings =

    let defaults (startDate: DateOnly) (endDate: DateOnly) : YahooFinanceSettings =
        {
            StartDate = startDate
            EndDate = endDate
            Interval = "1d"
            MaxRetries = 5
            InitialBackoffMs = 500
            MaxParallelDownloads = 2
            TimeoutSeconds = 30
            UserAgent = "Mozilla/5.0 (compatible; PortfolioAnalysis/1.0)"
        }

    let create
        (startDate: DateOnly)
        (endDate: DateOnly)
        (options: YahooFinanceSettingsOptions)
        : Result<YahooFinanceSettings, string> =
        result {
            if startDate > endDate then
                return! Error "A data inicial nao pode ser maior que a data final."

            let defaults = defaults startDate endDate
            let interval = options.Interval |> Option.defaultValue defaults.Interval
            let userAgent = options.UserAgent |> Option.defaultValue defaults.UserAgent
            let maxRetries = options.MaxRetries |> Option.defaultValue defaults.MaxRetries
            let initialBackoffMs = options.InitialBackoffMs |> Option.defaultValue defaults.InitialBackoffMs
            let maxParallelDownloads = options.MaxParallelDownloads |> Option.defaultValue defaults.MaxParallelDownloads
            let timeoutSeconds = options.TimeoutSeconds |> Option.defaultValue defaults.TimeoutSeconds

            if String.IsNullOrWhiteSpace interval then
                return! Error "O parâmetro 'interval' nao pode ser vazio."

            if String.IsNullOrWhiteSpace userAgent then
                return! Error "O parâmetro 'user-agent' nao pode ser vazio."

            let! validRetries = ensurePositiveInt "retries" maxRetries
            let! validBackoffMs = ensurePositiveInt "backoff-ms" initialBackoffMs
            let! validParallelDownloads = ensurePositiveInt "parallel-downloads" maxParallelDownloads
            let! validTimeoutSeconds = ensurePositiveInt "timeout" timeoutSeconds

            return
                {
                    StartDate = startDate
                    EndDate = endDate
                    Interval = interval
                    MaxRetries = validRetries
                    InitialBackoffMs = validBackoffMs
                    MaxParallelDownloads = validParallelDownloads
                    TimeoutSeconds = validTimeoutSeconds
                    UserAgent = userAgent
                }
        }

[<RequireQualifiedAccess>]
module YahooFinance =

    let private toUnixStartOfDay (date: DateOnly) : int64 =
        let utcDate = DateTime(date.Year, date.Month, date.Day, 0, 0, 0, DateTimeKind.Utc)
        DateTimeOffset(utcDate).ToUnixTimeSeconds()

    let private toUnixEndExclusive (date: DateOnly) : int64 =
        date.AddDays(1)
        |> toUnixStartOfDay

    let private buildChartUrl (settings: YahooFinanceSettings) (asset: AssetId) : string =
        let normalizedBase = YahooFinanceAPI.BaseEndpoint.TrimEnd('/')
        let period1 = toUnixStartOfDay settings.StartDate
        let period2 = toUnixEndExclusive settings.EndDate
        let encodedSymbol = Uri.EscapeDataString(asset)

        sprintf
            "%s/chart/%s?period1=%d&period2=%d&interval=%s&events=history&includeAdjustedClose=true"
            normalizedBase
            encodedSymbol
            period1
            period2
            settings.Interval

    let private fetchJsonFromApi
        (httpClient: HttpClient)
        (settings: YahooFinanceSettings)
        (asset: AssetId)
        : Async<Result<string, string>> =
        async {
            try
                let url = buildChartUrl settings asset
                let random = Random.Shared

                let rec requestWithRetry (attempt: int) : Async<Result<string, string>> =
                    async {
                        use! response = httpClient.GetAsync(url) |> Async.AwaitTask

                        if response.IsSuccessStatusCode then
                            let! jsonText = response.Content.ReadAsStringAsync() |> Async.AwaitTask
                            return Ok jsonText
                        else
                            let statusCode = int response.StatusCode
                            let isRetryable =
                                response.StatusCode = HttpStatusCode.TooManyRequests
                                || response.StatusCode = HttpStatusCode.ServiceUnavailable
                                || response.StatusCode = HttpStatusCode.BadGateway
                                || response.StatusCode = HttpStatusCode.GatewayTimeout

                            if isRetryable && attempt < settings.MaxRetries then
                                let exponentialFactor = pown 2 attempt
                                let backoffBase = settings.InitialBackoffMs * exponentialFactor
                                let jitter = random.Next(80, 320)
                                let delayMs = backoffBase + jitter
                                do! Async.Sleep delayMs
                                return! requestWithRetry (attempt + 1)
                            else
                                return
                                    Error
                                        (sprintf
                                            "Erro HTTP ao baixar %s: status=%d tentativa=%d"
                                            asset
                                            statusCode
                                            (attempt + 1))
                    }

                return! requestWithRetry 0
            with ex ->
                return Error (sprintf "Falha de rede para %s: %s" asset ex.Message)
        }

    let private tryGetProperty (propertyName: string) (json: JsonValue) : JsonValue option =
        match json with
        | JsonValue.Record fields ->
            fields
            |> Array.tryPick (fun (name, value) ->
                if String.Equals(name, propertyName, StringComparison.Ordinal) then
                    Some value
                else
                    None)
        | _ -> None

    let private tryGetArray (json: JsonValue) : JsonValue list option =
        match json with
        | JsonValue.Array values -> Some (values |> Array.toList)
        | _ -> None

    let private tryHeadFromArray (json: JsonValue) : JsonValue option =
        match tryGetArray json with
        | Some (head :: _) -> Some head
        | Some []
        | None -> None

    let private tryGetPath (path: string list) (json: JsonValue) : JsonValue option =
        path
        |> List.fold (fun current propertyName -> current |> Option.bind (tryGetProperty propertyName)) (Some json)

    let private toInt64Option (value: JsonValue) : int64 option =
        match value with
        | JsonValue.Number number ->
            try
                Some (Convert.ToInt64(number))
            with _ ->
                None
        | JsonValue.Float floatNumber when not (Double.IsNaN floatNumber || Double.IsInfinity floatNumber) ->
            Some (int64 floatNumber)
        | _ -> None

    let private toDecimalOption (value: JsonValue) : decimal option =
        match value with
        | JsonValue.Number number -> Some number
        | JsonValue.Float floatNumber when not (Double.IsNaN floatNumber || Double.IsInfinity floatNumber) ->
            Some (decimal floatNumber)
        | _ -> None

    let private parseResultNode (asset: AssetId) (root: JsonValue) : Result<JsonValue, string> =
        match tryGetPath [ "chart"; "result" ] root with
        | Some chartResultArray ->
            match tryHeadFromArray chartResultArray with
            | Some resultNode -> Ok resultNode
            | None -> Error (sprintf "Ativo nao encontrado: %s" asset)
        | None ->
            Error (sprintf "Resposta invalida da API para %s: chart.result ausente" asset)

    let private parseTimestamps (asset: AssetId) (resultNode: JsonValue) : Result<int64 list, string> =
        match tryGetPath [ "timestamp" ] resultNode with
        | None -> Error (sprintf "Campo timestamp ausente para %s" asset)
        | Some timestampsJson ->
            match tryGetArray timestampsJson with
            | None -> Error (sprintf "timestamp nao e um array para %s" asset)
            | Some timestamps ->
                let parsed = timestamps |> List.choose toInt64Option

                if List.isEmpty parsed then
                    Error (sprintf "Sem timestamps validos para %s" asset)
                else
                    Ok parsed

    let private parsePriceArray (asset: AssetId) (resultNode: JsonValue) : Result<decimal option list, string> =
        let adjustedClosePath = [ "indicators"; "adjclose" ]
        let quoteClosePath = [ "indicators"; "quote" ]

        let tryExtractPriceValues (rootPath: string list) (fieldName: string) : decimal option list option =
            rootPath
            |> fun path -> tryGetPath path resultNode
            |> Option.bind tryHeadFromArray
            |> Option.bind (tryGetProperty fieldName)
            |> Option.bind tryGetArray
            |> Option.map (List.map toDecimalOption)

        match tryExtractPriceValues adjustedClosePath "adjclose" with
        | Some prices -> Ok prices
        | None ->
            match tryExtractPriceValues quoteClosePath "close" with
            | Some fallbackPrices -> Ok fallbackPrices
            | None -> Error (sprintf "Nao foi possivel ler adjclose/close para %s" asset)

    let private toDateOnlyUtc (unixSeconds: int64) : DateOnly =
        DateTimeOffset.FromUnixTimeSeconds(unixSeconds).UtcDateTime
        |> DateOnly.FromDateTime

    let private buildPricePoints
        (asset: AssetId)
        (settings: YahooFinanceSettings)
        (timestamps: int64 list)
        (prices: decimal option list)
        : Result<PricePoint list, string> =
        let points =
            Seq.zip timestamps prices
            |> Seq.choose (fun (timestamp, maybePrice) ->
                match maybePrice with
                | Some adjustedClose ->
                    let date = toDateOnlyUtc timestamp

                    if date >= settings.StartDate && date <= settings.EndDate then
                        Some { Date = date; AdjustedClose = adjustedClose }
                    else
                        None
                | None -> None)
            |> Seq.sortBy (fun point -> point.Date)
            |> Seq.distinctBy (fun point -> point.Date)
            |> Seq.toList

        if List.isEmpty points then
            Error (sprintf "Nenhum preco valido encontrado para %s." asset)
        else
            Ok points

    let private parseAssetSeries
        (asset: AssetId)
        (settings: YahooFinanceSettings)
        (jsonText: string)
        : Result<AssetSeries, string> =
        try
            let root = JsonValue.Parse jsonText

            result {
                let! resultNode = parseResultNode asset root
                let! timestamps = parseTimestamps asset resultNode
                let! prices = parsePriceArray asset resultNode
                let! points = buildPricePoints asset settings timestamps prices

                return { Asset = asset; Prices = points }
            }
        with ex ->
            Error (sprintf "Falha durante o parse do JSON de %s: %s" asset ex.Message)

    let fetchAssetSeries
        (httpClient: HttpClient)
        (settings: YahooFinanceSettings)
        (asset: AssetId)
        : Async<Result<AssetSeries, string>> =
        async {
            let! jsonResult = fetchJsonFromApi httpClient settings asset

            return
                result {
                    let! jsonText = jsonResult
                    return! parseAssetSeries asset settings jsonText
                }
        }

    let private normalizeTickers (tickers: string list) : Result<AssetId list, string> =
        if List.isEmpty tickers then
            Error "Nenhum ticker foi informado para download."
        else
            result {
                let! assets =
                    tickers
                    |> List.map AssetId.create
                    |> sequenceResults

                return List.distinct assets
            }

    let private alignSeriesOnSharedCalendar (seriesByAsset: AssetSeries list) : Result<AssetSeries list, string> =
        let calendarIntersection =
            seriesByAsset
            |> List.map (fun series ->
                series.Prices
                |> List.map (fun point -> point.Date)
                |> Set.ofList)
            |> function
                | [] -> Set.empty
                | firstCalendar :: remainingCalendars ->
                    remainingCalendars
                    |> List.fold Set.intersect firstCalendar

        if List.isEmpty seriesByAsset then
            Error "Nenhuma serie recebida para alinhamento."
        elif Set.isEmpty calendarIntersection then
            Error "As series nao possuem interseção de datas."
        else
            let orderedCalendar =
                calendarIntersection
                |> Set.toList
                |> List.sort

            let alignSingleSeries (series: AssetSeries) : Result<AssetSeries, string> =
                let byDate =
                    series.Prices
                    |> List.map (fun point -> point.Date, point)
                    |> Map.ofList

                let alignedPrices =
                    orderedCalendar
                    |> List.choose (fun date -> Map.tryFind date byDate)

                if List.length alignedPrices <> List.length orderedCalendar then
                    let missingDate =
                        orderedCalendar
                        |> List.find (fun date -> Map.containsKey date byDate |> not)

                    Error (sprintf "Preco ausente para %s na data %s." series.Asset (missingDate.ToString("yyyy-MM-dd")))
                else
                    Ok { series with Prices = alignedPrices }

            seriesByAsset
            |> List.map alignSingleSeries
            |> sequenceResults

    let private toDailyReturn (asset: AssetId) (previousPrice: decimal, currentPrice: decimal) : Result<DailyReturn, string> =
        if previousPrice <= 0.0M then
            Error (sprintf "Preço invalido para calculo de retorno em %s." asset)
        else
            let rawReturn = float ((currentPrice / previousPrice) - 1.0M)
            DailyReturn.create rawReturn
            |> Result.mapError (fun message -> sprintf "Retorno invalido para %s: %s" asset message)

    let private toDailyReturnsByAsset (series: AssetSeries) : Result<AssetId * DailyReturn list, string> =
        result {
            let sortedPoints = series.Prices |> List.sortBy (fun point -> point.Date)

            if List.length sortedPoints < 2 then
                return! Error (sprintf "Serie insuficiente para calcular retornos de %s." series.Asset)

            let! dailyReturns =
                sortedPoints
                |> List.map (fun point -> point.AdjustedClose)
                |> List.pairwise
                |> List.map (toDailyReturn series.Asset)
                |> sequenceResults

            return series.Asset, dailyReturns
        }

    let fetchSeries
        (httpClient: HttpClient)
        (settings: YahooFinanceSettings)
        (tickers: string list)
        : Async<Result<Map<AssetId, DailyReturn list>, string>> =
        async {
            match normalizeTickers tickers with
            | Error error ->
                return Error error
            | Ok normalizedTickers ->
                let chunkSize = max 1 settings.MaxParallelDownloads

                let rec runBatches
                    (remaining: AssetId list)
                    (acc: Result<AssetSeries, string> list)
                    : Async<Result<AssetSeries, string> list> =
                    async {
                        match remaining with
                        | [] ->
                            return List.rev acc
                        | _ ->
                            let currentChunk = remaining |> List.truncate chunkSize
                            let nextRemaining = remaining |> List.skip chunkSize

                            let! currentResults =
                                currentChunk
                                |> List.map (fetchAssetSeries httpClient settings)
                                |> Async.Parallel

                            return! runBatches nextRemaining ((currentResults |> Array.toList) @ acc)
                    }

                let! results = runBatches normalizedTickers []

                return
                    result {
                        let! downloadedSeries = sequenceResults results
                        let! alignedSeries = alignSeriesOnSharedCalendar downloadedSeries

                        let! returnsByAsset =
                            alignedSeries
                            |> List.map toDailyReturnsByAsset
                            |> sequenceResults
                            |> Result.map Map.ofList

                        return! AssetsDataset.validate returnsByAsset
                    }
        }

    let saveCsv
        (outputPath: string)
        (returnsByAsset: Map<AssetId, DailyReturn list>)
        : Result<string, string> =
        AssetsDataset.saveCsv outputPath returnsByAsset
