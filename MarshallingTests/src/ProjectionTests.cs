using FHIR_Marshalling;
using Hl7.Fhir.Serialization;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Bundle = Hl7.Fhir.Model.Bundle;
using Condition = Hl7.Fhir.Model.Condition;
using Patient = Hl7.Fhir.Model.Patient;
using Task = Hl7.Fhir.Model.Task;
using AdministrativeGender = Hl7.Fhir.Model.AdministrativeGender;

namespace MarshallingTests
{
    /// <summary>
    /// A FieldProjection keeps only the listed elements of the listed resource types, applied after the code filter. These check that
    /// what is kept is exactly what it should be, resource by resource, by comparing the JSON of a projected result with the
    /// JSON of the same file without the projection.
    /// </summary>
    [TestClass]
    public class ProjectionTests
    {
        private static string TestData([CallerFilePath] string thisFile = "")
            => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", "TestData"));
        private static string CodesFile() => Path.Combine(TestData(), "MY25_AllCodes.txt");

        private static FieldProjection MeasureProjection(bool dropUnlisted = false)
        {
            string dir = Path.Combine(TestData(), "DataRequirements");
            if (!Directory.Exists(dir) || Directory.GetFiles(dir, "*.json").Length == 0)
                Assert.Inconclusive("no measure bundles in TestData/DataRequirements");
            return FieldProjection.FromDataRequirementFiles(Directory.GetFiles(dir, "*.json"), dropUnlistedResourceTypes: dropUnlisted);
        }

        private static string[] GeneratedFiles(bool includeBig = false)
        {
            string dir = Path.Combine(TestData(), "Generated");
            if (!Directory.Exists(dir)) Assert.Inconclusive("generate the data first: node MarshallingTests/tools/generate-test-data.js");
            return Directory.GetFiles(dir, "*.json").Where(f => !Path.GetFileName(f).StartsWith("manifest")
                && (includeBig || new FileInfo(f).Length < 14_000_000)).OrderBy(f => f).ToArray();
        }

        private static readonly FhirJsonSerializer Serializer = new FhirJsonSerializer();

        private static Dictionary<string, string> Properties(Hl7.Fhir.Model.Resource r)
        {
            using var doc = JsonDocument.Parse(Serializer.SerializeToString(r));
            return doc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetRawText());
        }

        // does the JSON property (onsetDateTime, _birthDate...) belong to one of the kept elements (onset, birthDate...)?
        private static bool IsKept(string property, ICollection<string> keep)
        {
            string name = property.StartsWith("_") ? property.Substring(1) : property;
            foreach (string k in keep)
            {
                if (name == k) return true;
                if (name.Length > k.Length && name.StartsWith(k, StringComparison.Ordinal) && char.IsUpper(name[k.Length])) return true; // choice
            }
            return false;
        }

        private static string Json(Hl7.Fhir.Model.Resource? r) => r == null ? "" : Serializer.SerializeToString(r);

        private static string Inline(string resources, string type = "collection")
            => "{\"resourceType\":\"Bundle\",\"type\":\"" + type + "\",\"entry\":[" + resources + "]}";

        // ------------------------------------------------------------------------------------------------------

        [TestMethod]
        public void TheMeasureBundles_GiveAKeepListPerResourceType()
        {
            using var projection = MeasureProjection();
            Assert.AreEqual(15, projection.Elements.Count);
            Assert.AreEqual(0, projection.KeptWhole.Count, "every requirement lists mustSupport, so nothing has to be kept whole");

            CollectionAssert.AreEquivalent(new[] { "onset", "code", "abatement", "id", "encounter" }, projection.Elements["Condition"].ToArray());
            CollectionAssert.AreEquivalent(new[] { "id", "identifier" }, projection.Elements["Location"].ToArray());
            Assert.IsTrue(projection.Elements["Claim"].Contains("item.serviced"), "paths of code and date filters are added to mustSupport");
            StringAssert.Contains(projection.Spec, "*: subject patient");
        }

