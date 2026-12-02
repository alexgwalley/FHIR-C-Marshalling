
using System;
using System.Collections.Concurrent;
using System.Reflection;

namespace FHIR_Marshalling
{
    /// <summary>
    /// Extensions on a primitive that is a choice type ("onsetDateTime": "2020-01-01", "_onsetDateTime": {...}).
    /// The generated marshalling handles plain fields ("birthDate" -> BirthDateElement) with a switch; the name of a
    /// choice field is the property name plus the type ("onset" + "DateTime"), so those end up here.
    /// What a name resolves to is worked out once and cached.
    /// </summary>
    public static class FieldExtensionHelper
    {
        private sealed class Target
        {
            public PropertyInfo Property = null!;
            public Type ElementType = null!;
        }

        private static readonly ConcurrentDictionary<(Type, string), Target?> Cache = new ConcurrentDictionary<(Type, string), Target?>();

        public static void AddToChoiceField(Hl7.Fhir.Model.Base instance, string fieldName, Hl7.Fhir.Model.Extension extension)
        {
            var target = Cache.GetOrAdd((instance.GetType(), fieldName), key => Resolve(key.Item1, key.Item2));
            if (target == null) return; // not a field we know: nothing to attach it to

            var current = target.Property.GetValue(instance);
            if (current == null)
            {
                // an extension without a value ("_onsetDateTime" alone): there is an element, it just has no value
                current = Activator.CreateInstance(target.ElementType);
                target.Property.SetValue(instance, current);
            }

            if (current is Hl7.Fhir.Model.IExtendable extendable && target.ElementType.IsInstanceOfType(current))
            {
                extendable.Extension.Add(extension);
            }
            // else: the value is of another type than the extension names (malformed input), leave it be
        }

        private static Target? Resolve(Type type, string fieldName)
        {
            foreach (var property in type.GetProperties(BindingFlags.Instance | BindingFlags.Public))
            {
                if (!typeof(Hl7.Fhir.Model.DataType).IsAssignableFrom(property.PropertyType) || !property.CanWrite) continue;
                if (property.GetIndexParameters().Length > 0) continue;

                string stem = char.ToLowerInvariant(property.Name[0]) + property.Name.Substring(1);
                if (fieldName.Length <= stem.Length || !fieldName.StartsWith(stem, StringComparison.Ordinal)) continue;

                // "DateTime" -> the FHIR type "dateTime" (data types are lower camel case, complex types are not)
                string fhirTypeName = fieldName.Substring(stem.Length);
                Type? elementType = Hl7.Fhir.Model.ModelInfo.GetTypeForFhirType(char.ToLowerInvariant(fhirTypeName[0]) + fhirTypeName.Substring(1))
                                    ?? Hl7.Fhir.Model.ModelInfo.GetTypeForFhirType(fhirTypeName);
                if (elementType == null || !typeof(Hl7.Fhir.Model.Element).IsAssignableFrom(elementType) || !property.PropertyType.IsAssignableFrom(elementType)) continue;
                if (elementType.GetConstructor(Type.EmptyTypes) == null) continue;

                return new Target { Property = property, ElementType = elementType };
            }
            return null;
        }
    }
}
