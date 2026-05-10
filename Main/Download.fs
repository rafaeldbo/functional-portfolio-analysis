module Download

open System
open System.Net.Http
open FsToolkit.ErrorHandling
open PortfolioAnalysis.Data
open PortfolioAnalysis

/// <summary>
/// Implementa o subcomando download da CLI, com tipos e fluxo de execução.
/// </summary>
[<RequireQualifiedAccess>]
module Command =

    type Request =
        {
            Index: string
            OutputCsv: string option
            StartDate: string option
            EndDate: string option
            Interval: string option
            MaxRetries: int option
            InitialBackoffMs: int option
            MaxParallelDownloads: int option
            TimeoutSeconds: int option
            UserAgent: string option
        }

    /// <summary>
    /// Executa o comando de download da CLI.
    ///
    /// Ordem:
    /// 1) valida parâmetros e monta configuração,
    /// 2) inicializa HttpClient,
    /// 3) baixa séries da API,
    /// 4) salva CSV unificado,
    /// 5) retorna código de saída.
    /// </summary>
    /// <param name="request">Argumentos passados para o subcomando download.</param>
    /// <returns>Código de processo: 0 sucesso, 1 falha.</returns>
    let run (request: Request) : int =
        let runResult =
            result {
                let! selectedIndex = SupportedIndex.parse request.Index
                let! startDate = Utils.parseDate "start" request.StartDate
                let! endDate = Utils.parseDate "end" request.EndDate

                let! settings =
                    YahooFinanceSettings.create startDate endDate {
                        Interval = request.Interval
                        MaxRetries = request.MaxRetries
                        InitialBackoffMs = request.InitialBackoffMs
                        MaxParallelDownloads = request.MaxParallelDownloads
                        TimeoutSeconds = request.TimeoutSeconds
                        UserAgent = request.UserAgent
                    }
                
                let startText = settings.StartDate.ToString "yyyy-MM-dd"
                let endText = settings.EndDate.ToString "yyyy-MM-dd"

                let defaultOutputFileName =
                    sprintf "%s_%s_%s_%s.csv" (SupportedIndex.fileSlug selectedIndex) startText endText settings.Interval

                let outputPath = request.OutputCsv |> Option.defaultValue defaultOutputFileName
                let tickers = SupportedIndex.tickers selectedIndex

                use httpClient = new HttpClient()
                httpClient.Timeout <- TimeSpan.FromSeconds(float settings.TimeoutSeconds)
                httpClient.DefaultRequestHeaders.UserAgent.ParseAdd(settings.UserAgent)

                printfn "Iniciando download de %d tickers do índice selecionado..." (List.length tickers)

                return! YahooFinance.fetchSeries httpClient settings tickers
                |> Async.RunSynchronously
                |> Result.bind (YahooFinance.saveCsv outputPath)
            }
        match runResult with
        | Error message ->
            eprintfn "Falha no download: %s" message
            1
        | Ok savedPath ->
            printfn "Download concluído com sucesso. CSV salvo em: %s" savedPath
            0

