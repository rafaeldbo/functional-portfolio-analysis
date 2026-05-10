# Functional Portfolio Analysis

Simulador de carteiras para busca do melhor Sharpe Ratio com execução serial ou paralela. O projeto utiliza um método exaustivo de varredura (força bruta) e paralelismo para explorar combinações de ativos, aplicando restrições operacionais para validação de alta performance em análises.

## Visão Geral

- **Pré-requisito:** .NET SDK 9.0 (ou compatível).
- **Instalação de Dependências e Build:**
  ```bash
  dotnet restore FunctionalPortfolioAnalysis.sln
  dotnet build FunctionalPortfolioAnalysis.sln
  ```
- **Navegação Inicial:** Todos os comandos CLI devem ser executados a partir do diretório do executável.
  ```bash
  cd Main
  ```
- **Comandos Principais:**
  - `dotnet run -- download`: Obtém da **Yahoo Finance** o histórico mercadológico e converte em arquivo CSV na máquina local.
  - `dotnet run -- simulate run`: Roda a análise combinatória exaustiva em cima do arquivo CSV processado para calcular o melhor retorno.
  - `dotnet run -- simulate resume`: Retoma uma sessão de simulação pausada, lendo onde parou a partir de um checkpoint JSON.
  - `dotnet run -- backtest`: Executa um recálculo linear em cima de novos dados usando uma carteira preexistente do checkpoint.

## Arquitetura de Pastas

```text
├─── Main/                           # Interface de terminal e orquestração de I/O
│    ├── Program.fs                  # Definição e parse dos comandos CLI e argumentos (via Argu)
│    ├── Simulate.fs                 # Mapeamento do CLI para a configuração lógica e setup de ambiente
│    ├── Download.fs                 # Extração HTTP concorrente da fonte de dados e montagem de CSV
│    ├── Checkpoint.fs               # Escrita/leitura periódica de checkpoints assíncronos (JSON)
│    └── Backtesting.fs              # Testes cruzados das carteiras usando matrizes determinísticas extras
├─── PortfolioAnalysis/              # Domínio Principal Matemático Funcional (F# puro)
│    ├── Models.fs                   # Tipos de domínio, aliases de double e record types vitais
│    ├── Calculations.fs             # Fórmulas atômicas estritas e isoladas (Retorno, Volatilidade e Sharpe)
│    ├── Simulations.fs              # Estrutura modular responsável por gerar as partições de combinações de pesos
│    ├── Executor.fs                 # Atores (MailboxProcessor), agendamento paralelo, junção iterativa (fold)
│    └── Utils.fs                    # Acessórios diversos (Logging, extensões)
├─── PortfolioAnalysis.Data/         # Camada de Injeção e Transformação de Dados
│    ├── AssetsDataset.fs            # Processamento de bases CSV para obtenção de matrizes de retornos diários
│    └── YahooFinance.fs             # Provedor estrutural para leitura do formato financeiro extraído
└─── PortfolioAnalysis.Tests/        # Projeto Automático de Asserções Formais
     └── Tests.fs                    # Provas de validação
```

## Fluxos dos Comandos

### 1. `download`

**Fluxo:**
1. Lê os argumentos fornecidos (índice e período).
2. Faz o download do histórico de preços via API do Yahoo Finance.
3. Salva os retornos diários localmente em um arquivo CSV (format: colunas: Assets, linhas: Tempo).

**Exemplo e Saída:**
```bash
dotnet run -- download dowjones --start 2025-07-01 --end 2025-12-31 --out dow30_h2_2025.csv
```
*(Nenhuma saída de progresso é exibida no terminal. Ao finalizar, o arquivo `.csv` é salvo no caminho indicado (ou default).)*

### 2. `simulate run`

**Fluxo:**
1. Carrega os retornos diários do arquivo CSV para a memória.
2. Divide as inúmeras combinações possíveis de ativos em lotes menores (chunks).
3. Processa os lotes em paralelo usando workers independentes ( `MailboxProcessor`).
4. Cada lote retorna apenas a sua melhor carteira, garantindo baixo consumo de memória.
5. Salva o progresso no disco periodicamente (checkpoint) até consolidar o vencedor global.

**Exemplo e Saída:**
```bash
dotnet run -- simulate run dow30_h2_2025.csv --sim-comb 1000000 --assets 25 --checkpoint-every 56 --chunk-size 128 --workers 14              
```
```text
Configurações da simulação
- Assets CSV: dow30.csv
- Checkpoint File: simulation-checkpoint.json
- Required Asset Count: 25
- Simulations Per Combination: 1000000
- Risk-Free Rate: 0.040000
- Weight Tolerance: 0.0000000100
- Random Seed: 42
- Min Weight Per Asset: 0.000000
- Max Weight Per Asset: 0.200000
Configurações da Execução
- Execution Mode: Parallel
- Number of Workers: 14
- Combination Chunk Size: 128
- Checkpoint Every Chunks: 56
...
[checkpoint] Progress: ProcessedCombinations=142506/142506 Time=[08:43:07 < 00:00:00] BestSharpe=4.14865423
Melhor carteira encontrada
- Sharpe anualizado: 4.14865423
- Ativos e pesos:
  - AAPL: 18.8156%
  - AMGN: 1.2728%
  - AMZN: 0.8716%
  - CAT: 14.5368%
  - CRM: 0.8371%
  - CSCO: 9.0810%
  - CVX: 9.5394%
  - GS: 5.1491%
  - HD: 0.0202%
  - IBM: 1.1051%
  - JNJ: 19.9139%
  - JPM: 4.8527%
  - KO: 1.3609%
  - MCD: 3.0827%
  - MRK: 5.8499%
  - MSFT: 3.5932%
  - NKE: 0.0924%
  - NVDA: 0.0159%
  - PG: 0.0029%
  - SHW: 0.0018%
  - TRV: 0.0001%
  - UNH: 0.0008%
  - V: 0.0009%
  - VZ: 0.0018%
  - WMT: 0.0017%
```

