using FHIR_Marshalling;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime;
using System.Runtime.CompilerServices;
using System.Text;

namespace MarshallingTests
{
    /// <summary>
    /// What a FieldProjection saves, on the generated bundles. Not a pass/fail test: it prints a table and writes
    /// TestData/Generated/projection-comparison*.md. Only runs when FHIR_PROJECTION_TIMING=1 (it takes a few minutes).
    ///
    ///   FHIR_PROJECTION_TIMING=1                  run it
    ///   FHIR_PROJECTION_RUNS=5                    timed runs per cell (the median is reported; whales use fewer)
    ///   FHIR_PROJECTION_ONLY=whale                only files whose name contains this
    ///   FHIR_PROJECTION_TAG=servergc              suffix of the markdown file (set DOTNET_gcServer=1 yourself for that)
    ///
    /// Each file is read with the same deserializer three ways: whole (no projection), with the projection built from the measure
    /// bundles in TestData/DataRequirements, and with the same plus entries of unlisted resource types dropped.
    /// </summary>
    [TestClass]
    [DoNotParallelize]
    public class ProjectionTimingTests
    {
        private static string TestData([CallerFilePath] string thisFile = "")
            => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", "TestData"));

        private sealed record Cell(double Ms, double AllocMb, int Entries);

        private static Cell Measure(NativeFHIRDeserializer d, string file, bool filter, int runs)
        {
            d.DeserializeFile(file, filter); // warm up: JIT, arenas, caches
            var times = new List<double>();
            long alloc = 0; int entries = 0;
            for (int i = 0; i < runs; i++)
            {
                GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                long before = GC.GetAllocatedBytesForCurrentThread();
                var sw = Stopwatch.StartNew();
                var r = (Hl7.Fhir.Model.Bundle)d.DeserializeFile(file, filter)!;
                sw.Stop();
                alloc = GC.GetAllocatedBytesForCurrentThread() - before;
                entries = r.Entry.Count;
                times.Add(sw.Elapsed.TotalMilliseconds);
            }
            times.Sort();
            return new Cell(times[times.Count / 2], alloc / 1048576.0, entries);
        }

        [TestMethod]
        public void ProjectionSavings_OnGeneratedBundles()
        {
            if (Environment.GetEnvironmentVariable("FHIR_PROJECTION_TIMING") != "1")
                Assert.Inconclusive("set FHIR_PROJECTION_TIMING=1 to run the timings");

            string generated = Path.Combine(TestData(), "Generated");
            string only = Environment.GetEnvironmentVariable("FHIR_PROJECTION_ONLY") ?? "";
            int runs = int.TryParse(Environment.GetEnvironmentVariable("FHIR_PROJECTION_RUNS"), out int r) ? r : 5;
            string tag = Environment.GetEnvironmentVariable("FHIR_PROJECTION_TAG") ?? "";
            string codes = Path.Combine(TestData(), "MY25_AllCodes.txt");

            var files = Directory.GetFiles(generated, "*.json").Where(f => !Path.GetFileName(f).StartsWith("manifest")
                && Path.GetFileName(f).Contains(only)).OrderBy(f => new FileInfo(f).Length).ToArray();

            using var projection = FieldProjection.FromDataRequirementFiles(Directory.GetFiles(Path.Combine(TestData(), "DataRequirements"), "*.json"));
            using var dropping = FieldProjection.FromDataRequirementFiles(Directory.GetFiles(Path.Combine(TestData(), "DataRequirements"), "*.json"), dropUnlistedResourceTypes: true);
            using var d = new NativeFHIRDeserializer(valueSetDictionaryFolder: codes, marshalParallelism: 1) { ParseThreads = 0 };
            using var dAll = new NativeFHIRDeserializer(valueSetDictionaryFolder: codes, marshalParallelism: 8) { ParseThreads = 8 };

            var sb = new StringBuilder();
            sb.AppendLine("# Field projection: what it saves");
            sb.AppendLine();
            sb.AppendLine($"GC: {(GCSettings.IsServerGC ? "server" : "workstation")}{(GCSettings.LatencyMode == GCLatencyMode.Interactive ? ", concurrent" : "")}. Median of {runs} runs after a warm-up (fewer for the big bundles), whole `DeserializeFile` call, one thread. " +
                         $"Projection built from the {Directory.GetFiles(Path.Combine(TestData(), "DataRequirements"), "*.json").Length} measure bundles in TestData/DataRequirements ({projection.Elements.Count} resource types, subject/patient/id/meta always kept).");
            sb.AppendLine();
            sb.AppendLine("| Bundle | MB | Filter | Whole ms | Projected ms | Speedup | + drop unlisted ms | Projected + 8 native threads ms | Projected + 8 native + 8 marshal threads ms | Alloc whole MB | Alloc projected MB | Entries whole / projected / dropped |");
            sb.AppendLine("|---|---:|---|---:|---:|---:|---:|---:|---:|---:|---:|---|");

            foreach (string file in files)
            {
                double mb = new FileInfo(file).Length / 1048576.0;
                int n = mb > 20 ? Math.Min(runs, 3) : runs;
                foreach (bool filter in new[] { false, true })
                {
                    d.Projection = null;
                    var whole = Measure(d, file, filter, n);
                    d.Projection = projection;
                    var proj = Measure(d, file, filter, n);
                    d.Projection = dropping;
                    var drop = Measure(d, file, filter, n);
                    d.Projection = projection; d.ParseThreads = 8;
                    var par = Measure(d, file, filter, n);
                    d.ParseThreads = 0;
                    d.Projection = null;
                    dAll.Projection = projection;
                    var all = Measure(dAll, file, filter, n);
                    dAll.Projection = null;

                    string line = $"| {Path.GetFileName(file)} | {mb:0.0} | {(filter ? "on" : "off")} | {whole.Ms:0.0} | {proj.Ms:0.0} | {whole.Ms / proj.Ms:0.00}x | {drop.Ms:0.0} | {par.Ms:0.0} ({proj.Ms / par.Ms:0.00}x) | {all.Ms:0.0} ({proj.Ms / all.Ms:0.00}x) | {whole.AllocMb:0} | {proj.AllocMb:0} | {whole.Entries} / {proj.Entries} / {drop.Entries} |";
                    sb.AppendLine(line);
                    Console.WriteLine(line);
                }
            }

            string output = Path.Combine(generated, "projection-comparison" + (tag.Length > 0 ? "-" + tag : "") + ".md");
            File.WriteAllText(output, sb.ToString());
            Console.WriteLine("wrote " + output);
        }

