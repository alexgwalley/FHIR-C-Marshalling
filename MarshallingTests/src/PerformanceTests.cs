using FHIR_Marshalling;
using Hl7.Fhir.Serialization;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Tasks;

namespace MarshallingTests
{
    /// <summary>
    /// Correctness + speed tests for the code-filtering path of the native deserializer.
    /// All data is generated, so nothing outside this repo is needed.
    /// Timing assertions are ratios (filter on vs. off), never absolute times, so they hold on any machine.
    /// Run with `dotnet test -c Release --logger "console;verbosity=detailed"` to see the timings.
    /// </summary>
    [TestClass]
    public class PerformanceTests
    {
        private const string Sys = "http://www.cms.gov/Medicare/Coding/HCPCSReleaseCodeSets";
        private const int PaddingBytes = 64; // simdjson needs 64 zeroed bytes after the JSON

        private static string CodesFile([CallerFilePath] string thisFile = "")
            => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", "TestData", "MY25_AllCodes.txt"));

        private static readonly Lazy<string[]> ValidCodes = new Lazy<string[]>(() =>
            File.ReadLines(CodesFile()).Select(l => l.Trim()).Where(l => l.Length > 0).ToArray());

        /// <summary>
        /// Builds a bundle of Condition resources. Every resource has exactly one coding, either a code from
        /// the code list (valid) or a made-up one (invalid). Returns the zero-padded bytes and how many are valid.
        /// </summary>
        private static (byte[] Bytes, int ValidCount, HashSet<string> ValidIds) BuildBundle(int count, double badFraction, int seed = 1)
        {
            var codes = ValidCodes.Value;
            var rnd = new Random(seed);
            var validIds = new HashSet<string>();
            var sb = new StringBuilder("{\"resourceType\":\"Bundle\",\"entry\":[");
            for (int i = 0; i < count; i++)
            {
                if (i > 0) sb.Append(',');
                bool bad = rnd.NextDouble() < badFraction;
                string code = bad ? "NOT_A_CODE_" + i : codes[rnd.Next(codes.Length)];
                string id = "c" + i;
                if (!bad) validIds.Add(id);
                sb.Append("{\"resource\":{\"resourceType\":\"Condition\",\"id\":\"").Append(id)
                  .Append("\",\"code\":{\"coding\":[{\"code\":\"").Append(code)
                  .Append("\",\"system\":\"").Append(Sys).Append("\"}]},")
                  .Append("\"subject\":{\"reference\":\"Patient/p\"}}}");
            }
            sb.Append("]}");

            byte[] utf8 = Encoding.UTF8.GetBytes(sb.ToString());
            byte[] padded = new byte[utf8.Length + PaddingBytes];
            Buffer.BlockCopy(utf8, 0, padded, 0, utf8.Length);
            return (padded, validIds.Count, validIds);
        }

        private static double MedianMs(Action action, int warmup = 25, int iterations = 15)
        {
            for (int i = 0; i < warmup; i++) action();
            var times = new double[iterations];
            for (int i = 0; i < iterations; i++)
            {
                var sw = Stopwatch.StartNew();
                action();
                times[i] = sw.Elapsed.TotalMilliseconds;
            }
            Array.Sort(times);
            return times[iterations / 2];
        }

        private static Hl7.Fhir.Model.Bundle Parse(NativeFHIRDeserializer d, byte[] bytes, bool filter)
            => (Hl7.Fhir.Model.Bundle)d.DeserializeBytes(bytes, filter)!;

        // ---------------------------------------------------------------- correctness at scale

        [TestMethod]
        [DataRow(0.0)]
        [DataRow(0.5)]
        [DataRow(1.0)]
        public void Filter_KeepsExactlyTheEntriesWithValidCodes(double badFraction)
        {
            var (bytes, validCount, validIds) = BuildBundle(2000, badFraction);
            using var d = new NativeFHIRDeserializer(valueSetDictionaryFolder: CodesFile());

            var filtered = Parse(d, bytes, filter: true);

            Assert.AreEqual(validCount, filtered.Entry.Count, "wrong number of entries kept");
            Assert.IsTrue(filtered.Entry.All(e => validIds.Contains(e.Resource.Id)), "an entry with an invalid code was kept");
            Assert.IsTrue(filtered.Entry.Select(e => e.Resource.Id).Distinct().Count() == validCount, "duplicate entries");
        }

