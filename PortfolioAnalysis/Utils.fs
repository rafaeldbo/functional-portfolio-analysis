namespace PortfolioAnalysis

open System
open System.Globalization
open FsToolkit.ErrorHandling
open PortfolioAnalysis.Models

/// Funções utilitárias gerais usadas em múltiplos módulos do domínio.
module Utils =

    let ensurePositiveInt (name: string) (value: int) : Result<int, string> =
        if value > 0 then Ok value else Error (sprintf "O parâmetro '%s' deve ser maior que zero. Valor recebido: %d." name value)

    let ensureNonNegativeInt (name: string) (value: int) : Result<int, string> =
        if value >= 0 then Ok value else Error (sprintf "O parâmetro '%s' nao pode ser negativo. Valor recebido: %d." name value)

    let ensurePositiveFloat (name: string) (value: float) : Result<float, string> =
        if value > 0.0 then Ok value else Error (sprintf "O parâmetro '%s' deve ser maior que zero. Valor recebido: %.8f." name value)

    let ensureNonNegativeFloat (name: string) (value: float) : Result<float, string> =
        if value >= 0.0 then Ok value else Error (sprintf "O parâmetro '%s' nao pode ser negativo. Valor recebido: %.8f." name value)

    let parseDate (argName: string) (value: string option) : Result<DateOnly, string> =
        match value with
        | None -> Error (sprintf "O parâmetro '%s' e obrigatório." argName)
        | Some text ->
            match DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None) with
            | true, parsed -> Ok parsed
            | false, _ -> Error (sprintf "Data invalida para '%s': '%s'. Use o formato yyyy-MM-dd." argName text)

    /// <summary>
    /// Sequencia uma lista de Result em um único Result contendo lista.
    ///
    /// Ordem:
    /// 1) acumula valores Ok,
    /// 2) preserva o primeiro Error,
    /// 3) reverte acumulação para manter ordem.
    /// </summary>
    /// <param name="items">Lista de resultados a combinar.</param>
    /// <returns>Ok com lista de valores ou Error com a primeira falha.</returns>
    let sequenceResults (items: Result<'a, 'e> list) : Result<'a list, 'e> =
        items
        |> List.fold (fun acc current ->
            match acc, current with
            | Ok values, Ok value -> Ok (value :: values)
            | Error error, _ -> Error error
            | Ok _, Error error -> Error error) (Ok [])
        |> Result.map List.rev

    /// <summary>
    /// Gera combinações de tamanho k para uma lista.
    ///
    /// Ordem:
    /// 1) trata casos base, 
    /// 2) inclui head nas combinações de k-1,
    /// 3) combina caminho de inclusão e exclusão recursivamente.
    /// </summary>
    /// <param name="k">Tamanho de cada combinação.</param>
    /// <param name="items">Lista origem para combinação.</param>
    /// <returns>Sequência preguiçosa de combinações.</returns>
    let rec combinations (k: int) (items: 'a list) : seq<'a list> =
        seq {
            match k, items with
            | 0, _ -> yield []
            | _, [] -> ()
            | _, head :: tail ->
                yield! combinations (k - 1) tail |> Seq.map (fun subset -> head :: subset)
                yield! combinations k tail
        }
        
    /// <summary>
    /// Compara dois resultados opcionais e mantém o maior Sharpe.
    ///
    /// Ordem:
    /// 1) trata combinações com None, 
    /// 2) compara Sharpe quando ambos existem.
    /// </summary>
    /// <param name="left">Resultado candidato da esquerda.</param>
    /// <param name="right">Resultado candidato da direita.</param>
    /// <returns>Melhor resultado entre os dois candidatos opcionais.</returns>
    let pickBest (left: SimulationResult option) (right: SimulationResult option) =
            match left, right with
            | Some l, Some r ->
                if l.Sharpe >= r.Sharpe then left else right
            | None, _ -> right
            | _, None -> left

    let tryCountCombinationsInt64 (n: int) (k: int) : int64 option =
        if k < 0 || k > n then
            Some 0L
        else
            let effectiveK = min k (n - k)

            let combinations =
                [ 1 .. effectiveK ]
                |> List.fold
                    (fun acc i ->
                        let factor = bigint (n - effectiveK + i)
                        let divisor = bigint i
                        (acc * factor) / divisor)
                    1I

            if combinations > bigint Int64.MaxValue then
                None
            else
                Some (int64 combinations)