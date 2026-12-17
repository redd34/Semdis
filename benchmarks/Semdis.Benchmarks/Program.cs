using BenchmarkDotNet.Running;

// Run with: dotnet run -c Release --project benchmarks/Semdis.Benchmarks -- --filter "*"
// See docs/engineering/benchmarks.md.
BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args);