### 3. `simulate resume`

**Fluxo:**
1. Lê o arquivo de checkpoint gerado por uma simulação anterior.
2. Pula matematicamente as combinações e lotes que já constam como realizados.
3. Retoma o processamento paralelo instantaneamente focando apenas no restante do trabalho.

**Exemplo e Saída:**
```bash
dotnet run -- simulate resume checkpoint-dow30_h2_2025.json --checkpoint-every 56 --chunk-size 128 --workers 14 
```
*(Saída assemelha-se ao `simulate run`, prosseguindo estatísticas desde o checkpoint importado.)*

### 4. `backtest`

**Fluxo:**
1. Lê o arquivo CSV com o novo período e o arquivo JSON contendo a carteira a ser validada.
2. Evita o fluxo de execução paralela para poupar recursos.
3. Aplica os pesos fixos da carteira contra o novo tempo histórico, recalculando a performance.

**Exemplo e Saída:**
```bash
dotnet run -- backtest dow30_q1_2025.csv -p checkpoint-dow30_h2_2025.json
```
```text
=== BACKTESTING RESULT ===
Ativos na carteira: AAPL, AMGN, AMZN, CAT, CRM, CSCO, CVX, GS, HD, IBM, JNJ, JPM, KO, MCD, MRK, MSFT, NKE, NVDA, PG, SHW, TRV, UNH, V, VZ, WMT
Taxa Livre de Risco (Anual): 4.00%

Performance no Backtest:
- Retorno Anualizado Esperado: 8.71%
- Volatilidade Anualizada: 12.40%
- Sharpe Ratio: 0.38019975
===========================
```

## Benchmark (Serial vs Paralelo)

Esta seção compara o tempo de execução da simulação rodando em apenas um núcleo (Serial) em vez de usar todos os núcleos disponíveis do processador (Paralelo).

Os testes foram realizados utilizando a biblioteca oficial **BenchmarkDotNet**, dentro do projeto separado `PortfolioAnalysis.Benchmarks`. Nesses testes, foram executados lotes com milhares de simulações em memória para comparar o desempenho bruto e o consumo de memória de ambas as abordagens.

```markdown
BenchmarkDotNet v0.15.8, Windows 11 
AMD Ryzen 7 5800H with Radeon Graphics 3.20GHz, 1 CPU, 16 logical and 8 physical cores
.NET SDK 10.0.203

| Method            | Mean      | Error    | StdDev   | Ratio | RatioSD | Gen0       | Gen1      | Gen2     | Allocated | Alloc Ratio |
|------------------ |----------:|---------:|---------:|------:|--------:|-----------:|----------:|---------:|----------:|------------:|
| SerialExecution   | 152.42 ms | 2.965 ms | 5.347 ms |  1.00 |    0.05 | 59250.0000 | 1000.0000 |        - | 474.29 MB |        1.00 |
| ParallelExecution |  52.40 ms | 0.851 ms | 1.012 ms |  0.34 |    0.01 | 59555.5556 |  555.5556 | 222.2222 | 474.35 MB |        1.00 |
```

**Entendendo as Métricas:**
- `Method`: O fluxo de avaliação matemática que está sendo analisado.
- `Mean`: O tempo médio consumido para conclusão total de todo o lote.
- `Ratio`: A relação de ganho computacional se comparado com o Serial, representando a fração de tempo gasto (`0.34` quer dizer que rodou usando o equivalente a 34% do tempo gasto inicialmente).
- `Error / StdDev`: Margem de erro e desvio padrão. Retratam confiança estritamente matemática.
- `Gen0 / Gen1 / Gen2`: Geração de lixo e intervenções associadas do *Garbage Collector (GC)* do ambiente dotnet.
- `Allocated / Alloc Ratio`: Acúmulo estrutural total da volumetria instanciada durante as combinações e a relação da paridade frente à versão purista de cálculo base.

**Conclusão:** A execução paralela entregou um excelente ganho de velocidade, completando o mesmo trabalho em apenas **34% do tempo** que o modo serial (`Ratio: 0.34`). Além disso, o consumo de memória (`Allocated`) continuou estaticamente igual em ambos os cenários (cerca de `474 MB`), provando que a paralelização usando o `MailboxProcessor` do F# atinge alta vazão sem gastar RAM extra e sem introduzir contenção em threads ou alocações cruzadas.

Para rodar este teste na sua máquina, execute:
```bash
cd PortfolioAnalysis.Benchmarks
dotnet run -c Release 
```

## Testes e validação

O projeto conta com uma suíte de testes unitários executados via `xUnit`, focados em validar a pureza matemática e lógica das camadas de domínio (`Calculations.fs` e `Simulations.fs`).

Os testes abordam:
- **Matemática Financeira**: Validação intensiva de `annualizedPortifolioVolatility` e `sharpeRatio`, garantindo rejeição por assimetrias de matriz e divisões por zero.
- **Lógica e Permutação**: Validações sobre `chooseCombinationsFrom`, incluindo tamanho real dos chunks emitidos e a exatidão combinatória sem sobreposição.

Para executar a validação, rode:
```bash
dotnet test PortfolioAnalysis.Tests
```
