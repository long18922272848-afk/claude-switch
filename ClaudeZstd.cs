using System;
using System.Runtime.InteropServices;

namespace ClaudeAccountSync
{
    // The Windows inbox libarchive supplies Zstandard on supported Windows versions.
    // Never fall back to an external executable or to a DLL in a profile directory.
    static class ClaudeZstd
    {
        const string Library = "archiveint.dll";
        const DllImportSearchPath SystemOnly = DllImportSearchPath.System32;
        const CallingConvention C = CallingConvention.Cdecl;

        [DllImport(Library, CallingConvention = C), DefaultDllImportSearchPaths(SystemOnly)]
        static extern IntPtr archive_read_new();
        [DllImport(Library, CallingConvention = C), DefaultDllImportSearchPaths(SystemOnly)]
        static extern int archive_read_support_filter_zstd(IntPtr archive);
        [DllImport(Library, CallingConvention = C), DefaultDllImportSearchPaths(SystemOnly)]
        static extern int archive_read_support_format_raw(IntPtr archive);
        [DllImport(Library, CallingConvention = C), DefaultDllImportSearchPaths(SystemOnly)]
        static extern int archive_read_open_memory(IntPtr archive, IntPtr buffer, UIntPtr size);
        [DllImport(Library, CallingConvention = C), DefaultDllImportSearchPaths(SystemOnly)]
        static extern int archive_read_next_header(IntPtr archive, out IntPtr entry);
        [DllImport(Library, CallingConvention = C), DefaultDllImportSearchPaths(SystemOnly)]
        static extern int archive_filter_code(IntPtr archive, int index);
        [DllImport(Library, CallingConvention = C), DefaultDllImportSearchPaths(SystemOnly)]
        static extern IntPtr archive_read_data(IntPtr archive, IntPtr buffer, UIntPtr size);
        [DllImport(Library, CallingConvention = C), DefaultDllImportSearchPaths(SystemOnly)]
        static extern int archive_read_free(IntPtr archive);

        // Admit a single ordinary frame. Bound its advertised history buffer before
        // calling the decoder, including frames with no declared decompressed size.
        static bool BoundedFrame(byte[] b, int max)
        {
            if (b == null || b.Length < 8 || b.Length > 128 * 1024 ||
                b[0] != 0x28 || b[1] != 0xb5 || b[2] != 0x2f || b[3] != 0xfd) return false;
            int descriptor = b[4], offset = 5;
            if ((descriptor & 0x1b) != 0) return false; // reserved flags or an external dictionary
            bool singleSegment = (descriptor & 32) != 0;
            if (!singleSegment)
            {
                int window = b[offset++];
                long basis = 1L << (10 + (window >> 3));
                if (basis + (basis / 8) * (window & 7) > 8 * 1024 * 1024) return false;
            }
            int flag = descriptor >> 6;
            int bytes = flag == 0 ? (singleSegment ? 1 : 0) : 1 << flag;
            if (offset + bytes > b.Length) return false;
            ulong expected = 0;
            for (int i = 0; i < bytes; i++) expected |= (ulong)b[offset++] << (8 * i);
            if (bytes == 2) expected += 256;
            if (expected > (ulong)max) return false;
            bool last;
            do
            {
                if (offset + 3 > b.Length) return false;
                int header = b[offset] | (b[offset + 1] << 8) | (b[offset + 2] << 16);
                offset += 3;
                last = (header & 1) != 0;
                int type = (header >> 1) & 3, size = header >> 3;
                if (type == 3 || size > 128 * 1024) return false;
                offset += type == 1 ? 1 : size;
                if (offset > b.Length) return false;
            } while (!last);
            return offset + ((descriptor & 4) != 0 ? 4 : 0) == b.Length;
        }

        internal static byte[] DecodeZstd(byte[] body, int maximumBytes)
        {
            if (maximumBytes <= 0 || maximumBytes > 128 * 1024 || !BoundedFrame(body, maximumBytes)) return null;
            try { return DecodeFrame(body, maximumBytes); }
            catch (DllNotFoundException) { return null; }
            catch (EntryPointNotFoundException) { return null; }
            catch (BadImageFormatException) { return null; }
        }

        static byte[] DecodeFrame(byte[] body, int max)
        {
            IntPtr reader = archive_read_new();
            if (reader == IntPtr.Zero) return null;
            GCHandle input = default(GCHandle), output = default(GCHandle);
            try
            {
                input = GCHandle.Alloc(body, GCHandleType.Pinned);
                if (archive_read_support_filter_zstd(reader) != 0 || archive_read_support_format_raw(reader) != 0 ||
                    archive_read_open_memory(reader, input.AddrOfPinnedObject(), (UIntPtr)body.Length) != 0) return null;
                IntPtr entry;
                if (archive_read_next_header(reader, out entry) != 0 || archive_filter_code(reader, 0) != 14) return null;
                byte[] bytes = new byte[max + 1];
                output = GCHandle.Alloc(bytes, GCHandleType.Pinned);
                int length = 0;
                while (length <= max)
                {
                    int capacity = bytes.Length - length;
                    long read = archive_read_data(reader, IntPtr.Add(output.AddrOfPinnedObject(), length), (UIntPtr)capacity).ToInt64();
                    if (read < 0 || read > capacity) return null;
                    if (read == 0) break;
                    length += (int)read;
                }
                if (length == 0 || length > max || archive_read_next_header(reader, out entry) != 1) return null;
                Array.Resize(ref bytes, length);
                return bytes;
            }
            finally
            {
                try { archive_read_free(reader); }
                finally { if (input.IsAllocated) input.Free(); if (output.IsAllocated) output.Free(); }
            }
        }
    }
}
