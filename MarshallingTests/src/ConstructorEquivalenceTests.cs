using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace MarshallingTests
{
    /// <summary>
    /// The generated marshalling used to create every Firely object with GetUninitializedObject, which is about 4x slower than
    /// `new T()`. That is only safe if no constructor sets any field to something other than its default, which this keeps true.
    /// This checks it for every type the generated code creates.
    /// </summary>
    [TestClass]
    public class ConstructorEquivalenceTests
    {
        private static string GeneratedFile([CallerFilePath] string thisFile = "")
            => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", "..", "FHIR-Marshalling", "generated", "GeneratedMarshalling.cs"));

        private static Type? Resolve(string fullName)
        {
            var assemblies = new[]
            {
                typeof(Hl7.Fhir.Model.Patient).Assembly,
                typeof(Hl7.Fhir.Model.Base).Assembly,
                typeof(Hl7.Fhir.Model.Bundle).Assembly,
                typeof(Hl7.Fhir.Model.Resource).Assembly,
                typeof(Hl7.Fhir.Model.ValueSet).Assembly,
                typeof(Hl7.Fhir.Model.CodeSystem).Assembly,
                typeof(Hl7.Fhir.Model.CapabilityStatement).Assembly,
                typeof(Hl7.Fhir.Model.StructureDefinition).Assembly,
            }.Distinct().ToArray();

            // nested types are written with '.', the runtime wants '+'
            string name = fullName;
            while (true)
            {
                foreach (var asm in assemblies)
                {
                    var t = asm.GetType(name);
                    if (t != null) return t;
                }
                int dot = name.LastIndexOf('.');
                if (dot < 0) return null;
                name = name.Substring(0, dot) + "+" + name.Substring(dot + 1);
            }
        }

        private static IEnumerable<FieldInfo> AllInstanceFields(Type type)
        {
            for (var t = type; t != null && t != typeof(object); t = t.BaseType)
                foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    yield return f;
        }

        [TestMethod]
        public void NewT_LeavesEveryFieldAtItsDefault_ForAllGeneratedTypes()
        {
            var names = Regex.Matches(File.ReadAllText(GeneratedFile()), @"var fhirInstance = new ([\w\.<>]+)\(\);")
                .Select(m => m.Groups[1].Value).Distinct().ToList();
            Assert.IsTrue(names.Count > 300, "expected to find the types the generated code creates, found " + names.Count);

            var problems = new List<string>();
            int checkedTypes = 0;
            foreach (var name in names)
            {
                var type = Resolve(name);
                if (type == null) { problems.Add(name + ": type not found"); continue; }
                if (type.GetConstructor(Type.EmptyTypes) == null) { problems.Add(name + ": no public parameterless constructor"); continue; }

                object made = Activator.CreateInstance(type)!;
                object raw = RuntimeHelpers.GetUninitializedObject(type);
                checkedTypes++;
                foreach (var field in AllInstanceFields(type))
                {
                    object? a = field.GetValue(made), b = field.GetValue(raw);
                    if (!Equals(a, b))
                        problems.Add($"{name}.{field.Name}: constructor gives '{a}', uninitialized gives '{b}'");
                }
            }

            Console.WriteLine($"checked {checkedTypes} of {names.Count} types, {problems.Count} difference(s)");
            Assert.AreEqual(0, problems.Count, "new T() is not equivalent for:\n" + string.Join("\n", problems.Take(40)));
        }
    }
}
