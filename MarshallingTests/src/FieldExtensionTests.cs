using NativeFHIRDeserializer = FHIR_Marshalling.NativeFHIRDeserializer;
using Hl7.Fhir.Model;
using Hl7.Fhir.Serialization;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Linq;

namespace MarshallingTests
{
    /// <summary>
    /// Extensions on a primitive: "birthDate": "1980-02-03", "_birthDate": { "extension": [ ... ] }.
    /// The generated marshalling used to take the address of the native __field_extensions field instead of the pointer
    /// stored in it, and threw a NullReferenceException for any resource that had one.
    /// </summary>
    [TestClass]
    public class FieldExtensionTests
    {
        private static string J(string s) => s.Replace('\'', '"');

        private const string BirthTime = "http://hl7.org/fhir/StructureDefinition/patient-birthTime";

        private static Patient ParsePatient(string json)
        {
            using var d = new NativeFHIRDeserializer();
            return (Patient)d.DeserializeString(J(json))!;
        }

        [TestMethod]
        public void ExtensionOnAPrimitiveWithAValue()
        {
            var p = ParsePatient("{'resourceType':'Patient','id':'p','birthDate':'1980-02-03','_birthDate':{'extension':[{'url':'" + BirthTime + "','valueDateTime':'1980-02-03T04:05:06Z'}]}}");

            Assert.AreEqual("1980-02-03", p.BirthDate);
            Assert.AreEqual(1, p.BirthDateElement.Extension.Count);
            Assert.AreEqual(BirthTime, p.BirthDateElement.Extension[0].Url);
            StringAssert.StartsWith(((FhirDateTime)p.BirthDateElement.Extension[0].Value).Value, "1980-02-03T04:05:06"); // the native date round trip writes +00:00 for Z
        }

        [TestMethod]
        public void SeveralExtensionsOnOneField()
        {
            var p = ParsePatient("{'resourceType':'Patient','id':'p','gender':'female','_gender':{'extension':[{'url':'http://a','valueString':'one'},{'url':'http://b','valueString':'two'},{'url':'http://c','valueBoolean':true}]}}");

            Assert.AreEqual(AdministrativeGender.Female, p.Gender);
            Assert.AreEqual(3, p.GenderElement.Extension.Count);
            CollectionAssert.AreEqual(new[] { "http://a", "http://b", "http://c" }, p.GenderElement.Extension.Select(e => e.Url).ToArray());
            Assert.AreEqual("two", ((FhirString)p.GenderElement.Extension[1].Value).Value);
            Assert.AreEqual(true, ((FhirBoolean)p.GenderElement.Extension[2].Value).Value);
        }

        [TestMethod]
        public void ExtensionsOnSeveralFieldsOfTheSameResource()
        {
            var p = ParsePatient("{'resourceType':'Patient','id':'p','active':true,'_active':{'extension':[{'url':'http://active','valueString':'a'}]},"
                + "'birthDate':'1980-02-03','_birthDate':{'extension':[{'url':'http://birth','valueString':'b'}]},"
                + "'gender':'male','_gender':{'extension':[{'url':'http://gender','valueString':'g'}]}}");

            Assert.AreEqual("http://active", p.ActiveElement.Extension.Single().Url);
            Assert.AreEqual("http://birth", p.BirthDateElement.Extension.Single().Url);
            Assert.AreEqual("http://gender", p.GenderElement.Extension.Single().Url);
            Assert.AreEqual(true, p.Active);
        }

        [TestMethod]
        public void ExtensionOnAPrimitiveWithNoValue()
        {
            // "_birthDate" without "birthDate" is valid FHIR (e.g. data-absent-reason)
            var p = ParsePatient("{'resourceType':'Patient','id':'p','_birthDate':{'extension':[{'url':'http://hl7.org/fhir/StructureDefinition/data-absent-reason','valueCode':'unknown'}]}}");

            Assert.IsNotNull(p.BirthDateElement);
            Assert.IsNull(p.BirthDate);
            Assert.AreEqual(1, p.BirthDateElement.Extension.Count);
            Assert.AreEqual("unknown", ((Code)p.BirthDateElement.Extension[0].Value).Value);
        }