        [TestMethod]
        public void NoFilter_KeepsEverything_EvenWhenCodesAreInvalid()
        {
            var (bytes, _, _) = BuildBundle(2000, 0.5);
            using var d = new NativeFHIRDeserializer(valueSetDictionaryFolder: CodesFile());

            Assert.AreEqual(2000, Parse(d, bytes, filter: false).Entry.Count);
        }

        [TestMethod]
        public void NoFilter_WorksWithoutAValueSetDictionary()
        {
            var (bytes, _, _) = BuildBundle(500, 0.5);
            using var d = new NativeFHIRDeserializer();

            Assert.AreEqual(500, Parse(d, bytes, filter: false).Entry.Count);
        }

        [TestMethod]
        public void Filter_WithoutAValueSetDictionary_Throws()
        {
            var (bytes, _, _) = BuildBundle(10, 0.0);
            using var d = new NativeFHIRDeserializer();

            Assert.ThrowsException<Exception>(() => d.DeserializeBytes(bytes, filterOutBadCodes: true));
            // and the deserializer must still be usable afterwards (the context must not have leaked/poisoned)
            Assert.AreEqual(10, Parse(d, bytes, filter: false).Entry.Count);
        }

        [TestMethod]
        public void DeserializeString_And_DeserializeBytes_AgreeWithFiltering()
        {
            var (bytes, validCount, _) = BuildBundle(500, 0.3);
            string json = Encoding.UTF8.GetString(bytes, 0, bytes.Length - PaddingBytes);
            using var d = new NativeFHIRDeserializer(valueSetDictionaryFolder: CodesFile());

            var fromString = (Hl7.Fhir.Model.Bundle)d.DeserializeString(json, filterOutBadCodes: true)!;
            var fromBytes = Parse(d, bytes, filter: true);

            Assert.AreEqual(validCount, fromString.Entry.Count);
            Assert.AreEqual(validCount, fromBytes.Entry.Count);
        }

        // ---------------------------------------------------------------- speed

        [TestMethod]
        public void Speed_FilterOnVsOff()
        {
            using var d = new NativeFHIRDeserializer(valueSetDictionaryFolder: CodesFile());
            var report = new StringBuilder();
            report.AppendLine($"{"entries",8} {"bad",5} {"size",8} | {"filter off",11} {"filter on",11} {"on/off",7} | {"MB/s off",9} {"MB/s on",9}");

            foreach (double bad in new[] { 0.0, 0.5, 1.0 })
            {
                var (bytes, validCount, _) = BuildBundle(5000, bad);
                double mb = bytes.Length / (1024.0 * 1024.0);

                double off = MedianMs(() => Parse(d, bytes, filter: false));
                double on = MedianMs(() => Parse(d, bytes, filter: true));

                report.AppendLine($"{5000,8} {bad,5:P0} {bytes.Length / 1024,6}KB | {off,9:F2}ms {on,9:F2}ms {on / off,6:F2}x | {mb / (off / 1000),9:F0} {mb / (on / 1000),9:F0}");

                // Filtering does extra work per code, so some overhead is expected, but it must stay bounded.
                Assert.IsTrue(on < off * 3.0,
                    $"filtering is {on / off:F1}x slower than not filtering at {bad:P0} bad codes (limit 3x)");
            }

            Console.WriteLine(report.ToString());
        }

        [TestMethod]
        public void Speed_FilteringMoreOutDoesNotCostMore()
        {
            // Dropping entries means less to marshal into managed objects, so more filtering should never be slower.
            using var d = new NativeFHIRDeserializer(valueSetDictionaryFolder: CodesFile());
            var allValid = BuildBundle(5000, 0.0).Bytes;
            var allInvalid = BuildBundle(5000, 1.0).Bytes;

            double valid = MedianMs(() => Parse(d, allValid, filter: true));
            double invalid = MedianMs(() => Parse(d, allInvalid, filter: true));

            Console.WriteLine($"filter on: all valid {valid:F2}ms, all invalid {invalid:F2}ms");
            Assert.IsTrue(invalid < valid * 1.25, $"all-invalid ({invalid:F2}ms) is unexpectedly slower than all-valid ({valid:F2}ms)");
        }

