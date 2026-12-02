using FHIR_Marshalling;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace MarshallingTests
{
    /// <summary>
    /// Validates the deserializer against, and load tests it with, the bundles written by tools/generate-test-data.js:
    ///
    ///   node MarshallingTests/tools/generate-test-data.js        (writes MarshallingTests/TestData/Generated/*)
    ///
    /// manifest.json says how many entries the filter must keep in each file. The tests are inconclusive until the
    /// data has been generated (it is not checked in: the whale files are about 100MB).
    /// </summary>
    [TestClass]
    public class GeneratedDataTests
    {
        private static string TestData([CallerFilePath] string thisFile = "")
            => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", "TestData"));

        private static string CodesFile() => Path.Combine(TestData(), "MY25_AllCodes.txt");
        private static string GeneratedDir() => Path.Combine(TestData(), "Generated");

        private sealed record Entry(string File, string Description, int Entries, long Bytes, int KeptWithFilter, int KeptWithoutFilter);

        private static Entry[] LoadManifest()
        {
            string manifest = Path.Combine(GeneratedDir(), "manifest.json");
            if (!File.Exists(manifest))
                Assert.Inconclusive("generate the data first: node MarshallingTests/tools/generate-test-data.js");

            using var doc = JsonDocument.Parse(File.ReadAllText(manifest));
            return doc.RootElement.GetProperty("files").EnumerateArray().Select(f => new Entry(
                f.GetProperty("file").GetString()!,
                f.GetProperty("description").GetString()!,
                f.GetProperty("entries").GetInt32(),
                f.GetProperty("bytes").GetInt64(),
                f.GetProperty("expectedKeptWithFilter").GetInt32(),
                f.GetProperty("expectedKeptWithoutFilter").GetInt32())).ToArray();
        }

        private static Hl7.Fhir.Model.Bundle Load(NativeFHIRDeserializer d, string path, bool filter)
            => (Hl7.Fhir.Model.Bundle)d.DeserializeFile(path, filter)!;

        [TestMethod]
        public void EveryGeneratedFile_KeepsExactlyWhatTheManifestExpects()
        {
            var files = LoadManifest();
            using var d = new NativeFHIRDeserializer(valueSetDictionaryFolder: CodesFile());

            foreach (var f in files)
            {
                string path = Path.Combine(GeneratedDir(), f.File);
                var unfiltered = Load(d, path, filter: false);
                Assert.AreEqual(f.KeptWithoutFilter, unfiltered.Entry.Count, f.File + ": without filtering every entry must come through");

                var filtered = Load(d, path, filter: true);
                Assert.AreEqual(f.KeptWithFilter, filtered.Entry.Count, f.File + ": wrong number of entries kept by the filter");

                // what is left only has what it should: the patient plus resources that are connected to a good code
                Assert.IsTrue(filtered.Entry.Any(e => e.Resource is Hl7.Fhir.Model.Patient), f.File + ": the patient must always be kept");
            }
        }

        [TestMethod]
        public void BadCodesOnly_NeverKeepsACodedResource()
        {
            var f = LoadManifest().First(x => x.File.StartsWith("03_"));
            using var d = new NativeFHIRDeserializer(valueSetDictionaryFolder: CodesFile());

            var filtered = Load(d, Path.Combine(GeneratedDir(), f.File), filter: true);

            Assert.AreEqual(1, filtered.Entry.Count);
            Assert.IsInstanceOfType(filtered.Entry[0].Resource, typeof(Hl7.Fhir.Model.Patient));
        }

        [TestMethod]
        public void WhaleBundles_HaveTheDocumentedShape()
        {
            var files = LoadManifest();
            var good = File.ReadLines(CodesFile()).Select(s => s.Trim()).ToHashSet();
            using var d = new NativeFHIRDeserializer(valueSetDictionaryFolder: CodesFile());

            // 10,500 resources with 3 good + 10 bad codes
            var whale = files.First(x => x.File.StartsWith("whale_10500"));
            var mixed = Load(d, Path.Combine(GeneratedDir(), whale.File), filter: false);
            Assert.AreEqual(10501, mixed.Entry.Count);
            foreach (var entry in mixed.Entry.Skip(1).Take(200)) // a sample: they are all generated the same way
            {
                var codings = CodingsOf(entry.Resource);
                Assert.AreEqual(13, codings.Count);
                Assert.AreEqual(3, codings.Count(c => good.Contains(c.Code)));
            }

            // 20,000 resources with only bad codes
            var allBad = files.First(x => x.File.StartsWith("whale_20000"));
            var bad = Load(d, Path.Combine(GeneratedDir(), allBad.File), filter: false);
            Assert.AreEqual(20001, bad.Entry.Count);
            foreach (var entry in bad.Entry.Skip(1))
                Assert.AreEqual(0, CodingsOf(entry.Resource).Count(c => good.Contains(c.Code)), "a bad-only resource has a good code");
        }

        private static System.Collections.Generic.List<Hl7.Fhir.Model.Coding> CodingsOf(Hl7.Fhir.Model.Resource r) => r switch
        {
            Hl7.Fhir.Model.Condition c => c.Code.Coding,
            Hl7.Fhir.Model.Observation o => o.Code.Coding,
            Hl7.Fhir.Model.Procedure p => p.Code.Coding,
            Hl7.Fhir.Model.MedicationRequest m => ((Hl7.Fhir.Model.CodeableConcept)m.Medication).Coding,
            _ => new System.Collections.Generic.List<Hl7.Fhir.Model.Coding>(),
        };

        /// <summary>Load test report: one line per file, filtering off and on (best of a few runs, whole call incl. marshalling).</summary>
        [TestMethod]
        public void LoadTest_Report()
        {
            var files = LoadManifest();
            using var d = new NativeFHIRDeserializer(valueSetDictionaryFolder: CodesFile());
            var report = new StringBuilder();
            report.AppendLine($"{"file",-42} {"entries",7} {"MB",6} | {"no filter",10} {"filter",10} {"kept",7} | {"MB/s (filter)",13}");

            foreach (var f in files)
            {
                string path = Path.Combine(GeneratedDir(), f.File);
                double off = Best(() => Load(d, path, false), 3);
                double on = Best(() => Load(d, path, true), 3);
                double mb = f.Bytes / 1048576.0;
                report.AppendLine($"{f.File,-42} {f.Entries,7} {mb,6:F1} | {off,8:F1}ms {on,8:F1}ms {f.KeptWithFilter,7} | {mb / (on / 1000),13:F0}");
            }
            Console.WriteLine(report.ToString());
        }

        private static double Best(Action action, int runs)
        {
            action(); // warm up (first call also commits the native memory)
            double best = double.MaxValue;
            for (int i = 0; i < runs; i++)
            {
                var sw = Stopwatch.StartNew();
                action();
                best = Math.Min(best, sw.Elapsed.TotalMilliseconds);
            }
            return best;
        }
    }
}