        [TestMethod]
        public void ExtensionOnAPrimitiveInsideANestedElement()
        {
            var p = ParsePatient("{'resourceType':'Patient','id':'p','name':[{'family':'F','_family':{'extension':[{'url':'http://qualifier','valueString':'q'}]},'given':['G']}]}");

            Assert.AreEqual("F", p.Name[0].Family);
            Assert.AreEqual("http://qualifier", p.Name[0].FamilyElement.Extension.Single().Url);
            Assert.AreEqual("G", p.Name[0].Given.Single());
        }

        [TestMethod]
        public void ExtensionOnAChoiceTypedPrimitive()
        {
            using var d = new NativeFHIRDeserializer();

            // onset[x] as a dateTime, with a value
            var c = (Condition)d.DeserializeString(J("{'resourceType':'Condition','id':'c','onsetDateTime':'2020-01-01','_onsetDateTime':{'extension':[{'url':'http://onset','valueString':'o'}]}}"))!;
            var onset = (FhirDateTime)c.Onset;
            StringAssert.StartsWith(onset.Value, "2020-01-01");
            Assert.AreEqual("http://onset", onset.Extension.Single().Url);

            // value[x] as a string, and as a boolean
            var s = (Observation)d.DeserializeString(J("{'resourceType':'Observation','id':'o','status':'final','code':{'text':'t'},'valueString':'abc','_valueString':{'extension':[{'url':'http://v','valueString':'e'}]}}"))!;
            Assert.AreEqual("abc", ((FhirString)s.Value).Value);
            Assert.AreEqual("http://v", ((FhirString)s.Value).Extension.Single().Url);

            var b = (Observation)d.DeserializeString(J("{'resourceType':'Observation','id':'o','status':'final','code':{'text':'t'},'valueBoolean':true,'_valueBoolean':{'extension':[{'url':'http://b','valueString':'e'}]}}"))!;
            Assert.AreEqual(true, ((FhirBoolean)b.Value).Value);
            Assert.AreEqual("http://b", ((FhirBoolean)b.Value).Extension.Single().Url);

            // an extension with no value of its own
            var n = (Condition)d.DeserializeString(J("{'resourceType':'Condition','id':'c','_onsetDateTime':{'extension':[{'url':'http://absent','valueCode':'unknown'}]}}"))!;
            var empty = (FhirDateTime)n.Onset;
            Assert.IsNull(empty.Value);
            Assert.AreEqual("http://absent", empty.Extension.Single().Url);
        }

        [TestMethod]
        public void BigBundleWithFieldExtensions_IsTheSameMarshalledOnSeveralThreads()
        {
            var entries = Enumerable.Range(0, 600).Select(i =>
                "{'resource':{'resourceType':'Patient','id':'p" + i + "','birthDate':'19" + (10 + i % 80) + "-02-03','_birthDate':{'extension':[{'url':'http://b','valueString':'b" + i + "'}]},"
                + "'gender':'female','_gender':{'extension':[{'url':'http://g','valueString':'g" + i + "'}]}}},"
                + "{'resource':{'resourceType':'Condition','id':'c" + i + "','onsetDateTime':'2020-01-01','_onsetDateTime':{'extension':[{'url':'http://o','valueString':'o" + i + "'}]},'subject':{'reference':'Patient/p" + i + "'}}}");
            string json = J("{'resourceType':'Bundle','entry':[" + string.Join(",", entries) + "]}");

            var options = new System.Text.Json.JsonSerializerOptions().ForFhir(ModelInfo.ModelInspector);
            using var sequential = new NativeFHIRDeserializer();
            using var parallel = new NativeFHIRDeserializer(marshalParallelism: 8);

            var a = (Bundle)sequential.DeserializeString(json)!;
            var b = (Bundle)parallel.DeserializeString(json)!;

            Assert.AreEqual(1200, a.Entry.Count);
            Assert.AreEqual("g599", ((FhirString)((Patient)a.Entry[1198].Resource).GenderElement.Extension.Single().Value).Value);
            Assert.AreEqual(System.Text.Json.JsonSerializer.Serialize(a, options), System.Text.Json.JsonSerializer.Serialize(b, options));
        }

