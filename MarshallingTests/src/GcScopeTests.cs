using FHIR_Marshalling;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Linq;
using System.Runtime;
using System.Text;
using System.Threading.Tasks;

namespace MarshallingTests
{
    /// <summary>
    /// While a big result is marshalled the GC is kept out of the way (GcLatencyScope). That is process-wide state, so these
    /// check it is always put back, also with several threads, never overrides the application's own choice, and does not
    /// change what comes out.
    /// </summary>
    [TestClass]
    [DoNotParallelize] // the GC latency mode is global
    public class GcScopeTests
    {
        private static string CodesFile([System.Runtime.CompilerServices.CallerFilePath] string thisFile = "")
            => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", "TestData", "MY25_AllCodes.txt"));

        /// <summary>A bundle of Conditions with `codings` codings each, written to a file. About 1KB per coding-less entry.</summary>
        private static string WriteBundle(int entries, int codings)
        {
            string path = Path.Combine(Path.GetTempPath(), $"gcscope-{entries}x{codings}-{Guid.NewGuid():N}.json");
            var good = File.ReadLines(CodesFile()).Take(50).ToArray();
            var sb = new StringBuilder("{\"resourceType\":\"Bundle\",\"type\":\"collection\",\"entry\":[");
            for (int i = 0; i < entries; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append("{\"resource\":{\"resourceType\":\"Condition\",\"id\":\"c").Append(i).Append("\",\"code\":{\"coding\":[");
                for (int c = 0; c < codings; c++)
                {
                    if (c > 0) sb.Append(',');
                    string code = c % 4 == 0 ? good[(i + c) % good.Length] : "BAD" + i + "x" + c;
                    sb.Append("{\"system\":\"http://www.cms.gov/Medicare/Coding/HCPCSReleaseCodeSets\",\"code\":\"").Append(code).Append("\",\"display\":\"Concept ").Append(code).Append("\"}");
                }
                sb.Append("]},\"subject\":{\"reference\":\"Patient/p\"}}}");
            }
            sb.Append("]}");
            File.WriteAllText(path, sb.ToString());
            return path;
        }

        private static void RequireWorkstationGc()
        {
            if (GCSettings.IsServerGC) Assert.Inconclusive("the scope does nothing under server GC");
            if (GCSettings.LatencyMode != GCLatencyMode.Interactive) Assert.Inconclusive("the test host does not run with the default GC latency mode");
        }

        // (entries, codings): a many-entries bundle that is small, and a bundle big enough in bytes (> 2MB) to get a no-GC region
        [TestMethod]
        [DataRow(400, 1)]
        [DataRow(300, 12)]
        public void LatencyModeIsRestored_AfterABigBundle(int entries, int codings)
        {
            RequireWorkstationGc();
            string file = WriteBundle(entries, codings);
            try
            {
                using var d = new NativeFHIRDeserializer(valueSetDictionaryFolder: CodesFile());
                for (int i = 0; i < 3; i++)
                {
                    var bundle = (Hl7.Fhir.Model.Bundle)d.DeserializeFile(file, i % 2 == 0)!;
                    Assert.IsTrue(bundle.Entry.Count > 0);
                    Assert.AreEqual(GCLatencyMode.Interactive, GCSettings.LatencyMode, "the GC mode was left changed");
                }
            }
            finally { File.Delete(file); }
        }

        [TestMethod]
        public void LatencyModeIsRestored_WhenSeveralThreadsMarshalAtOnce()
        {
            RequireWorkstationGc();
            string file = WriteBundle(300, 12);
            try
            {
                using var d = new NativeFHIRDeserializer(valueSetDictionaryFolder: CodesFile());
                int failures = 0;
                Parallel.For(0, 48, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i =>
                {
                    var b = (Hl7.Fhir.Model.Bundle)d.DeserializeFile(file, i % 2 == 0)!;
                    if (b.Entry.Count == 0) System.Threading.Interlocked.Increment(ref failures);
                });
                Assert.AreEqual(0, failures);
                Assert.AreEqual(GCLatencyMode.Interactive, GCSettings.LatencyMode, "the GC mode was left changed after concurrent use");
            }
            finally { File.Delete(file); }
        }

        [TestMethod]
        public void AnApplicationsOwnLatencyChoice_IsLeftAlone()
        {
            RequireWorkstationGc();
            string file = WriteBundle(400, 1);
            var before = GCSettings.LatencyMode;
            try
            {
                GCSettings.LatencyMode = GCLatencyMode.LowLatency;
                using var d = new NativeFHIRDeserializer(valueSetDictionaryFolder: CodesFile());
                d.DeserializeFile(file, true);
                Assert.AreEqual(GCLatencyMode.LowLatency, GCSettings.LatencyMode, "the application's low latency mode was changed");
            }
            finally { GCSettings.LatencyMode = before; File.Delete(file); }
        }

        [TestMethod]
        public void SwitchedOff_TheGcIsNotTouched_AndTheResultIsTheSame()
        {
            RequireWorkstationGc();
            string file = WriteBundle(300, 12);
            try
            {
                using var d = new NativeFHIRDeserializer(valueSetDictionaryFolder: CodesFile());
                var tuned = (Hl7.Fhir.Model.Bundle)d.DeserializeFile(file, true)!;

                NativeFHIRDeserializer.TuneGarbageCollectionForLargeResults = false;
                try
                {
                    var untuned = (Hl7.Fhir.Model.Bundle)d.DeserializeFile(file, true)!;
                    Assert.AreEqual(GCLatencyMode.Interactive, GCSettings.LatencyMode);

                    Assert.AreEqual(tuned.Entry.Count, untuned.Entry.Count);
                    CollectionAssert.AreEqual(tuned.Entry.Select(e => e.Resource.Id).ToArray(), untuned.Entry.Select(e => e.Resource.Id).ToArray());
                    CollectionAssert.AreEqual(
                        tuned.Entry.Select(e => ((Hl7.Fhir.Model.Condition)e.Resource).Code.Coding.Count).ToArray(),
                        untuned.Entry.Select(e => ((Hl7.Fhir.Model.Condition)e.Resource).Code.Coding.Count).ToArray());
                }
                finally { NativeFHIRDeserializer.TuneGarbageCollectionForLargeResults = true; }
            }
            finally { File.Delete(file); }
        }

        [TestMethod]
        public void ARegionThatIsTooSmall_EndsEarlyAndTheCallStillSucceeds()
        {
            RequireWorkstationGc();
            // 5000 entries with 4 codings is ~3MB of JSON: the estimate (4.6x) is much lower than what a graph this wide really allocates
            string file = WriteBundle(5000, 4);
            try
            {
                using var d = new NativeFHIRDeserializer(valueSetDictionaryFolder: CodesFile());
                var b = (Hl7.Fhir.Model.Bundle)d.DeserializeFile(file, false)!;
                Assert.AreEqual(5000, b.Entry.Count);
                Assert.AreEqual(GCLatencyMode.Interactive, GCSettings.LatencyMode);
            }
            finally { File.Delete(file); }
        }

        [TestMethod]
        public void DeserializeFile_WithFilterButNoDictionary_ThrowsAndStaysUsable()
        {
            string file = WriteBundle(10, 1);
            try
            {
                using var d = new NativeFHIRDeserializer();
                for (int i = 0; i < 5; i++)
                    Assert.ThrowsException<Exception>(() => d.DeserializeFile(file, filterOutBadCodes: true));
                Assert.AreEqual(10, ((Hl7.Fhir.Model.Bundle)d.DeserializeFile(file, false)!).Entry.Count);
            }
            finally { File.Delete(file); }
        }
    }
}
