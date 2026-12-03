using FHIR_Marshalling;
using Hl7.Fhir.Serialization;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using Bundle = Hl7.Fhir.Model.Bundle;
using Patient = Hl7.Fhir.Model.Patient;

namespace MarshallingTests
{
    /// <summary>Parsing the entries of a bundle on several native threads must give exactly the result of one thread.</summary>
    [TestClass]
    public class ParallelEntriesTests
    {
        private static string TestData([CallerFilePath] string thisFile = "")
            => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", "TestData"));

        private static readonly FhirJsonSerializer Serializer = new FhirJsonSerializer();
        private static string Json(Hl7.Fhir.Model.Resource? r) => r == null ? "" : Serializer.SerializeToString(r);

        [TestMethod]
        public void GeneratedBundles_AreTheSameWithThreads()
        {
            string dir = Path.Combine(TestData(), "Generated");
            if (!Directory.Exists(dir)) Assert.Inconclusive("generate the data first");
            string[] reqs = Directory.GetFiles(Path.Combine(TestData(), "DataRequirements"), "*.json");
            if (reqs.Length == 0) Assert.Inconclusive("no measure bundles");

            using var projection = FieldProjection.FromDataRequirementFiles(reqs);
            using var d = new NativeFHIRDeserializer(valueSetDictionaryFolder: Path.Combine(TestData(), "MY25_AllCodes.txt"));
            var files = Directory.GetFiles(dir, "*.json").Where(f => !Path.GetFileName(f).StartsWith("manifest") && new FileInfo(f).Length < 14_000_000).OrderBy(f => f).ToArray();
            Assert.IsTrue(files.Length > 0);

            foreach (string file in files)
            foreach (bool filter in new[] { false, true })
            foreach (bool project in new[] { false, true })
            {
                d.Projection = project ? projection : null;
                d.ParseThreads = 0;
                string expected = Json(d.DeserializeFile(file, filter));
                foreach (int threads in new[] { 2, 4, -1 })
                {
                    d.ParseThreads = threads;
                    Assert.AreEqual(expected, Json(d.DeserializeFile(file, filter)), $"{Path.GetFileName(file)} filter={filter} projection={project} threads={threads}");
                }
            }
        }

        // Big enough for the entries to be found by the structural scan (see entry_split.h) with the chunk boundaries all over the
        // place. The text is full of what could confuse it: braces, brackets, quotes and runs of backslashes inside strings, an
        // "entry" string that is a value, members after the array that have objects in them.
        private static string Tricky(int count, bool entryFirst)
        {
            char bs = (char)92;
            var sb = new StringBuilder();
            string tail = """
                "signature":{"who":{"display":"x"},"type":[{"code":"y"}]},"link":[{"relation":"self","url":"http://a/{b}"}]
                """;
            sb.Append("{\"resourceType\":\"Bundle\",");
            if (!entryFirst) sb.Append("\"id\":\"entry\",\"type\":\"collection\",\"link\":[{\"relation\":\"x\",\"url\":\"u\"}],");
            sb.Append("\"entry\":[");
            for (int i = 0; i < count; i++)
            {
                if (i > 0) sb.Append(i % 7 == 0 ? " ,\n  " : ",");
                // backslashes of every run length, quotes, braces and brackets inside the strings (the serializer escapes them)
                string nasty = new string(bs, 1 + i % 5) + "\"}]{[" + new string(bs, i % 4 * 2) + bs;
                string json = System.Text.Json.JsonSerializer.Serialize("text " + nasty + i + " {not an entry} [x] \"quoted\" " + bs + " end");
                sb.Append("{\"fullUrl\":\"urn:" + i + "\",\"resource\":{\"resourceType\":\"Patient\",\"id\":\"p" + i + "\",\"text\":{\"status\":\"generated\",\"div\":" + json + "},");
                sb.Append("\"name\":[{\"family\":\"F" + i + "\",\"given\":[\"a\",\"b\"]}],\"contained\":[{\"resourceType\":\"Organization\",\"id\":\"o" + i + "\",\"name\":" + json + "}]}}");
            }
            sb.Append(']');
            sb.Append(entryFirst ? "," + tail : ",\"signature\":{\"x\":{\"y\":{}}}");
            sb.Append(",\"total\":" + count + "}");
            return sb.ToString();
        }

        [TestMethod]
        public void TheStructuralScan_FindsEntries_ThatAreHardToFind()
        {
            using var d = new NativeFHIRDeserializer();
            foreach (bool entryFirst in new[] { true, false })
            foreach (int count in new[] { 3000, 4001 })
            {
                string json = Tricky(count, entryFirst);
                Assert.IsTrue(json.Length > 1_100_000, "must be big enough for the scan: " + json.Length);

                d.ParseThreads = 0;
                var expected = (Bundle)d.DeserializeString(json)!;
                string expectedJson = Json(expected);
                Assert.AreEqual(count, expected.Entry.Count);

                foreach (int threads in new[] { 2, 3, 8 })
                {
                    d.ParseThreads = threads;
                    var actual = (Bundle)d.DeserializeString(json)!;
                    Assert.AreEqual(count, actual.Entry.Count, $"threads {threads} entryFirst {entryFirst}");
                    Assert.AreEqual(expectedJson, Json(actual), $"threads {threads} entryFirst {entryFirst}");
                }
            }
        }

