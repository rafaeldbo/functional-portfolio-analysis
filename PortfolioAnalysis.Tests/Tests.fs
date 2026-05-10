module Tests

open System
open Xunit
open MathNet.Numerics.LinearAlgebra
open PortfolioAnalysis
open PortfolioAnalysis.Models

// ---------------------------------------------------------
// Calculations Tests
// ---------------------------------------------------------
module CalculationsTests =
    let vectorBuilder = Vector<float>.Build
    let matrixBuilder = Matrix<float>.Build

    [<Fact>]
    let ``annualizedPortifolioVolatility calcula corretamente a volatilidade anualizada`` () =
        let weights = vectorBuilder.DenseOfArray [| 0.5; 0.5 |]
        let covariance = matrixBuilder.DenseOfArray (array2D [ [ 0.01; 0.00 ]; [ 0.00; 0.01 ] ])
        match Calculations.annualizedPortifolioVolatility weights covariance with
        | Ok vol ->
            let expectedVol = sqrt(0.005) * sqrt(252.0)
            Assert.Equal(expectedVol, vol, 5)
        | Error msg -> Assert.Fail(msg)

    [<Fact>]
    let ``annualizedPortifolioVolatility retorna erro em incompatibilidade de matrizes`` () =
        let weights = vectorBuilder.DenseOfArray [| 0.5; 0.5 |]
        let covariance = matrixBuilder.DenseOfArray (array2D [ [ 0.01 ] ])
        let result = Calculations.annualizedPortifolioVolatility weights covariance
        Assert.True(Result.isError result)

    [<Fact>]
    let ``sharpeRatio calcula corretamente aplicando formula padrão`` () =
        let rf = 0.04
        let ret = 0.10
        let vol = 0.15
        match Calculations.sharpeRatio rf ret vol with
        | Ok sharpe -> Assert.Equal((0.10 - 0.04) / 0.15, sharpe, 5)
        | Error _ -> Assert.Fail("Cálculo do sharpe ratio não deveria falhar")

    [<Fact>]
    let ``sharpeRatio retorna erro em caso de volatilidade nula ou negativa`` () =
        let resZero = Calculations.sharpeRatio 0.04 0.10 0.0
        let resNeg = Calculations.sharpeRatio 0.04 0.10 -0.1
        Assert.True(Result.isError resZero)
        Assert.True(Result.isError resNeg)

    [<Fact>]
    let ``evaluatePortfolio processa de ponta a ponta corretamente com estatísticas base`` () =
        let rf = 0.02
        let weights = vectorBuilder.DenseOfArray [| 1.0; 0.0 |]
        let means = vectorBuilder.DenseOfArray [| 0.10; 0.05 |]
        let covariance = matrixBuilder.DenseOfArray (array2D [ [ 0.04; 0.00 ]; [ 0.00; 0.02 ] ])
        
        match Calculations.evaluatePortfolio rf weights means covariance with
        | Ok sharpe ->
            let expectedRet = 1.0 * 0.10
            let expectedVol = sqrt(0.04) * sqrt(252.0)
            let expectedSharpe = (expectedRet - rf) / expectedVol
            Assert.Equal(expectedSharpe, sharpe, 5)
        | Error msg -> Assert.Fail(msg)


// ---------------------------------------------------------
// Simulations Tests
// ---------------------------------------------------------
module SimulationsTests =
    
    let dummyConfig k = 
        { RequiredAssetCount = k; SimulationsPerCombination = 1; MaxCombinations = None; RiskFreeRate = 0.0; WeightTolerance=1e-8; Seed=42UL; MinWeightPerAsset=0.0; MaxWeightPerAsset=1.0 }

    [<Fact>]
    let ``chooseCombinationsFrom produz todas as combinações únicas esperadas limitadas pelos parâmetros`` () =
        let assets = [ "A"; "B"; "C"; "D"; "E" ] // 5 assets
        let config = dummyConfig 2 // choose 2 -> C(5,2) = 10 total
        let result = Simulations.chooseCombinationsFrom config assets 0 |> Seq.toArray
        Assert.Equal(10, result.Length)
        
        let uniques = result |> Array.map (fun lst -> String.Join(",", lst)) |> Array.distinct
        Assert.Equal(10, uniques.Length)
        Assert.True(result |> Array.forall (fun lst -> List.length lst = 2))

    [<Fact>]
    let ``chooseCombinationsFrom respeita o offset de indice pulando inicios`` () =
        let assets = [ "A"; "B"; "C"; "D"; "E" ]
        let config = dummyConfig 2
        let chunk1 = Simulations.chooseCombinationsFrom config assets 0 |> Seq.take 5 |> Seq.toArray
        let chunk2 = Simulations.chooseCombinationsFrom config assets 5 |> Seq.take 5 |> Seq.toArray
        
        Assert.Equal(5, chunk1.Length)
        Assert.Equal(5, chunk2.Length)
        
        let set1 = chunk1 |> Array.map (fun lst -> String.Join(",", lst)) |> Set.ofArray
        let set2 = chunk2 |> Array.map (fun lst -> String.Join(",", lst)) |> Set.ofArray
        Assert.Empty(Set.intersect set1 set2)

    [<Fact>]
    let ``validateAssetsReturns rejeita matrizes com precos de tamanhos diferentes`` () =
        let assets = ["A"; "B"]
        let returns = 
            [ "A", [0.01; 0.02]
              "B", [0.01] ]
            |> Map.ofList
        Assert.False(Simulations.validateAssetsReturns assets returns)

    [<Fact>]
    let ``validateAssetsReturns aprova matrizes sincronizadas temporalmente`` () =
        let assets = ["A"; "B"]
        let returns = 
            [ "A", [0.01; 0.02]
              "B", [0.03; 0.04] ]
            |> Map.ofList
        Assert.True(Simulations.validateAssetsReturns assets returns)