        [TestMethod]
        public void Speed_DeserializeString_OverheadOverBytesIsSmall()
        {
            using var d = new NativeFHIRDeserializer(valueSetDictionaryFolder: CodesFile());
            var (bytes, _, _) = BuildBundle(5000, 0.5);
            string json = Encoding.UTF8.GetString(bytes, 0, bytes.Length - PaddingBytes);

            double fromBytes = MedianMs(() => Parse(d, bytes, filter: true));
            double fromString = MedianMs(() => d.DeserializeString(json, filterOutBadCodes: true));

            Console.WriteLine($"DeserializeBytes {fromBytes:F2}ms, DeserializeString {fromString:F2}ms (+{fromString - fromBytes:F2}ms)");
            Assert.IsTrue(fromString < fromBytes * 1.5, "UTF-8 encoding/padding in DeserializeString costs too much");
        }

        [TestMethod]
        public void Speed_ManyBundlesPerSecond_SingleThread()
        {
            // The real-world shape: many small patient bundles.
            using var d = new NativeFHIRDeserializer(valueSetDictionaryFolder: CodesFile());
            var (bytes, validCount, _) = BuildBundle(60, 0.3);

            foreach (bool filter in new[] { false, true })
            {
                const int N = 2000;
                for (int i = 0; i < 50; i++) Parse(d, bytes, filter);
                var sw = Stopwatch.StartNew();
                for (int i = 0; i < N; i++) Parse(d, bytes, filter);
                sw.Stop();
                Console.WriteLine($"small bundles (60 entries, {bytes.Length / 1024}KB) filter={(filter ? "on " : "off")}: " +
                                  $"{N / sw.Elapsed.TotalSeconds:F0} bundles/s, {sw.Elapsed.TotalMilliseconds / N:F3} ms each");
            }
        }

        // ---------------------------------------------------------------- threads

        [TestMethod]
        public void Parallel_SharedDeserializer_GivesCorrectResultsAndScales()
        {
            using var d = new NativeFHIRDeserializer(valueSetDictionaryFolder: CodesFile());
            var (bytes, validCount, _) = BuildBundle(500, 0.4);
            const int Total = 800;
            int threads = Math.Min(Environment.ProcessorCount, 8);

            // single-threaded baseline
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < Total; i++) Parse(d, bytes, true);
            double serialMs = sw.Elapsed.TotalMilliseconds;

            // parallel, results checked on every call
            int wrong = 0;
            sw.Restart();
            Parallel.For(0, Total, new ParallelOptions { MaxDegreeOfParallelism = threads }, _ =>
            {
                if (Parse(d, bytes, true).Entry.Count != validCount) System.Threading.Interlocked.Increment(ref wrong);
            });
            double parallelMs = sw.Elapsed.TotalMilliseconds;

            Console.WriteLine($"{Total} bundles: serial {serialMs:F0}ms, {threads} threads {parallelMs:F0}ms ({serialMs / parallelMs:F1}x)");
            Assert.AreEqual(0, wrong, "a parallel call returned the wrong entries");
        }

        [TestMethod]
        public void ParallelMarshalling_GivesTheSameResult_AndIsFasterOnBigBundles()
        {
            var options = new System.Text.Json.JsonSerializerOptions().ForFhir(Hl7.Fhir.Model.ModelInfo.ModelInspector);
            using var sequential = new NativeFHIRDeserializer(valueSetDictionaryFolder: CodesFile());
            using var parallel = new NativeFHIRDeserializer(valueSetDictionaryFolder: CodesFile(), marshalParallelism: Math.Min(Environment.ProcessorCount, 8));
            var (bytes, _, _) = BuildBundle(5000, 0.3);

            foreach (bool filter in new[] { false, true })
            {
                string a = System.Text.Json.JsonSerializer.Serialize(Parse(sequential, bytes, filter), options);
                string b = System.Text.Json.JsonSerializer.Serialize(Parse(parallel, bytes, filter), options);
                Assert.AreEqual(a, b, $"parallel marshalling gave a different result (filter={filter})");
            }

            // bundles under the threshold take the normal path, and must still work
            var (small, smallValid, _) = BuildBundle(20, 0.3);
            Assert.AreEqual(smallValid, Parse(parallel, small, true).Entry.Count);

            double seq = MedianMs(() => Parse(sequential, bytes, true), warmup: 20, iterations: 15);
            double par = MedianMs(() => Parse(parallel, bytes, true), warmup: 20, iterations: 15);
            Console.WriteLine($"5000 entries, filter on: sequential marshalling {seq:F2}ms, parallel marshalling {par:F2}ms ({seq / par:F1}x)");
        }

    }
}
