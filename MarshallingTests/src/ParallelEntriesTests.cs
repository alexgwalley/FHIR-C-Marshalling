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

        private static string Entries(int count)
        {
            var sb = new StringBuilder("{\"resourceType\":\"Bundle\",\"type\":\"collection\",\"entry\":[");
            for (int i = 0; i < count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append($"{{\"fullUrl\":\"urn:{i}\",\"resource\":{{\"resourceType\":\"Patient\",\"id\":\"p{i}\",\"name\":[{{\"family\":\"F{i}\",\"given\":[\"a\",\"b\"]}}]}}}}");
            }
            return sb.Append("]}").ToString();
        }

        [TestMethod]
        public void EntriesStayInOrder_AtAnySize()
        {
            using var d = new NativeFHIRDeserializer();
            foreach (int count in new[] { 0, 1, 2, 15, 16, 17, 100, 1000 })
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
                int count = 50 + round * 37;
                var bundle = (Bundle)d.DeserializeString(Entries(count))!;
                Assert.AreEqual(count, bundle.Entry.Count);
                Assert.AreEqual($"p{count - 1}", ((Patient)bundle.Entry[count - 1].Resource).Id);
            }
        }

        [TestMethod]
        public void ManyCallsAtOnce_EachWithThreads()
        {
            using var d = new NativeFHIRDeserializer { ParseThreads = 3 };
            string json = Entries(300);
            System.Threading.Tasks.Parallel.For(0, 16, new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = 4 }, _ =>
            {
                var bundle = (Bundle)d.DeserializeString(json)!;
                Assert.AreEqual(300, bundle.Entry.Count);
                Assert.AreEqual("p299", ((Patient)bundle.Entry[299].Resource).Id);
            });
        }
    }
}
