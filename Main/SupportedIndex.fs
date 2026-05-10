[<RequireQualifiedAccess>]
module SupportedIndex

    let private invalidIndex (value: string) : string =
        sprintf "Indice invalido: '%s'. Valor aceito: dowjones." value

    type T =
        | DowJones

    let parse (value: string) : Result<T, string> =
        match value.Trim().ToLowerInvariant() with
        | "dowjones"
        | "dow-jones"
        | "dow_30"
        | "dow30" -> Ok T.DowJones
        | _ -> Error (invalidIndex value)

    /// Retorna a lista de tickers componentes do indice selecionado.
    let tickers (index: T) : string list =
        match index with
        | T.DowJones ->
            [ "AAPL"; "AMGN"; "AMZN"; "AXP"; "BA"; "CAT"; "CRM"; "CSCO"; "CVX"; "DIS"
              "GS"; "HD"; "HON"; "IBM"; "JNJ"; "JPM"; "KO"; "MCD"; "MMM"; "MRK"
              "MSFT"; "NKE"; "NVDA"; "PG"; "SHW"; "TRV"; "UNH"; "V"; "VZ"; "WMT" ]

    let fileSlug (index: T) : string =
        match index with
        | T.DowJones -> "dow-jones"