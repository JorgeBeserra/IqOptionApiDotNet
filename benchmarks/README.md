# Benchmarks

Medições de desempenho da biblioteca com [BenchmarkDotNet](https://benchmarkdotnet.org/).
O projeto não faz parte da solution, então não entra no build do CI.

## Despacho de mensagens do WebSocket

`MessageDispatchBenchmarks` compara o despacho de mensagens recebidas da versão 3.0.4
(`Previous`: parse, nova serialização, parse de novo, busca linear e `MethodInfo.Invoke`)
com o atual (`Current`: leitura única do JSON e handler compilado buscado em dicionário).

```bash
cd benchmarks/IqOptionApiDotNet.Benchmarks
dotnet run -c Release -- --filter '*MessageDispatch*'
```

Resultado de referência (ShortRun, Intel Xeon 2.1 GHz, 4 núcleos, .NET 10):

| Mensagem         | Antes    | Depois   | Alocação antes | Alocação depois |
|------------------|---------:|---------:|---------------:|----------------:|
| candle-generated | 10,2 μs  | 3,0 μs   | 13,4 KB        | 3,6 KB          |
| option-closed    | 5,9 μs   | 1,9 μs   | 9,8 KB         | 3,4 KB          |
| balances         | 8,8 μs   | 2,3 μs   | 12,3 KB        | 3,2 KB          |