        /// <summary>
        /// The native step on its own (parse, filter, projection; no Firely objects), where a projection that skips unlisted members while parsing shows.
        /// Writes TestData/Generated/projection-native-only.md.
        /// </summary>
        [TestMethod]
        public unsafe void NativeStepOnly()
        {
            if (Environment.GetEnvironmentVariable("FHIR_PROJECTION_TIMING") != "1")
                Assert.Inconclusive("set FHIR_PROJECTION_TIMING=1 to run the timings");

            string generated = Path.Combine(TestData(), "Generated");
            string only = Environment.GetEnvironmentVariable("FHIR_PROJECTION_ONLY") ?? "";
            int runs = int.TryParse(Environment.GetEnvironmentVariable("FHIR_PROJECTION_RUNS"), out int r) ? r : 7;
            string codes = Path.Combine(TestData(), "MY25_AllCodes.txt");
            string[] reqs = Directory.GetFiles(Path.Combine(TestData(), "DataRequirements"), "*.json");

            using var projection = FieldProjection.FromDataRequirementFiles(reqs);
            using var d = new NativeFHIRDeserializer(valueSetDictionaryFolder: codes); // loads the value set
            var vs = typeof(NativeFHIRDeserializer).GetField("vsdHandle", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            ulong vsHandle = ((VSD_Handle)vs.GetValue(d)!).u64;

            var sb = new StringBuilder();
            sb.AppendLine("# Native step only (parse + filter + projection, no Firely objects)");
            sb.AppendLine();
            sb.AppendLine($"Median of {runs} runs after a warm-up, one thread.");
            sb.AppendLine();
            sb.AppendLine("| Bundle | MB | Filter | Whole ms | Projected ms | Speedup | MB/s whole | MB/s projected | Proj. 2 threads ms | 4 threads ms | 8 threads ms | 8 threads vs projected |");
            sb.AppendLine("|---|---:|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|");

            foreach (string file in Directory.GetFiles(generated, "*.json").Where(f => !Path.GetFileName(f).StartsWith("manifest") && Path.GetFileName(f).Contains(only)).OrderBy(f => new FileInfo(f).Length))
            {
                double mb = new FileInfo(file).Length / 1048576.0;
                foreach (bool filter in new[] { false, true })
                {
                    double whole = Native(file, filter, 0, vsHandle, runs);
                    double proj = Native(file, filter, projection.Handle, vsHandle, runs);
                    double t2 = Native(file, filter, projection.Handle, vsHandle, runs, 2);
                    double t4 = Native(file, filter, projection.Handle, vsHandle, runs, 4);
                    double t8 = Native(file, filter, projection.Handle, vsHandle, runs, 8);
                    string line = $"| {Path.GetFileName(file)} | {mb:0.0} | {(filter ? "on" : "off")} | {whole:0.0} | {proj:0.0} | {whole / proj:0.00}x | {mb / (whole / 1000):0} | {mb / (proj / 1000):0} | {t2:0.0} | {t4:0.0} | {t8:0.0} | {proj / t8:0.00}x |";
                    sb.AppendLine(line);
                    Console.WriteLine(line);
                }
            }
            File.WriteAllText(Path.Combine(generated, "projection-native-only.md"), sb.ToString());
        }

        private static unsafe double Native(string file, bool filter, ulong projectionHandle, ulong vsHandle, int runs, int threads = 0)
        {
            ND_Handle context = NativeDeserializerMethods.CreateContext();
            try
            {
                var times = new List<double>();
                for (int i = 0; i <= runs; i++)
                {
                    var opts = new ND_DeserializeOptions { valueset_handle = vsHandle };
                    if (filter) opts.flags |= ND_DeserializeFlags.FilterCodesByResource;
                    if (projectionHandle != 0) { opts.projection_handle = projectionHandle; opts.flags |= ND_DeserializeFlags.ApplyProjection; }
                    if (threads > 0) { opts.threads = threads; opts.flags |= ND_DeserializeFlags.ParallelEntries; }
                    var sw = Stopwatch.StartNew();
                    var result = NativeDeserializerMethods.DeserializeFile(context, file, ref opts);
                    sw.Stop();
                    if (result.resource == IntPtr.Zero) throw new Exception("no result for " + file);
                    if (i > 0) times.Add(sw.Elapsed.TotalMilliseconds); // the first is the warm-up
                }
                times.Sort();
                return times[times.Count / 2];
            }
            finally { NativeDeserializerMethods.FreeContext(context); }
        }
    }
}
