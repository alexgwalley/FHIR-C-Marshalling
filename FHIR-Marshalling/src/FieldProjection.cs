using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace FHIR_Marshalling
{
    /// <summary>
    /// Which elements of each resource type are kept in what the deserializer returns. Everything else is cleared natively
    /// before the result is turned into Firely objects, so it is never allocated: for bundles with many resources that is
    /// most of the cost.
    ///
    /// It is opt-in, like the code filter: without a projection every resource is returned whole. Resource types that are not
    /// in it are returned whole too (unless <c>dropUnlistedResourceTypes</c> is set).
    ///
    /// It is generic: it only says "for Condition keep onset, code and encounter". <see cref="FromDataRequirements"/> builds
    /// that from the <c>Library.dataRequirement</c> entries of a measure, which the CQL compiler fills in from what the logic
    /// actually reads. It is applied after filtering by code, so the filter still sees everything.
    ///
    /// Build it once and share it: it is immutable and can be used by any number of deserializers and threads. Dispose it after
    /// the last deserializer that uses it is done.
    /// </summary>
    public sealed class FieldProjection : IDisposable
    {
        /// <summary>Kept on every listed type unless given otherwise: the references the patient context and filtering go through.</summary>
        public static readonly IReadOnlyList<string> DefaultAlwaysKeep = new[] { "subject", "patient" };

        private ulong _handle;

        /// <summary>The text the projection was built from (one "Type: element element" line per resource type).</summary>
        public string Spec { get; }

        /// <summary>The resource types that have a list of elements, with the elements.</summary>
        public IReadOnlyDictionary<string, IReadOnlyList<string>> Elements { get; }

        /// <summary>Resource types of the requirements that are returned whole, because at least one requirement for them listed no mustSupport elements.</summary>
        public IReadOnlyList<string> KeptWhole { get; }

        internal ulong Handle => _handle;

        private FieldProjection(string spec, IReadOnlyDictionary<string, IReadOnlyList<string>> elements, IReadOnlyList<string> keptWhole)
        {
            Spec = spec;
            Elements = elements;
            KeptWhole = keptWhole;
            NativeDeserializerMethods.Init();
            _handle = NativeDeserializerMethods.Projection_Create(spec);
        }

        /// <summary>
        /// Builds a projection from the text format directly. One line per resource type, "Condition: onset code encounter".
        /// "*: subject patient" lists elements kept on all of them, "@drop_unlisted" leaves out entries of other types.
        /// </summary>
        public static FieldProjection FromSpec(string spec)
        {
            var elements = new Dictionary<string, IReadOnlyList<string>>();
            foreach (string raw in spec.Split('\n'))
            {
                string line = raw.Trim();
                int colon = line.IndexOf(':');
                if (line.Length == 0 || line[0] == '#' || line[0] == '@' || colon <= 0) continue;
                string type = line.Substring(0, colon).Trim();
                if (type == "*") continue;
                elements[type] = line.Substring(colon + 1).Split(new[] { ' ', ',', ';', '\t', '\r' }, StringSplitOptions.RemoveEmptyEntries);
            }
            return new FieldProjection(spec, elements, Array.Empty<string>());
        }

        /// <summary>
        /// Builds a projection from a FHIR Bundle (or a single Library) that holds the Libraries of one or more measures: the
        /// union of the <c>dataRequirement</c> of all of them. Per resource type that is the <c>mustSupport</c> elements plus
        /// the paths of the code and date filters.
        ///
        /// A resource type where any requirement has no mustSupport is left out, so it is returned whole: without it there is
        /// no telling which elements the logic reads. Only the first segment of a path counts ("item.serviced" keeps all of "item").
        /// </summary>
        /// <param name="alwaysKeep">Elements kept on every listed type (default <see cref="DefaultAlwaysKeep"/>). resourceType, id and meta are always kept.</param>
        /// <param name="dropUnlistedResourceTypes">Also leave out the bundle entries of resource types that no requirement mentions. Off by default, they are kept whole.</param>
        public static FieldProjection FromDataRequirements(string json, IEnumerable<string>? alwaysKeep = null, bool dropUnlistedResourceTypes = false)
        {
            using JsonDocument doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true });
            return FromDataRequirements(new[] { doc.RootElement }, alwaysKeep, dropUnlistedResourceTypes);
        }

        /// <summary>The same, from several documents (for example one bundle per measure): the union of all of them.</summary>
        public static FieldProjection FromDataRequirementFiles(IEnumerable<string> paths, IEnumerable<string>? alwaysKeep = null, bool dropUnlistedResourceTypes = false)
        {
            var docs = new List<JsonDocument>();
            try
            {
                foreach (string path in paths)
                {
                    docs.Add(JsonDocument.Parse(System.IO.File.ReadAllBytes(path), new JsonDocumentOptions { AllowTrailingCommas = true }));
                }
                return FromDataRequirements(docs.Select(d => d.RootElement).ToList(), alwaysKeep, dropUnlistedResourceTypes);
            }
            finally
            {
                foreach (var d in docs) d.Dispose();
            }
        }

        private sealed class TypeRequirements
        {
            public bool AnyWithoutMustSupport;
            public readonly List<string> Elements = new List<string>();
            public readonly HashSet<string> Seen = new HashSet<string>(StringComparer.Ordinal);
            public void Add(string? path)
            {
                if (string.IsNullOrWhiteSpace(path)) return;
                if (Seen.Add(path!)) Elements.Add(path!);
            }
        }

        private static FieldProjection FromDataRequirements(IReadOnlyList<JsonElement> roots, IEnumerable<string>? alwaysKeep, bool dropUnlisted)
        {
            var types = new SortedDictionary<string, TypeRequirements>(StringComparer.Ordinal);

            foreach (JsonElement root in roots)
            {
                foreach (JsonElement library in Libraries(root))
                {
                    if (!library.TryGetProperty("dataRequirement", out JsonElement requirements) || requirements.ValueKind != JsonValueKind.Array) continue;
                    foreach (JsonElement requirement in requirements.EnumerateArray())
                    {
                        if (!requirement.TryGetProperty("type", out JsonElement typeElement) || typeElement.ValueKind != JsonValueKind.String) continue;
                        string type = typeElement.GetString()!;
                        if (!types.TryGetValue(type, out TypeRequirements? req)) types[type] = req = new TypeRequirements();

                        bool hasMustSupport = false;
                        if (requirement.TryGetProperty("mustSupport", out JsonElement mustSupport) && mustSupport.ValueKind == JsonValueKind.Array)
                        {
                            foreach (JsonElement path in mustSupport.EnumerateArray())
                            {
                                if (path.ValueKind != JsonValueKind.String) continue;
                                hasMustSupport = true;
                                req.Add(path.GetString());
                            }
                        }
                        if (!hasMustSupport) req.AnyWithoutMustSupport = true;

                        AddFilterPaths(requirement, "codeFilter", req);
                        AddFilterPaths(requirement, "dateFilter", req);
                    }
                }
            }

            var always = (alwaysKeep ?? DefaultAlwaysKeep).ToList();
            var elements = new Dictionary<string, IReadOnlyList<string>>();
            var keptWhole = new List<string>();
            var spec = new StringBuilder();
            if (always.Count > 0) spec.Append("*: ").Append(string.Join(" ", always)).Append('\n');
            foreach (var kv in types)
            {
                if (kv.Value.AnyWithoutMustSupport) { keptWhole.Add(kv.Key); continue; }
                elements[kv.Key] = kv.Value.Elements;
                spec.Append(kv.Key).Append(": ").Append(string.Join(" ", kv.Value.Elements)).Append('\n');
            }
            if (dropUnlisted) spec.Append("@drop_unlisted\n");

            return new FieldProjection(spec.ToString(), elements, keptWhole);
        }

        private static void AddFilterPaths(JsonElement requirement, string name, TypeRequirements req)
        {
            if (!requirement.TryGetProperty(name, out JsonElement filters) || filters.ValueKind != JsonValueKind.Array) return;
            foreach (JsonElement filter in filters.EnumerateArray())
            {
                if (filter.TryGetProperty("path", out JsonElement path) && path.ValueKind == JsonValueKind.String) req.Add(path.GetString());
            }
        }

        private static IEnumerable<JsonElement> Libraries(JsonElement root)
        {
            if (root.ValueKind != JsonValueKind.Object) yield break;
            string? type = root.TryGetProperty("resourceType", out JsonElement rt) && rt.ValueKind == JsonValueKind.String ? rt.GetString() : null;
            if (type == "Library")
            {
                yield return root;
            }
            else if (type == "Bundle" && root.TryGetProperty("entry", out JsonElement entries) && entries.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement entry in entries.EnumerateArray())
                {
                    if (entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty("resource", out JsonElement resource))
                    {
                        foreach (JsonElement library in Libraries(resource)) yield return library;
                    }
                }
            }
        }

        public void Dispose()
        {
            if (_handle != 0)
            {
                NativeDeserializerMethods.Projection_Free(_handle);
                _handle = 0;
            }
            GC.SuppressFinalize(this);
        }

        ~FieldProjection()
        {
            if (_handle != 0) NativeDeserializerMethods.Projection_Free(_handle);
        }
    }
}