        [TestMethod]
        public void ADocumentThatIsNotABundleWithEntries_FallsBackToTheOrdinaryPath()
        {
            using var d = new NativeFHIRDeserializer { ParseThreads = 4 };
            // a List has "entry" too, and a big one is where the scan would be tried
            var sb = new StringBuilder("{\"resourceType\":\"List\",\"status\":\"current\",\"mode\":\"working\",\"entry\":[");
            for (int i = 0; i < 20000; i++) sb.Append((i > 0 ? "," : "") + "{\"item\":{\"display\":\"item " + i + " padding padding padding padding padding\"}}");
            sb.Append("]}");
            Assert.IsTrue(sb.Length > 1_100_000);
            var list = (Hl7.Fhir.Model.List)d.DeserializeString(sb.ToString())!;
            Assert.AreEqual(20000, list.Entry.Count);
        }

        [TestMethod]
        public void TheBigBundles_AreTheSameWithThreads()
        {
            string file = Path.Combine(TestData(), "Generated", "full_whale_10500.json");
            if (!File.Exists(file)) Assert.Inconclusive("generate the data first");
            string[] reqs = Directory.GetFiles(Path.Combine(TestData(), "DataRequirements"), "*.json");
            using var projection = FieldProjection.FromDataRequirementFiles(reqs);
            using var d = new NativeFHIRDeserializer(valueSetDictionaryFolder: Path.Combine(TestData(), "MY25_AllCodes.txt")) { Projection = projection };
            string expected = Json(d.DeserializeFile(file, true));
            d.ParseThreads = 8;
            Assert.AreEqual(expected, Json(d.DeserializeFile(file, true)));
        }

        // ~700 bytes of text in every entry: 1000 of them are over the size under which a bundle is parsed on one thread
        private static readonly string Padding = new string('x', 600);

        private static string Entries(int count)
        {
            var sb = new StringBuilder("{\"resourceType\":\"Bundle\",\"type\":\"collection\",\"entry\":[");
            for (int i = 0; i < count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append($"{{\"fullUrl\":\"urn:{i}\",\"resource\":{{\"resourceType\":\"Patient\",\"id\":\"p{i}\",\"text\":{{\"status\":\"generated\",\"div\":\"<div>{Padding}</div>\"}},\"name\":[{{\"family\":\"F{i}\",\"given\":[\"a\",\"b\"]}}]}}}}");
            }
            return sb.Append("]}").ToString();
        }

        [TestMethod]
        public void EntriesStayInOrder_AtAnySize()
        {
            using var d = new NativeFHIRDeserializer();
            foreach (int count in new[] { 0, 1, 2, 15, 16, 17, 100, 1000, 2500 })
            foreach (int threads in new[] { 2, 3, 8 })
            {
                d.ParseThreads = threads;
                var bundle = (Bundle)d.DeserializeString(Entries(count))!;
                Assert.AreEqual(count, bundle.Entry.Count, $"count {count} threads {threads}");
                for (int i = 0; i < count; i++)
                {
                    Assert.AreEqual($"urn:{i}", bundle.Entry[i].FullUrl);
                    Assert.AreEqual($"p{i}", ((Patient)bundle.Entry[i].Resource).Id);
                    Assert.AreEqual($"F{i}", ((Patient)bundle.Entry[i].Resource).Name[0].Family);
                }
            }
        }

        [TestMethod]
        public void ReusingTheContext_AcrossCalls_StaysCorrect()
        {
            using var d = new NativeFHIRDeserializer();
            for (int round = 0; round < 6; round++)
            {
                d.ParseThreads = round % 2 == 0 ? 4 : 0; // threads on and off on the same pooled contexts
                int count = 900 + round * 150;
                var bundle = (Bundle)d.DeserializeString(Entries(count))!;
                Assert.AreEqual(count, bundle.Entry.Count);
                Assert.AreEqual($"p{count - 1}", ((Patient)bundle.Entry[count - 1].Resource).Id);
            }
        }

        [TestMethod]
        public void ManyCallsAtOnce_EachWithThreads()
        {
            using var d = new NativeFHIRDeserializer { ParseThreads = 3 };
            string json = Entries(1500);
            System.Threading.Tasks.Parallel.For(0, 16, new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = 4 }, _ =>
            {
                var bundle = (Bundle)d.DeserializeString(json)!;
                Assert.AreEqual(1500, bundle.Entry.Count);
                Assert.AreEqual("p1499", ((Patient)bundle.Entry[1499].Resource).Id);
            });
        }
    }
}
