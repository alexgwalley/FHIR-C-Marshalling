/*
MIT License

Copyright (c) 2024 Alex Walley

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
*/

using Hl7.Fhir.Specification;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace FHIR_Marshalling
{
    internal unsafe static class NativeDeserializerMethods
    {
#if WINDOWS
        [DllImport("runtimes/win-x64/native/deserialization_dll.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        public static extern void Init();

        [DllImport("runtimes/win-x64/native/deserialization_dll.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        public static extern void Cleanup();

        [DllImport("runtimes/win-x64/native/deserialization_dll.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        public static extern VSD_Handle ValueSetDictionary_Load(string folder_name);
        [DllImport("runtimes/win-x64/native/deserialization_dll.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        public static extern VSD_Handle ValueSetDictionary_LoadFromTxtFile(string txt_file_name);

        [DllImport("runtimes/win-x64/native/deserialization_dll.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        public static extern void ValueSetDictionary_Free(VSD_Handle handle);

        [DllImport("runtimes/win-x64/native/deserialization_dll.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        public static extern UInt64 Projection_Create(string spec);

        [DllImport("runtimes/win-x64/native/deserialization_dll.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        public static extern void Projection_Free(UInt64 handle);

        [DllImport("runtimes/win-x64/native/deserialization_dll.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        public static extern ND_Result DeserializeFile(ND_Handle Context, string file_name, ref ND_DeserializeOptions opts);

        [DllImport("runtimes/win-x64/native/deserialization_dll.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        public static extern ND_Result DeserializeString(ND_Handle Context, byte* bytes, Int64 length, ref ND_DeserializeOptions opts);

        [DllImport("runtimes/win-x64/native/deserialization_dll.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        public static extern ND_Handle CreateContext();

        [DllImport("runtimes/win-x64/native/deserialization_dll.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        public static extern void FreeContext(ND_Handle Context);
#endif

#if LINUX
        [DllImport("runtimes/linux-x64/native/libdeserialization_dll.so", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        public static extern void Init();

        [DllImport("runtimes/linux-x64/native/libdeserialization_dll.so", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        public static extern void Cleanup();

        [DllImport("runtimes/linux-x64/native/libdeserialization_dll.so", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        public static extern VSD_Handle ValueSetDictionary_Load(string folder_name);

        [DllImport("runtimes/linux-x64/native/libdeserialization_dll.so", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        public static extern VSD_Handle ValueSetDictionary_LoadFromTxtFile(string txt_file_name);

        [DllImport("runtimes/linux-x64/native/libdeserialization_dll.so", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        public static extern void ValueSetDictionary_Free(VSD_Handle handle);

        [DllImport("runtimes/linux-x64/native/libdeserialization_dll.so", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        public static extern UInt64 Projection_Create(string spec);

        [DllImport("runtimes/linux-x64/native/libdeserialization_dll.so", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        public static extern void Projection_Free(UInt64 handle);

        [DllImport("runtimes/linux-x64/native/libdeserialization_dll.so", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        public static extern ND_Result DeserializeFile(ND_Handle Context, string file_name, ref ND_DeserializeOptions opts);

        [DllImport("runtimes/linux-x64/native/libdeserialization_dll.so", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        public static extern ND_Result DeserializeString(ND_Handle Context, byte* bytes, Int64 length, ref ND_DeserializeOptions opts);

        [DllImport("runtimes/linux-x64/native/libdeserialization_dll.so", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        public static extern ND_Handle CreateContext();

        [DllImport("runtimes/linux-x64/native/libdeserialization_dll.so", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        public static extern void FreeContext(ND_Handle Context);
#endif
    }

    public class NativeFHIRDeserializer : IDisposable
    {
        // NOTE(agw): can pass in either a folder or .txt file path for codes
        /// <param name="projection">Which elements of each resource type to keep in the result (see <see cref="FieldProjection"/>). Null, the default, returns every resource whole. Not owned: dispose it yourself, after this deserializer.</param>
        /// <param name="marshalParallelism">How many threads to use to turn the entries of a big bundle into Firely objects. 0 (the default) uses as many as the machine has, up to 8. 1 does it all on the calling thread, which is best when you already deserialize many files in parallel yourself. Small bundles are always done on the calling thread.</param>
        public NativeFHIRDeserializer(int num_Contexts = 0, string valueSetDictionaryFolder = "", bool throwOnErrors = false, int marshalParallelism = 0, FieldProjection? projection = null)
        {
            NativeDeserializerMethods.Init();
            _Contexts = new ConcurrentStack<ND_Handle>();
            _ThrowOnErrors = throwOnErrors;
            _MarshalParallelism = marshalParallelism <= 0 ? Math.Min(8, Environment.ProcessorCount) : marshalParallelism;
            Projection = projection;

            if (valueSetDictionaryFolder.Length > 0)
            {

                if (valueSetDictionaryFolder.EndsWith(".txt"))
                {
                    if (!System.IO.File.Exists(valueSetDictionaryFolder))
                    {
                        throw new Exception("File does not exist: " + valueSetDictionaryFolder);
                    }
                    vsdHandle = NativeDeserializerMethods.ValueSetDictionary_LoadFromTxtFile(valueSetDictionaryFolder);
                }
                else
                {
                    if (!System.IO.Directory.Exists(valueSetDictionaryFolder))
                    {
                        throw new Exception("Folder does not exist: " + valueSetDictionaryFolder);
                    }
                    vsdHandle = NativeDeserializerMethods.ValueSetDictionary_Load(valueSetDictionaryFolder);
                }
            }
        }

        private ConcurrentStack<ND_Handle> _Contexts;
        private bool _ThrowOnErrors = false;
        private int _MarshalParallelism = 1;
        private VSD_Handle vsdHandle = new VSD_Handle();

        /// <summary>Which elements of each resource type are kept in results. Null (the default) keeps everything. Can be changed between calls, not during one.</summary>
        public FieldProjection? Projection { get; set; }

        /// <summary>Parse the entries of a bundle, and filter them by code, on this many native threads (each call uses its own). The default, a negative number, uses as many threads as the machine has, up to 8. 0 or 1 does it all on the calling thread, which is best when you already deserialize many files in parallel yourself. Bundles under half a megabyte are always done on the calling thread. Best with server garbage collection (see GcLatencyScope).</summary>
        public int ParseThreads { get; set; } = -1;

        private void ApplyProjection(ref ND_DeserializeOptions opts)
        {
            if (ParseThreads > 1 || ParseThreads < 0)
            {
                opts.threads = ParseThreads < 0 ? 0 : ParseThreads;
                opts.flags |= ND_DeserializeFlags.ParallelEntries;
            }
            ulong handle = Projection?.Handle ?? 0;
            if (handle != 0)
            {
                opts.projection_handle = handle;
                opts.flags |= ND_DeserializeFlags.ApplyProjection;
            }
        }

        private ND_Handle GetContext()
        {
            ND_Handle result = new ND_Handle{};
            if(_Contexts.TryPop(out result) == false)
            {
                result = NativeDeserializerMethods.CreateContext();
            }
            return result;
        }

        private void ReleaseContext(ND_Handle Context)
        {
            _Contexts.Push(Context);
        }

        /// <summary>
        /// While a big result is turned into Firely objects (bundles with 256+ entries or 2MB+ of JSON) garbage collection is
        /// kept out of the way: in a no-GC region sized from the input when possible, otherwise with concurrent GC switched off,
        /// then restored. Several times faster for big bundles, and it never overrides GC settings the application chose.
        /// Set to false to leave the GC alone. See GcLatencyScope.
        /// </summary>
        public static bool TuneGarbageCollectionForLargeResults { get; set; } = true;

        public static readonly byte[] SIMDJSON_PADDING = new byte[64];
        private bool disposedValue;

        private void HandleExceptions(ND_Result deserialization_result)
        {
            // ~ TODO(agw): do stuff with errors
            string error_string = deserialization_result.error_message.ToString();
            if (error_string.Length > 0 && _ThrowOnErrors)
            {
                throw new Exception(error_string);
            }

            StringBuilder error_builder = new StringBuilder();
            unsafe
            {
                for (LogNode* log = deserialization_result.logs.first; log != null; log = log->next)
                {
                    if(log->type == LogType.Error)
                    {
                        error_builder.AppendLine(log->log_message.ToString());
                    }
                }
            }

            string log_error_string = error_builder.ToString();
            if(log_error_string.Length > 0 && _ThrowOnErrors)
            {
                throw new Exception(log_error_string);
            }
        }

        // NOTE(agw): this assumes a buffer with at least 64 bytes of padding at the end (zero'ed)
        public unsafe Hl7.Fhir.Model.Resource? DeserializeBytes(Span<byte> bytes, bool filterOutBadCodes = false)
        {
            Hl7.Fhir.Model.Resource result = null;

            // ~ Get ND Context (memory arenas, re-use simdjson parser, etc.)
            ND_Handle Context = this.GetContext();

            ND_Result deserialization_result = new ND_Result();
            try
            {
                // ~ Deserialize
                if (bytes.Length > 0)
                {
                    ND_DeserializeOptions opts = new ND_DeserializeOptions();
                    opts.valueset_handle = vsdHandle.u64;
                    if (filterOutBadCodes)
                    {
                        if (vsdHandle.u64 == 0)
                        {
                            throw new Exception("Value set dictionary not loaded. Include path when instantiating NativeFHIRDeserializer");
                        }
                        opts.flags |= ND_DeserializeFlags.FilterCodesByResource;
                    }
                    ApplyProjection(ref opts);
                    fixed (byte* byte_ptr = bytes)
                    {
                        deserialization_result = NativeDeserializerMethods.DeserializeString(Context, byte_ptr, bytes.Length, ref opts);
                    }
                }

                // ~ Marshal to Managed Memory
                if (deserialization_result.resource != IntPtr.Zero)
                {
                    result = ParallelBundleMarshalling.MarshalResult((Resource*)deserialization_result.resource, _MarshalParallelism, bytes.Length);
                }
            }
            finally
            {
                // ~ Reuse Context for later (even if we threw, so contexts are not leaked)
                this.ReleaseContext(Context);
            }

            HandleExceptions(deserialization_result);

            return result;

        }

        public unsafe Hl7.Fhir.Model.Resource? DeserializeString(string json, bool filterOutBadCodes = false)
        {
            // NOTE: encode straight into a pooled, zero-padded buffer (one pass, no LOH allocations)
            int maxLength = Encoding.UTF8.GetMaxByteCount(json.Length) + SIMDJSON_PADDING.Length;
            byte[] buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(maxLength);
            try
            {
                int written = Encoding.UTF8.GetBytes(json, 0, json.Length, buffer, 0);
                Array.Clear(buffer, written, SIMDJSON_PADDING.Length);
                return DeserializeBytes(new Span<byte>(buffer, 0, written + SIMDJSON_PADDING.Length), filterOutBadCodes);
            }
            finally
            {
                System.Buffers.ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        public unsafe Hl7.Fhir.Model.Resource? DeserializeStream(Stream stream, bool filterOutBadCodes = false)
        {
            Hl7.Fhir.Model.Resource result = null;

            // ~ Copy Entire Stream
            byte[]? bytes = null;
            {
                using MemoryStream memoryStream = new MemoryStream();
                stream.CopyTo(memoryStream);

                memoryStream.Write(SIMDJSON_PADDING, 0, SIMDJSON_PADDING.Length);

                bytes = memoryStream.ToArray();
            }

            result = DeserializeBytes(bytes, filterOutBadCodes);
            return result;
        }

        public Hl7.Fhir.Model.Resource? DeserializeFile(string file_name, bool filterOutBadCodes = false)
        {
            Hl7.Fhir.Model.Resource? result = null;

            ND_DeserializeOptions opts = new ND_DeserializeOptions();
            opts.valueset_handle = vsdHandle.u64;
            if (filterOutBadCodes)
            {
                // checked before a context is taken: this used to throw with the context never given back
                if (vsdHandle.u64 == 0)
                {
                    throw new Exception("Value set dictionary not loaded. Include path when instantiating NativeFHIRDeserializer");
                }
                opts.flags |= ND_DeserializeFlags.FilterCodesByResource;
            }
            ApplyProjection(ref opts);

            ND_Handle Context = this.GetContext();
            ND_Result deserialization_result = new ND_Result();
            try
            {
                unsafe
                {
                    deserialization_result = NativeDeserializerMethods.DeserializeFile(Context, file_name, ref opts);
                    if (deserialization_result.resource != IntPtr.Zero)
                    {
                        result = ParallelBundleMarshalling.MarshalResult((Resource*)deserialization_result.resource, _MarshalParallelism, new System.IO.FileInfo(file_name).Length);
                    }
                }
            }
            finally
            {
                // also when marshalling threw
                this.ReleaseContext(Context);
            }

            HandleExceptions(deserialization_result);

            return result;
        }

        ////////////////////////////////////////////////////////////
        // ~ IDisposable Implementation
        ////////////////////////////////////////////////////////////

        protected virtual void Dispose(bool disposing)
        {
            if (!disposedValue)
            {
                if (disposing)
                {
                    // NOTE(agw): Dispose of all managed state (managed objects)
                }

                // NOTE(agw): Dispose of all un-managed state
                foreach (var Context in _Contexts)
                {
                    NativeDeserializerMethods.FreeContext(Context);
                }
                _Contexts.Clear();

                // NOTE: only free a dictionary that was actually loaded (freeing a null handle crashes the process)
                if (vsdHandle.u64 != 0)
                {
                    NativeDeserializerMethods.ValueSetDictionary_Free(vsdHandle);
                    vsdHandle = new VSD_Handle();
                }
                NativeDeserializerMethods.Cleanup();

                disposedValue = true;
            }
        }

        ~NativeFHIRDeserializer()
        {
            // Do not change this code. Put cleanup code in 'Dispose(bool disposing)' method
            Dispose(disposing: false);
        }

        public void Dispose()
        {
            // Do not change this code. Put cleanup code in 'Dispose(bool disposing)' method
            Dispose(disposing: true);
            GC.SuppressFinalize(this);
        }

    }
}
