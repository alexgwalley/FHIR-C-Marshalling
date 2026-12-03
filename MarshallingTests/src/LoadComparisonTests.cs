using FHIR_Marshalling;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace MarshallingTests
{
    /// <summary>
    /// Times the deserializer on a folder of bundles (tools/generate-test-data.js) so two versions of the code can be compared.
    /// It only uses API that exists in every version (NativeFHIRDeserializer, DeserializeFile), so the same file can be dropped
    /// into any branch. tools/compare-performance.js does exactly that and prints the comparison.
    ///
    /// Environment variables (all optional):
    ///   FHIR_LOAD_DATA     folder with the bundles            (default TestData/Generated)
    ///   FHIR_LOAD_CODES    the code list for the filter       (default TestData/MY25_AllCodes.txt)
    ///   FHIR_LOAD_RESULTS  tab separated results are written here
    ///   FHIR_LOAD_RUNS     timed runs per measurement         (default 7, the biggest files use fewer)
    ///   FHIR_LOAD_TUNE_GC  0 switches NativeFHIRDeserializer.TuneGarbageCollectionForLargeResults off, where that exists
    ///   FHIR_LOAD_ONLY     only run bundles whose name contains this text
    /// </summary>
    [TestClass]
    public class LoadComparisonTests
    {
        private static string TestDataDir([CallerFilePath] string thisFile = "")
            => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", "TestData"));

        private static string Env(string name, string fallback) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : fallback;

        private static double Median(List<double> values) { var s = values.OrderBy(v => v).ToList(); return s[s.Count / 2]; }

        private static (double Median, double Min) Time(Action action, int runs)
        {
            for (int i = 0; i < 3; i++) action(); // warm up: JIT and the native memory
            var times = new List<double>();
            for (int i = 0; i < runs; i++)
            {
                var sw = Stopwatch.StartNew();
                action();
                times.Add(sw.Elapsed.TotalMilliseconds);
            }
            return (Median(times), times.Min());
        }

        [TestMethod]
        public void LoadComparison()
        {
            string dataDir = Env("FHIR_LOAD_DATA", Path.Combine(TestDataDir(), "Generated"));
            string codes = Env("FHIR_LOAD_CODES", Path.Combine(TestDataDir(), "MY25_AllCodes.txt"));
            string? resultsPath = Environment.GetEnvironmentVariable("FHIR_LOAD_RESULTS");
            int runs = int.Parse(Env("FHIR_LOAD_RUNS", "7"));

            var files = Directory.Exists(dataDir) ? Directory.GetFiles(dataDir, "*.json").Where(f => !f.EndsWith("manifest.json")).OrderBy(f => f).ToArray() : Array.Empty<string>();
            string? only = Environment.GetEnvironmentVariable("FHIR_LOAD_ONLY");
            if (!string.IsNullOrEmpty(only)) files = files.Where(f => Path.GetFileName(f).Contains(only)).ToArray();
            if (files.Length == 0) Assert.Inconclusive("no bundles in " + dataDir + ", run node MarshallingTests/tools/generate-test-data.js");

            string dllPath = Path.Combine(AppContext.BaseDirectory, "runtimes", "win-x64", "native", "deserialization_dll.dll");
            string dllHash = File.Exists(dllPath) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(dllPath))).Substring(0, 12) : "?";

            var lines = new List<string>
            {
                "#dll\t" + dllHash + "\t" + (File.Exists(dllPath) ? new FileInfo(dllPath).Length : 0),
                "#file\tentries\tMB\toff_median_ms\toff_min_ms\ton_median_ms\ton_min_ms\tkept_off\tkept_on",
            };

            // not in every version: set by reflection so this file compiles against all of them
            if (Environment.GetEnvironmentVariable("FHIR_LOAD_TUNE_GC") == "0")
                typeof(NativeFHIRDeserializer).GetProperty("TuneGarbageCollectionForLargeResults")?.SetValue(null, false);

            using var d = new NativeFHIRDeserializer(valueSetDictionaryFolder: codes);

            foreach (var file in files)
            {
                double mb = new FileInfo(file).Length / 1048576.0;
                int fileRuns = mb > 30 ? Math.Min(runs, 4) : mb > 10 ? Math.Min(runs, 5) : runs;
                if (mb < 1) fileRuns = runs * 5; // tiny files: more runs, the timer is coarse

                int keptOff = 0, keptOn = 0;
                var off = Time(() => keptOff = ((Hl7.Fhir.Model.Bundle)d.DeserializeFile(file, false)!).Entry.Count, fileRuns);
                var on = Time(() => keptOn = ((Hl7.Fhir.Model.Bundle)d.DeserializeFile(file, true)!).Entry.Count, fileRuns);

                string name = Path.GetFileName(file);
                lines.Add(string.Join("\t", name, keptOff, mb.ToString("F2"), off.Median.ToString("F3"), off.Min.ToString("F3"), on.Median.ToString("F3"), on.Min.ToString("F3"), keptOff, keptOn));
                Console.WriteLine($"{name,-44} off {off.Median,9:F2}ms  on {on.Median,9:F2}ms  kept {keptOn}/{keptOff}");
            }

            // many threads loading many mid-sized bundles: what a batch run looks like
            var batchFile = files.FirstOrDefault(f => Path.GetFileName(f).StartsWith("04_")) ?? files[0];
            foreach (bool filter in new[] { false, true })
            {
                const int Loads = 64;
                int threads = Math.Min(Environment.ProcessorCount, 8);
                Parallel.For(0, 8, new ParallelOptions { MaxDegreeOfParallelism = threads }, _ => d.DeserializeFile(batchFile, filter)); // warm up
                var best = double.MaxValue;
                for (int round = 0; round < 3; round++)
                {
                    var sw = Stopwatch.StartNew();
                    Parallel.For(0, Loads, new ParallelOptions { MaxDegreeOfParallelism = threads }, _ => d.DeserializeFile(batchFile, filter));
                    best = Math.Min(best, sw.Elapsed.TotalMilliseconds);
                }
                lines.Add($"#parallel\t{(filter ? "on" : "off")}\t{Path.GetFileName(batchFile)}\t{Loads}\t{threads}\t{best:F1}");
                Console.WriteLine($"parallel x{threads} threads, {Loads} loads of {Path.GetFileName(batchFile)}, filter {(filter ? "on" : "off")}: {best:F1}ms");
            }

            if (!string.IsNullOrEmpty(resultsPath)) File.WriteAllLines(resultsPath, lines);
        }
    }
}