        [TestMethod]
        public void ARequirementWithoutMustSupport_KeepsThatTypeWhole()
        {
            string library = @"{""resourceType"":""Library"",""dataRequirement"":[
                {""type"":""Condition"",""mustSupport"":[""code""]},
                {""type"":""Condition"",""codeFilter"":[{""path"":""code""}]},
                {""type"":""Encounter"",""mustSupport"":[""period""],""dateFilter"":[{""path"":""period""}]}]}";
            using var projection = FieldProjection.FromDataRequirements(library);

            CollectionAssert.AreEqual(new[] { "Condition" }, projection.KeptWhole.ToArray());
            Assert.IsFalse(projection.Elements.ContainsKey("Condition"));
            CollectionAssert.AreEqual(new[] { "period" }, projection.Elements["Encounter"].ToArray());
        }

        [TestMethod]
        public void RequirementsOfSeveralLibrariesInABundleAreUnioned()
        {
            string bundle = Inline(
                @"{""resource"":{""resourceType"":""Library"",""dataRequirement"":[{""type"":""Condition"",""mustSupport"":[""code""]}]}},
                  {""resource"":{""resourceType"":""Library"",""dataRequirement"":[{""type"":""Condition"",""mustSupport"":[""onset"",""code""]}]}},
                  {""resource"":{""resourceType"":""Measure""}}", "transaction");
            using var projection = FieldProjection.FromDataRequirements(bundle);
            CollectionAssert.AreEqual(new[] { "code", "onset" }, projection.Elements["Condition"].ToArray());
        }

        [TestMethod]
        public void WithoutAProjection_EveryResourceIsReturnedWhole()
        {
            string file = Directory.GetFiles(Path.Combine(TestData(), "Generated"), "05_*.json").FirstOrDefault()
                ?? throw new AssertInconclusiveException("generate the data first");
            using var plain = new NativeFHIRDeserializer(valueSetDictionaryFolder: CodesFile());
            var before = Json(plain.DeserializeFile(file, true));

            // set, used, and set back to nothing: the same as never having had one
            using var projection = MeasureProjection();
            plain.Projection = projection;
            Assert.AreNotEqual(before, Json(plain.DeserializeFile(file, true)), "the projection should have removed something");
            plain.Projection = null;
            Assert.AreEqual(before, Json(plain.DeserializeFile(file, true)));
        }

        [DataTestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void Projected_IsTheFullResultWithOnlyTheUnlistedElementsRemoved(bool filter)
        {
            using var projection = MeasureProjection();
            using var plain = new NativeFHIRDeserializer(valueSetDictionaryFolder: CodesFile());
            using var projected = new NativeFHIRDeserializer(valueSetDictionaryFolder: CodesFile(), projection: projection);

            var always = new[] { "id", "meta", "subject", "patient", "resourceType" };
            int resources = 0, prunedSomething = 0;

            foreach (string file in GeneratedFiles())
            {
                var full = (Bundle)plain.DeserializeFile(file, filter)!;
                var cut = (Bundle)projected.DeserializeFile(file, filter)!;

                Assert.AreEqual(full.Entry.Count, cut.Entry.Count, Path.GetFileName(file) + ": a projection must not change which entries are kept");
                for (int i = 0; i < full.Entry.Count; i++)
                {
                    var a = full.Entry[i].Resource;
                    var b = cut.Entry[i].Resource;
                    Assert.AreEqual(a.TypeName, b.TypeName);
                    Assert.AreEqual(a.Id, b.Id);

                    var original = Properties(a);
                    var result = Properties(b);
                    resources++;

                    if (!projection.Elements.TryGetValue(a.TypeName, out var listed))
                    {
                        CollectionAssert.AreEquivalent(original.Keys.ToArray(), result.Keys.ToArray(), a.TypeName + " is not listed, so it stays whole");
                        foreach (var kv in original) Assert.AreEqual(kv.Value, result[kv.Key]);
                        continue;
                    }

                    var keep = listed.Select(p => p.Split('.')[0]).Concat(always).ToList();
                    foreach (var kv in original)
                    {
                        if (kv.Key == "resourceType" || IsKept(kv.Key, keep))
                        {
                            Assert.IsTrue(result.ContainsKey(kv.Key), $"{a.TypeName}.{kv.Key} is kept but missing from the result");
                            Assert.AreEqual(kv.Value, result[kv.Key], $"{a.TypeName}.{kv.Key} changed");
                        }
                        else
                        {
                            Assert.IsFalse(result.ContainsKey(kv.Key), $"{a.TypeName}.{kv.Key} is not listed but is still there");
                            prunedSomething++;
                        }
                    }
                    foreach (var key in result.Keys) Assert.IsTrue(original.ContainsKey(key), "projection added " + key);
                }
            }

            Assert.IsTrue(resources > 0);
            Assert.IsTrue(prunedSomething > 0, "nothing was pruned: is the projection applied?");
        }

        [TestMethod]
        public void TheFullBundles_HaveEntriesKeptOnlyByElementsNoMeasureReads()
        {
            string file = Directory.GetFiles(Path.Combine(TestData(), "Generated"), "06_full_patient_300.json").FirstOrDefault()
                ?? throw new AssertInconclusiveException("generate the data first");
            var good = new HashSet<string>(File.ReadLines(CodesFile()));
            using var projection = MeasureProjection();
            using var d = new NativeFHIRDeserializer(valueSetDictionaryFolder: CodesFile(), projection: projection);

            var bundle = (Bundle)d.DeserializeFile(file, true)!;
            int decoys = 0, withCode = 0;
            foreach (var entry in bundle.Entry)
            {
                if (entry.Resource is not Condition c) continue;
                // Condition.code is read by the measures and kept; verificationStatus, bodySite ... are not
                bool codeIsGood = c.Code?.Coding.Any(cd => cd.Code != null && good.Contains(cd.Code)) == true;
                if (codeIsGood) withCode++;
                else
                {
                    decoys++;
                    Assert.AreEqual(0, c.BodySite.Count, "bodySite is not read by the measures, it must be gone");
                    Assert.IsNull(c.Severity);
                }
            }
            Assert.IsTrue(withCode > 0, "some conditions are kept by their code");
            Assert.IsTrue(decoys > 0, "some conditions are kept only through an element the projection removes (a decoy or a reference): the filter has to see those elements");
        }

        [TestMethod]
        public void ChoiceElements_CanBeListedWithOrWithoutTheirType()
        {
            string json = Inline(@"{""resource"":{""resourceType"":""Condition"",""id"":""c1"",""subject"":{""reference"":""Patient/p""},
                ""code"":{""text"":""t""},""onsetDateTime"":""2024-02-03"",""abatementPeriod"":{""start"":""2024-03-01""},
                ""recordedDate"":""2024-04-01"",""severity"":{""text"":""x""}}}");

            foreach (string spec in new[] { "Condition: onset abatement", "Condition: onsetDateTime, abatementPeriod", "Condition: onset[x] abatement[x]" })
            {
                using var projection = FieldProjection.FromSpec("*: subject patient\n" + spec);
                using var d = new NativeFHIRDeserializer(projection: projection);
                var c = (Condition)((Bundle)d.DeserializeString(json)!).Entry[0].Resource;
                Assert.IsNotNull(c.Onset, spec);
                Assert.IsNotNull(c.Abatement, spec);
                Assert.IsNull(c.Code, spec);
                Assert.IsNull(c.RecordedDateElement, spec);
                Assert.IsNull(c.Severity, spec);
                Assert.AreEqual("c1", c.Id, "id is always kept");
                Assert.IsNotNull(c.Subject, "a reference to the patient is always kept");
            }
        }

        [TestMethod]
        public void ListsArePrunedWithTheirCounts_AndKeptWhenListed()
        {
            string json = Inline(@"{""resource"":{""resourceType"":""Patient"",""id"":""p"",""gender"":""female"",
                ""identifier"":[{""value"":""a""},{""value"":""b""}],""name"":[{""family"":""F"",""given"":[""A"",""B""]}],
                ""telecom"":[{""value"":""1""}]}}");

            using (var projection = FieldProjection.FromSpec("Patient: gender name"))
            using (var d = new NativeFHIRDeserializer(projection: projection))
            {
                var p = (Patient)((Bundle)d.DeserializeString(json)!).Entry[0].Resource;
                Assert.AreEqual(0, p.Identifier.Count);
                Assert.AreEqual(0, p.Telecom.Count);
                Assert.AreEqual(1, p.Name.Count);
                CollectionAssert.AreEqual(new[] { "A", "B" }, p.Name[0].Given.ToArray());
                Assert.AreEqual(AdministrativeGender.Female, p.Gender);
            }
        }

        [TestMethod]
        public void ExtensionsOnPrimitives_AreKeptWithTheirElement_AndDoNotBreakWhenTheElementIsPruned()
        {
            string json = Inline(@"{""resource"":{""resourceType"":""Patient"",""id"":""p"",""birthDate"":""1970-01-02"",
                ""_birthDate"":{""extension"":[{""url"":""http://hl7.org/fhir/StructureDefinition/patient-birthTime"",""valueDateTime"":""1970-01-02T03:04:05Z""}]},
                ""gender"":""male""}}");

            using (var keep = FieldProjection.FromSpec("Patient: birthDate"))
            using (var d = new NativeFHIRDeserializer(projection: keep))
            {
                var p = (Patient)((Bundle)d.DeserializeString(json)!).Entry[0].Resource;
                Assert.AreEqual("1970-01-02", p.BirthDate);
                Assert.IsNotNull(p.BirthDateElement.Extension.FirstOrDefault(), "the extension of a kept element survives");
                Assert.IsNull(p.Gender);
            }
            using (var drop = FieldProjection.FromSpec("Patient: gender"))
            using (var d = new NativeFHIRDeserializer(projection: drop))
            {
                var p = (Patient)((Bundle)d.DeserializeString(json)!).Entry[0].Resource;
                Assert.IsNull(p.BirthDate);
                Assert.AreEqual(AdministrativeGender.Male, p.Gender);
            }
        }

        [TestMethod]
        public void UnlistedResourceTypes_AreKeptWhole_OrDroppedOnRequest()
        {
            string json = Inline(
                @"{""resource"":{""resourceType"":""Condition"",""id"":""c"",""subject"":{""reference"":""Patient/p""},""code"":{""text"":""t""},""recordedDate"":""2024-01-01""}},
                  {""resource"":{""resourceType"":""Task"",""id"":""t"",""status"":""completed"",""intent"":""order"",""description"":""stays""}},
                  {""resource"":{""resourceType"":""Patient"",""id"":""p"",""gender"":""female""}}");

            using (var whole = FieldProjection.FromSpec("Condition: code"))
            using (var d = new NativeFHIRDeserializer(projection: whole))
            {
                var bundle = (Bundle)d.DeserializeString(json)!;
                Assert.AreEqual(3, bundle.Entry.Count);
                Assert.AreEqual("stays", ((Task)bundle.Entry[1].Resource).Description, "no line for Task: it is whole");
                Assert.AreEqual(AdministrativeGender.Female, ((Patient)bundle.Entry[2].Resource).Gender);
                Assert.IsNull(((Condition)bundle.Entry[0].Resource).RecordedDateElement);
            }

            using (var drop = FieldProjection.FromSpec("Condition: code\nPatient: gender\n@drop_unlisted"))
            using (var d = new NativeFHIRDeserializer(projection: drop))
            {
                var bundle = (Bundle)d.DeserializeString(json)!;
                CollectionAssert.AreEqual(new[] { "Condition", "Patient" }, bundle.Entry.Select(e => e.Resource.TypeName).ToArray());
            }
        }

        [TestMethod]
        public void FilteringByCodeStillSeesElementsThatAreNotKept()
        {
            // the only good code is in verificationStatus, which the projection does not list: the entry is still kept by the filter
            string path = Path.GetTempFileName();
            try
            {
                string good = File.ReadLines(CodesFile()).First();
                string coding = "{\"system\":\"http://www.cms.gov/Medicare/Coding/HCPCSReleaseCodeSets\",\"code\":\"" + good + "\"}";
                File.WriteAllText(path, Inline(
                    @"{""resource"":{""resourceType"":""Condition"",""id"":""c1"",""subject"":{""reference"":""Patient/p""},""verificationStatus"":{""coding"":[" + coding + @"]},""code"":{""text"":""t""}}},
                      {""resource"":{""resourceType"":""Condition"",""id"":""c2"",""subject"":{""reference"":""Patient/p""},""code"":{""text"":""t""}}},
                      {""resource"":{""resourceType"":""Patient"",""id"":""p""}}"));

                using var projection = FieldProjection.FromSpec("Condition: code");
                using var d = new NativeFHIRDeserializer(valueSetDictionaryFolder: CodesFile(), projection: projection);
                var bundle = (Bundle)d.DeserializeFile(path, true)!;

                CollectionAssert.AreEquivalent(new[] { "c1", "p" }, bundle.Entry.Select(e => e.Resource.Id).ToArray());
                Assert.IsNull(((Condition)bundle.Entry.First(e => e.Resource.Id == "c1").Resource).VerificationStatus, "...and the element is gone from the result");
            }
            finally { File.Delete(path); }
        }

        [TestMethod]
        public void OneProjection_CanBeSharedByManyDeserializersAndThreads()
        {
            string file = GeneratedFiles().First(f => Path.GetFileName(f).StartsWith("05_"));
            using var projection = MeasureProjection();
            using var reference = new NativeFHIRDeserializer(valueSetDictionaryFolder: CodesFile(), projection: projection);
            string expected = Json(reference.DeserializeFile(file, true));

            int bad = 0;
            System.Threading.Tasks.Parallel.For(0, 16, new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = 8 }, _ =>
            {
                if (Json(reference.DeserializeFile(file, true)) != expected) System.Threading.Interlocked.Increment(ref bad);
            });
            Assert.AreEqual(0, bad);
        }

        [TestMethod]
        public void ASpecWithNoKnownTypes_DoesNothing()
        {
            string json = Inline(@"{""resource"":{""resourceType"":""Patient"",""id"":""p"",""gender"":""female""}}");
            using var projection = FieldProjection.FromSpec("NotAResource: a b\n");
            using var d = new NativeFHIRDeserializer(projection: projection);
            Assert.AreEqual(AdministrativeGender.Female, ((Patient)((Bundle)d.DeserializeString(json)!).Entry[0].Resource).Gender);
        }
    }
}
