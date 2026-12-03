using System;
using System.Runtime;

namespace FHIR_Marshalling
{
    /// <summary>
    /// Turning a big bundle into Firely objects builds a huge graph that stays alive until the call returns (1.4 million
    /// objects for 10,000 resources with a dozen codings each). With the default settings every young-generation collection
    /// in the middle of that has to mark, copy and promote all of it: on such bundles the GC costs about as much as the
    /// marshalling itself.
    ///
    /// While a big result is marshalled this
    ///   1. tries to run it inside a no-GC region sized from the input (marshalling allocates about 4.2 times the size of the
    ///      JSON), so no collection happens at all while the graph is built, and otherwise
    ///   2. switches the process from "interactive" (concurrent) to "batch" (non-concurrent) GC,
    /// and puts things back afterwards.
    ///
    /// With server GC it does nothing (that mode already copes: batches of bundles on many threads are about 8 times faster with it).
    ///
    /// It is reference counted so several threads can marshal at once without leaving the process in the wrong mode. It never
    /// overrides a choice of the application: another latency mode (low latency, no-GC region of its own) or non-concurrent GC
    /// from the start is left alone, and if a region cannot be started (not enough memory, a region already active, size not
    /// allowed) the call just runs as it would have. If the estimate turns out too small the region simply ends early and
    /// collections resume.
    /// </summary>
    internal static class GcLatencyScope
    {
        // marshalling allocates about 4.2x the JSON size (measured on bundles from 0.2MB to 50MB); leave some room
        public const double AllocationPerInputByte = 4.6;

        // regions smaller than this are not worth it, bigger than this commit too much memory up front
        public const long MinRegionBytes = 8L << 20;
        public const long MaxRegionBytes = 240L << 20;

        private static readonly object Sync = new object();
        private static int _active;
        private static bool _changedLatency;
        private static bool _startedRegion;

        public readonly struct Releaser : IDisposable
        {
            private readonly bool _entered;
            internal Releaser(bool entered) { _entered = entered; }
            public void Dispose() { if (_entered) Exit(); } // default(Releaser) did not enter, so it must not exit
        }

        /// <param name="inputBytes">size of the JSON that is being marshalled, to size the no-GC region (0 if unknown)</param>
        public static Releaser Enter(long inputBytes)
        {
            lock (Sync)
            {
                if (_active++ == 0)
                {
                    try
                    {
                        // server GC has a heap and a collector thread per core: it already scales, and gains nothing from this
                        if (!GCSettings.IsServerGC && GCSettings.LatencyMode == GCLatencyMode.Interactive)
                        {
                            long estimate = (long)(inputBytes * AllocationPerInputByte);
                            if (estimate >= MinRegionBytes && estimate <= MaxRegionBytes)
                            {
                                try { _startedRegion = GC.TryStartNoGCRegion(estimate); }
                                catch (ArgumentOutOfRangeException) { } // more than a region may hold on this runtime
                                catch (InvalidOperationException) { }   // a region is already active
                            }

                            if (!_startedRegion)
                            {
                                GCSettings.LatencyMode = GCLatencyMode.Batch;
                                _changedLatency = true;
                            }
                        }
                    }
                    catch (InvalidOperationException)
                    {
                        // not ours to change right now
                    }
                }
            }
            return new Releaser(true);
        }

        private static void Exit()
        {
            lock (Sync)
            {
                if (--_active != 0) return;

                if (_startedRegion)
                {
                    _startedRegion = false;
                    try
                    {
                        // the region has already ended by itself if more was allocated than was asked for
                        if (GCSettings.LatencyMode == GCLatencyMode.NoGCRegion) GC.EndNoGCRegion();
                    }
                    catch (InvalidOperationException) { }
                }

                if (_changedLatency)
                {
                    _changedLatency = false;
                    try { GCSettings.LatencyMode = GCLatencyMode.Interactive; }
                    catch (InvalidOperationException) { }
                }
            }
        }
    }
}