        [TestMethod]
        public void ResourceLevelExtensionsAreNotMixedWithFieldExtensions()
        {
            var p = ParsePatient("{'resourceType':'Patient','id':'p','extension':[{'url':'http://resource-level','valueString':'r'}],"
                + "'birthDate':'1980-02-03','_birthDate':{'extension':[{'url':'http://field-level','valueString':'f'}]}}");

            Assert.AreEqual("http://resource-level", p.Extension.Single().Url);
            Assert.AreEqual("http://field-level", p.BirthDateElement.Extension.Single().Url);
        }

        [TestMethod]
        public void NoFieldExtensions_LeavesNoExtensionsAnywhere()
        {
            var p = ParsePatient("{'resourceType':'Patient','id':'p','birthDate':'1980-02-03','gender':'male'}");

            Assert.AreEqual(0, p.Extension.Count);
            Assert.AreEqual(0, p.BirthDateElement.Extension.Count);
            Assert.AreEqual(0, p.GenderElement.Extension.Count);
        }

        [TestMethod]
        public void RoundTripsThroughTheFhirSerializer()
        {
            var options = new System.Text.Json.JsonSerializerOptions().ForFhir(ModelInfo.ModelInspector);
            var p = ParsePatient("{'resourceType':'Patient','id':'p','birthDate':'1980-02-03','_birthDate':{'extension':[{'url':'" + BirthTime + "','valueDateTime':'1980-02-03T04:05:06Z'}]}}");

            string json = System.Text.Json.JsonSerializer.Serialize(p, options);
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var root = doc.RootElement;
            Assert.AreEqual("1980-02-03", root.GetProperty("birthDate").GetString());
            var ext = root.GetProperty("_birthDate").GetProperty("extension")[0];
            Assert.AreEqual(BirthTime, ext.GetProperty("url").GetString());
            StringAssert.StartsWith(ext.GetProperty("valueDateTime").GetString(), "1980-02-03T04:05:06");
            Assert.IsFalse(root.TryGetProperty("extension", out _), "no resource-level extension was in the input");
        }

        [TestMethod]
        public void ExtensionsInsideBundleEntries_WithAndWithoutFiltering_AndAcrossRepeatedCalls()
        {
            string sys = "http://www.cms.gov/Medicare/Coding/HCPCSReleaseCodeSets";
            string json = J("{'resourceType':'Bundle','entry':["
                + "{'resource':{'resourceType':'Patient','id':'pa','birthDate':'1980-02-03','_birthDate':{'extension':[{'url':'http://x','valueString':'1'}]}}},"
                + "{'resource':{'resourceType':'Condition','id':'c1','code':{'coding':[{'system':'" + sys + "','code':'G9473'}]},'onsetDateTime':'2020-01-01','_onsetDateTime':{'extension':[{'url':'http://y','valueString':'2'}]},'subject':{'reference':'Patient/pa'}}},"
                + "{'resource':{'resourceType':'Condition','id':'c2','code':{'coding':[{'system':'" + sys + "','code':'NOPE'}]},'recordedDate':'2021-01-01','_recordedDate':{'extension':[{'url':'http://z','valueString':'3'}]}}}"
                + "]}");

            string codes = System.IO.Path.GetFullPath(System.IO.Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "TestData", "MY25_AllCodes.txt"));
            using var d = new NativeFHIRDeserializer(valueSetDictionaryFolder: codes);

            for (int round = 0; round < 3; round++) // the native memory is reused between calls
            {
                var all = (Bundle)d.DeserializeString(json, filterOutBadCodes: false)!;
                Assert.AreEqual(3, all.Entry.Count);
                Assert.AreEqual("http://x", ((Patient)all.Entry[0].Resource).BirthDateElement.Extension.Single().Url);
                Assert.AreEqual("http://y", ((Condition)all.Entry[1].Resource).Onset is FhirDateTime on ? on.Extension.Single().Url : "no onset");
                Assert.AreEqual("http://z", ((Condition)all.Entry[2].Resource).RecordedDateElement.Extension.Single().Url);

                var filtered = (Bundle)d.DeserializeString(json, filterOutBadCodes: true)!;
                CollectionAssert.AreEqual(new[] { "pa", "c1" }, filtered.Entry.Select(e => e.Resource.Id).ToArray());
                Assert.AreEqual("http://y", ((Condition)filtered.Entry[1].Resource).Onset is FhirDateTime on2 ? on2.Extension.Single().Url : "no onset");
            }
        }
    }
}
