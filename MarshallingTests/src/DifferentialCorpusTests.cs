using FHIR_Marshalling;
using Hl7.Fhir.Serialization;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace MarshallingTests
{
    /// <summary>
    /// Deserializes a corpus of awkward-but-valid FHIR JSON and writes what comes out as JSON, so two builds of
    /// the native DLL can be compared byte for byte:
    ///
    ///   1. set FHIR_CORPUS_DUMP=C:\some\a.txt, run this test with DLL A in place
    ///   2. set FHIR_CORPUS_DUMP=C:\some\b.txt, run it again with DLL B in place
    ///   3. diff a.txt b.txt   (they must be identical)
    ///
    /// Without the environment variable the test only checks that everything deserializes.
    /// </summary>
    [TestClass]
    public class DifferentialCorpusTests
    {
        private const string Sys = "http://www.cms.gov/Medicare/Coding/HCPCSReleaseCodeSets";

        private static string CodesFile([System.Runtime.CompilerServices.CallerFilePath] string thisFile = "")
            => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", "TestData", "MY25_AllCodes.txt"));

        // Written with ' instead of " so it can be a plain string (swapped back below)
        private static string J(string s) => s.Replace('\'', '"');

        private static IEnumerable<(string Name, string Json)> Corpus()
        {
            // --- strings: escapes, unicode, lengths around the 16 / 64 byte boundaries
            yield return ("escapes", J("{'resourceType':'Patient','id':'p1','name':[{'family':'OBrien \\\"Q\\\" \\\\ back','given':['A\\nB','tab\\there','\\u00e9\\u00e8','\\ud83d\\ude00 emoji']}]}"));
            yield return ("utf8", J("{'resourceType':'Patient','id':'p2','name':[{'family':'Müller-Łukasiewicz','given':['José','日本語','Ωmega']}]}"));
            yield return ("lengths", J("{'resourceType':'Patient','id':'p3','name':[{'family':'" + new string('a', 15) + "','given':['" + new string('b', 16) + "','" + new string('c', 17) + "','" + new string('d', 63) + "','" + new string('e', 64) + "','" + new string('f', 65) + "','" + new string('g', 1000) + "','']}]}"));
            yield return ("punctuation inside strings", J("{'resourceType':'Patient','id':'p4','name':[{'text':'a,b:c}d]e{f[g \\\"x\\\" h','family':'x:y,z'}]}"));
            yield return ("whitespace around tokens", J("{ 'resourceType' : 'Patient' ,\n 'id'\t:\t'p5' ,\r\n 'active' : true , 'name' : [ { 'family' : 'F' , 'given' : [ 'G' , 'H' ] } ] }"));
            yield return ("last token is a string", J("{'resourceType':'Patient','active':true,'id':'p6'}"));

            // --- primitive extensions
            yield return ("field extension", J("{'resourceType':'Patient','id':'p7','birthDate':'1980-02-03','_birthDate':{'extension':[{'url':'http://hl7.org/fhir/StructureDefinition/patient-birthTime','valueDateTime':'1980-02-03T04:05:06Z'}]},'gender':'female','_gender':{'extension':[{'url':'http://example.org/x','valueString':'a \\\"quoted\\\" value'}]}}"));

            // --- numbers, booleans, decimals
            yield return ("observation numbers", J("{'resourceType':'Observation','id':'o1','status':'final','code':{'coding':[{'system':'" + Sys + "','code':'G9473'}]},'valueQuantity':{'value':1.50,'unit':'mg','system':'http://unitsofmeasure.org','code':'mg'},'component':[{'code':{'text':'a'},'valueInteger':7},{'code':{'text':'b'},'valueBoolean':false},{'code':{'text':'c'},'valueQuantity':{'value':-0.000123,'unit':'x'}}]}"));
            yield return ("integers", J("{'resourceType':'Bundle','id':'b1','type':'collection','total':42,'entry':[]}"));

            // --- arrays: empty, nested, long (forces the array buffer to grow), arrays inside arrays of objects
            yield return ("empty arrays", J("{'resourceType':'Patient','id':'p8','name':[],'telecom':[],'identifier':[]}"));
            yield return ("nested arrays", J("{'resourceType':'Patient','id':'p9','name':[{'given':['a','b','c'],'prefix':['Dr'],'suffix':[]},{'given':['d']},{'family':'only'}],'address':[{'line':['1 Main','Apt 2','Floor 3'],'city':'X'},{'line':['9 Elm']}],'telecom':[{'system':'phone','value':'555'},{'system':'email','value':'a@b.c'}]}"));
            var many = string.Join(",", Enumerable.Range(0, 300).Select(i => $"'item {i}'"));
            yield return ("long string array", J("{'resourceType':'Patient','id':'p10','name':[{'given':[" + many + "]}]}"));
            var identifiers = string.Join(",", Enumerable.Range(0, 200).Select(i => $"{{'system':'http://s/{i}','value':'v{i}','use':'official'}}"));
            yield return ("long object array", J("{'resourceType':'Patient','id':'p11','identifier':[" + identifiers + "]}"));

            // --- dates
            yield return ("dates", J("{'resourceType':'Condition','id':'c1','recordedDate':'2024-03-05T10:20:30.123+05:00','onsetDateTime':'2020','abatementDateTime':'2021-07','code':{'coding':[{'system':'" + Sys + "','code':'G9473'}]},'subject':{'reference':'Patient/p'}}"));

            // --- unknown keys are ignored (and logged)
            yield return ("unknown keys", J("{'resourceType':'Patient','id':'p12','notAFhirField':{'a':[1,2,3]},'name':[{'family':'F','bogus':'x'}]}"));

            // --- a bundle mixing the above shapes, with and without filtering
            yield return ("bundle with references", J("{'resourceType':'Bundle','type':'collection','entry':["
                + "{'fullUrl':'urn:uuid:1','resource':{'resourceType':'Patient','id':'patient-0','name':[{'family':'F','given':['G']}]}},"
                + "{'fullUrl':'urn:uuid:2','resource':{'resourceType':'Encounter','id':'enc-1','status':'finished','class':{'system':'" + Sys + "','code':'G9473'},'subject':{'reference':'Patient/patient-0'}}},"
                + "{'resource':{'resourceType':'Condition','id':'cond-1','code':{'coding':[{'system':'" + Sys + "','code':'G9473'}]},'subject':{'reference':'Patient/patient-0'},'encounter':{'reference':'Encounter/enc-1'}}},"
                + "{'resource':{'resourceType':'Condition','id':'cond-2','code':{'coding':[{'system':'" + Sys + "','code':'NOPE'}]},'subject':{'reference':'Patient/patient-0'}}},"
                + "{'resource':{'resourceType':'Location','id':'loc-1','name':'room'}},"
                + "{'resource':{'resourceType':'Task','id':'task-1','status':'completed','intent':'order','focus':{'reference':'Condition/cond-1'}}},"
                + "{'resource':{'resourceType':'Organization','id':'org-1','name':'unreferenced'}},"
                + "{'resource':{'resourceType':'Practitioner','id':'prac-1'}},"
                + "{'resource':{'resourceType':'Observation','id':'obs-1','status':'final','code':{'coding':[{'system':'" + Sys + "','code':'XYZ'}],'text':'no valid code'},'subject':{'reference':'Patient/patient-0'},'encounter':{'reference':'Encounter/enc-1'},'valueString':'v'}}"
                + "]}"));
        }

        private static readonly System.Text.Json.JsonSerializerOptions FhirJsonOptions =
            new System.Text.Json.JsonSerializerOptions().ForFhir(Hl7.Fhir.Model.ModelInfo.ModelInspector);

        private static string Dump(Hl7.Fhir.Model.Resource? resource)
        {
            if (resource == null) return "<null>";
            // NOTE: Firely 6 serializes through System.Text.Json
            return System.Text.Json.JsonSerializer.Serialize(resource, FhirJsonOptions);
        }

        [TestMethod]
        public void Corpus_DeserializesAndDumps()
        {
            using var d = new NativeFHIRDeserializer(valueSetDictionaryFolder: CodesFile());
            var output = new StringBuilder();

            foreach (var (name, json) in Corpus())
            {
                foreach (bool filter in new[] { false, true })
                {
                    string text;
                    try
                    {
                        text = Dump(d.DeserializeString(json, filterOutBadCodes: filter));
                    }
                    catch (Exception ex)
                    {
                        text = "EXCEPTION " + ex.GetType().Name + ": " + ex.Message;
                    }
                    output.Append("### ").Append(name).Append(filter ? " [filter]" : " [no filter]").Append('\n').Append(text).Append('\n');
                }
            }

            string? path = Environment.GetEnvironmentVariable("FHIR_CORPUS_DUMP");
            if (!string.IsNullOrEmpty(path))
            {
                File.WriteAllText(path, output.ToString());
                Console.WriteLine("wrote " + path + " (" + output.Length + " chars)");
            }

            // Cases named "known issue: ..." are bugs that exist in every build of the DLL (they are in the C#
            // marshalling), they stay in the corpus so the builds can be compared but do not fail the test.
            var unexpected = output.ToString().Split("### ").Where(s => s.Contains("EXCEPTION") && !s.StartsWith("known issue")).ToList();
            Assert.AreEqual(0, unexpected.Count, "something in the corpus failed to deserialize:\n" + string.Join("\n", unexpected));
        }

        [TestMethod]
        public void Corpus_FieldsComeOutRight()
        {
            // a few spot checks that do not need a second DLL to compare against
            using var d = new NativeFHIRDeserializer();
            var patient = (Hl7.Fhir.Model.Patient)d.DeserializeString(Corpus().First(c => c.Name == "escapes").Json)!;
            var name = patient.Name[0];
            Assert.AreEqual("OBrien \"Q\" \\ back", name.Family);
            CollectionAssert.AreEqual(new[] { "A\nB", "tab\there", "\u00e9\u00e8", "\U0001F600 emoji" }, name.Given.ToArray());

            var utf8 = (Hl7.Fhir.Model.Patient)d.DeserializeString(Corpus().First(c => c.Name == "utf8").Json)!;
            CollectionAssert.AreEqual(new[] { "José", "日本語", "Ωmega" }, utf8.Name[0].Given.ToArray());

            var lengths = (Hl7.Fhir.Model.Patient)d.DeserializeString(Corpus().First(c => c.Name == "lengths").Json)!;
            Assert.AreEqual(new string('a', 15), lengths.Name[0].Family);
            Assert.AreEqual(7, lengths.Name[0].Given.Count());
            Assert.AreEqual(new string('g', 1000), lengths.Name[0].Given.ElementAt(5));

            var many = (Hl7.Fhir.Model.Patient)d.DeserializeString(Corpus().First(c => c.Name == "long string array").Json)!;
            Assert.AreEqual(300, many.Name[0].Given.Count());
            Assert.AreEqual("item 299", many.Name[0].Given.Last());

        }

    }
}
