using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace FHIR_Marshalling
{
    /// <summary>
    /// Turning a big bundle's native resources into Firely objects is, by now, most of the time of a deserialization.
    /// The entries of a bundle do not depend on each other, so they can be turned into Firely objects on several
    /// threads. Only used when asked for (marshalParallelism > 1): a caller that already deserializes many files in
    /// parallel gains nothing from it.
    /// </summary>
    internal static unsafe class ParallelBundleMarshalling
    {
        // bundles smaller than this are not worth the thread hand-off
        public const int MinEntries = 128;

        private static readonly int EntryCountOffset = OffsetOf(typeof(FHIR_Marshalling.Bundle), nameof(FHIR_Marshalling.Bundle._entry_count));
        private static readonly int EntryArrayOffset = OffsetOf(typeof(FHIR_Marshalling.Bundle), nameof(FHIR_Marshalling.Bundle._entry));

        private static int OffsetOf(Type type, string field)
            => (int)Marshal.OffsetOf(type, field);

        public static Hl7.Fhir.Model.Resource? MarshalResult(Resource* resource, int parallelism, long inputBytes = 0)
        {
            // NOTE: the native types are declared as classes but only ever used through raw pointers (never with ->), like the generated code does
            if (resource != null && *(ResourceType*)resource == ResourceType.Bundle)
            {
                var native = (FHIR_Marshalling.Bundle*)resource;
                long entries = (long)*(UIntPtr*)((byte*)native + EntryCountOffset);

                // a big bundle builds a graph of objects that is expensive for the GC to have to move around: see GcLatencyScope
                bool big = NativeFHIRDeserializer.TuneGarbageCollectionForLargeResults && (entries >= GcScopeMinEntries || inputBytes >= GcScopeMinInputBytes);
                using (big ? GcLatencyScope.Enter(inputBytes) : default)
                {
                    if (parallelism > 1 && entries >= MinEntries)
                    {
                        return MarshalBundle(native, parallelism);
                    }
                    return GeneratedMarshalling.Marshal_Resource(resource);
                }
            }

            return GeneratedMarshalling.Marshal_Resource(resource);
        }

        // below this many entries a bundle is quick enough that the GC mode does not matter
        public const int GcScopeMinEntries = 256;

        // ... or a bundle with few but huge resources (hundreds of codings each) can be just as heavy
        public const long GcScopeMinInputBytes = 2L << 20;

        private static Hl7.Fhir.Model.Bundle? MarshalBundle(FHIR_Marshalling.Bundle* native, int parallelism)
        {
            UIntPtr* countField = (UIntPtr*)((byte*)native + EntryCountOffset);
            UIntPtr count = *countField;
            var nativeEntries = *(FHIR_Marshalling.Bundle_Entry***)((byte*)native + EntryArrayOffset);

            // everything except the entries, which are done below. The count is put back right after.
            Hl7.Fhir.Model.Bundle? bundle;
            *countField = UIntPtr.Zero;
            try
            {
                bundle = GeneratedMarshalling.Marshal_Bundle(native);
            }
            finally
            {
                *countField = count;
            }
            if (bundle == null) return null;

            var entries = new Hl7.Fhir.Model.Bundle.EntryComponent?[(int)count];
            try
            {
                Parallel.For(0, entries.Length, new ParallelOptions { MaxDegreeOfParallelism = parallelism }, i =>
                {
                    entries[i] = GeneratedMarshalling.Marshal_Bundle_Entry(nativeEntries[i]);
                });
            }
            catch (AggregateException ex) when (ex.InnerExceptions.Count > 0)
            {
                ExceptionDispatchInfo.Capture(ex.InnerExceptions[0]).Throw();
            }

            var list = new List<Hl7.Fhir.Model.Bundle.EntryComponent>(entries.Length);
            foreach (var entry in entries) list.Add(entry!);
            bundle.Entry = list;
            return bundle;
        }
    }
}
