using System;
using System.Buffers;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;

namespace Rupture.Clothing
{
    internal static class ClothingBundleDecompression
    {
        private const int ChunkSize = 64 * 1024;
        private static readonly object Initialization = new object();
        private static bool _initialized;
        private static IntPtr _module;
        private static DecodeDelegate _decode;

        internal static bool Initialize(string pluginRoot, Action<string> report)
        {
            lock (Initialization)
            {
                if (_initialized) return _decode != null;
                _initialized = true;
                try
                {
                    string path = Path.GetFullPath(Path.Combine(pluginRoot, "rpt_physx_bridge.dll"));
                    if (!File.Exists(path)) throw new FileNotFoundException("native library is missing", path);
                    _module = LoadLibraryExW(path, IntPtr.Zero, 0x00000100 | 0x00000800);
                    if (_module == IntPtr.Zero) throw new InvalidOperationException("native library load failed: " + Marshal.GetLastWin32Error());
                    IntPtr export = GetProcAddress(_module, "rptpx_lzma_decode_v1");
                    if (export == IntPtr.Zero) throw new EntryPointNotFoundException("native LZMA decoder is missing");
                    _decode = Marshal.GetDelegateForFunctionPointer<DecodeDelegate>(export);
                    // Keep our library reference for the process-lifetime loading workers,
                    // independently of the optional physics backend's library reference.
                    return true;
                }
                catch (Exception e)
                {
                    if (_module != IntPtr.Zero) { FreeLibrary(_module); _module = IntPtr.Zero; }
                    report?.Invoke("Native clothing decompression unavailable; using buffered managed LZMA. " + e.Message);
                    return false;
                }
            }
        }

        internal static void Unpack(BundleFileInstance bundle, CancellationToken cancellation = default, bool allowNative = true)
        {
            var file = bundle.file;
            if (!file.DataIsCompressed) return;
            cancellation.ThrowIfCancellationRequested();
            var blocks = file.BlockAndDirInfo.BlockInfos;
            var decode = _decode;
            // Leave mixed/other codecs to AssetsTools. Only replace its LZMA data path.
            bool native = allowNative && decode != null && blocks.All(b =>
                (b.GetCompressionType() == 0 || b.GetCompressionType() == 1) && b.DecompressedSize > 0);
            if (native)
            {
                UnpackNative(file, decode, cancellation);
                return;
            }
            // Buffer above SegmentStream: its inherited ReadByte allocates and
            // routes every compressed byte through a separate segmented Read.
            file.DataReader = new AssetsFileReader(new BufferedStream(file.DataReader.BaseStream, 64 * 1024));
            bundle.file = BundleHelper.UnpackBundle(file);
        }

        /// <summary>
        /// Decodes the data into native memory and points <paramref name="file"/> at it. A garment's several megabytes
        /// would otherwise pass through the managed heap once per copy.
        /// </summary>
        private static void UnpackNative(AssetBundleFile file, DecodeDelegate decode, CancellationToken cancellation)
        {
            var blocks = file.BlockAndDirInfo.BlockInfos;
            Stream source = file.DataReader.BaseStream;
            source.Position = 0;
            byte[] chunk = ArrayPool<byte>.Shared.Rent(ChunkSize);
            var output = new NativeBuffer(blocks.Sum(b => (long)b.DecompressedSize));
            try
            {
                IntPtr destination = output.DangerousGetHandle();
                foreach (var block in blocks)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (block.GetCompressionType() == 1)
                    {
                        using (var input = new NativeBuffer(block.CompressedSize))
                        {
                            Copy(source, input.DangerousGetHandle(), block.CompressedSize, chunk);
                            int result = decode(input.DangerousGetHandle(), block.CompressedSize, destination, block.DecompressedSize);
                            if (result != 0) throw new InvalidDataException("native clothing LZMA decode failed: " + result);
                        }
                    }
                    else
                    {
                        if (block.CompressedSize != block.DecompressedSize) throw new InvalidDataException("clothing block size mismatch");
                        Copy(source, destination, block.CompressedSize, chunk);
                    }
                    destination = new IntPtr(destination.ToInt64() + block.DecompressedSize);
                }
                file.Close();
                file.Reader = file.DataReader = new AssetsFileReader(new NativeStream(output));
                file.DataIsCompressed = false;
            }
            catch { output.Dispose(); throw; }
            finally { ArrayPool<byte>.Shared.Return(chunk); }
        }

        private static void Copy(Stream source, IntPtr destination, long count, byte[] chunk)
        {
            for (long copied = 0; copied < count;)
            {
                int read = source.Read(chunk, 0, (int)Math.Min(chunk.Length, count - copied));
                if (read <= 0) throw new InvalidDataException("truncated clothing compression block");
                Marshal.Copy(chunk, 0, new IntPtr(destination.ToInt64() + copied), read);
                copied += read;
            }
        }

        private sealed class NativeBuffer : SafeBuffer
        {
            internal NativeBuffer(long size) : base(true)
            {
                SetHandle(Marshal.AllocHGlobal(new IntPtr(size)));
                Initialize((ulong)size);
            }

            protected override bool ReleaseHandle()
            {
                Marshal.FreeHGlobal(handle);
                return true;
            }
        }

        /// <summary>Reads a <see cref="NativeBuffer"/> and frees it when closed.</summary>
        private sealed class NativeStream : UnmanagedMemoryStream
        {
            private readonly NativeBuffer _buffer;

            internal NativeStream(NativeBuffer buffer) : base(buffer, 0, (long)buffer.ByteLength) => _buffer = buffer;

            protected override void Dispose(bool disposing)
            {
                base.Dispose(disposing);
                if (disposing) _buffer.Dispose();
            }
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int DecodeDelegate(IntPtr source, uint sourceSize, IntPtr destination, uint destinationSize);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryExW(string path, IntPtr file, uint flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true)]
        private static extern IntPtr GetProcAddress(IntPtr module, string name);
        [DllImport("kernel32.dll")]
        private static extern bool FreeLibrary(IntPtr module);
    }
}
