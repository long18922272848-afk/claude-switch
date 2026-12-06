using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace ClaudeAccountSync
{
    // Read two known Claude responses from the local Chromium blockfile cache.
    // Compute each cache key's bucket; never enumerate browser history or open unrelated bodies.
    static class ClaudeHttpCache
    {
        internal const string ProfilePath = "/api/oauth/profile";
        const string Prefix = "1/0/https://claude.ai";
        const int MaxBytes = 128 * 1024;
        static readonly Regex OrgUsagePath = new Regex(@"\A/api/organizations/[0-9a-fA-F]{8}(?:-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}/usage\z");

        internal sealed class Response
        {
            public Dictionary<string, object> Json;
            public DateTimeOffset ObservedAt;
        }

        internal static Response ReadJson(string profileDirectory, string exactPath, DateTimeOffset now)
        {
            if (string.IsNullOrEmpty(profileDirectory) || exactPath == null) return null;
            bool identity = exactPath == ProfilePath;
            if (!identity && !OrgUsagePath.IsMatch(exactPath)) return null;
            Response latest = null;
            string key = Prefix + exactPath;
            foreach (string candidate in identity ? new[] { "1/0/https://api.anthropic.com" + ProfilePath, key } : new[] { key + "?via=plan", key })
            {
                try
                {
                    Response result = ReadKey(profileDirectory, candidate, now);
                    if (result == null) continue;
                    if (latest != null && result.ObservedAt == latest.ObservedAt &&
                        UsageParser.Json().Serialize(latest.Json) != UsageParser.Json().Serialize(result.Json)) return null;
                    if (latest == null || result.ObservedAt > latest.ObservedAt) latest = result;
                }
                catch (Exception ex)
                {
                    if (!(ex is IOException) && !(ex is InvalidDataException) && !(ex is UnauthorizedAccessException) &&
                        !(ex is ArgumentException) && !(ex is FormatException) && !(ex is InvalidOperationException) &&
                        !(ex is System.Security.SecurityException)) throw;
                }
            }
            return latest;
        }

        internal static string AccountEmail(Profile profile, string active)
        {
            Guid account;
            if (profile == null || !Guid.TryParseExact(active, "D", out account)) return null;
            Response result = ReadJson(profile.Dir, ProfilePath, DateTimeOffset.UtcNow);
            var details = result == null ? null : UsageParser.Get(result.Json, "account") as Dictionary<string, object>;
            if (!string.Equals(UsageParser.Get(details, "uuid") as string, active, StringComparison.OrdinalIgnoreCase)) return null;
            string email = UsageParser.Get(details, "email") as string;
            return email != null && email.Length <= 254 && Regex.IsMatch(email,
                @"\A[A-Za-z0-9._%+\-]{1,64}@[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*\.[A-Za-z]{2,24}\z") ? email : null;
        }

        // Chromium base::PersistentHash for these ASCII HTTP cache keys (SuperFastHash).
        internal static uint HashKey(byte[] bytes)
        {
            unchecked
            {
                uint hash = (uint)bytes.Length;
                int i = 0;
                for (; i + 4 <= bytes.Length; i += 4)
                {
                    hash += BitConverter.ToUInt16(bytes, i);
                    hash = (hash << 16) ^ ((uint)BitConverter.ToUInt16(bytes, i + 2) << 11) ^ hash;
                    hash += hash >> 11;
                }
                switch (bytes.Length - i)
                {
                    case 3: hash += BitConverter.ToUInt16(bytes, i); hash ^= hash << 16; hash ^= (uint)bytes[i + 2] << 18; hash += hash >> 11; break;
                    case 2: hash += BitConverter.ToUInt16(bytes, i); hash ^= hash << 11; hash += hash >> 17; break;
                    case 1: hash += bytes[i]; hash ^= hash << 10; hash += hash >> 1; break;
                }
                hash ^= hash << 3; hash += hash >> 5; hash ^= hash << 4;
                hash += hash >> 17; hash ^= hash << 25; return hash + (hash >> 6);
            }
        }

        static byte[] Slice(string profile, string root, string file, long offset, int count)
        {
            if (count <= 0 || count > MaxBytes || offset < 0) throw new InvalidDataException();
            string path = Path.Combine(root, file);
            UsageHistoryReader.EnsureNoLinks(profile, path);
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new BinaryReader(stream))
            {
                if (offset + count > stream.Length) throw new EndOfStreamException();
                stream.Position = offset;
                byte[] bytes = reader.ReadBytes(count);
                if (bytes.Length != count) throw new EndOfStreamException();
                return bytes;
            }
        }

        static byte[] Block(string profile, string root, uint address, int count)
        {
            if ((address & 0x80000000) == 0) throw new InvalidDataException();
            uint type = (address >> 28) & 7;
            if (type == 0) return Slice(profile, root, "f_" + (address & 0x0fffffff).ToString("x6"), 0, count);
            if (type < 2 || type > 4) throw new InvalidDataException();
            int unit = type == 2 ? 256 : type == 3 ? 1024 : 4096;
            if (count > unit * (1 + ((address >> 24) & 3))) throw new InvalidDataException();
            return Slice(profile, root, "data_" + ((address >> 16) & 255).ToString(CultureInfo.InvariantCulture),
                8192 + unit * (long)(address & 65535), count);
        }

        static Response ReadKey(string profile, string key, DateTimeOffset now)
        {
            string root = Path.Combine(profile, @"Cache\Cache_Data");
            byte[] index = Slice(profile, root, "index", 0, 32);
            uint version = BitConverter.ToUInt32(index, 4);
            if (BitConverter.ToUInt32(index, 0) != 0xc103cac3 || ((version >> 16) != 2 && version != 0x30000)) return null;
            int length = BitConverter.ToInt32(index, 28);
            if (length <= 0 || length > 1048576 || (length & (length - 1)) != 0) return null;
            byte[] wanted = Encoding.ASCII.GetBytes(key);
            uint hash = HashKey(wanted);
            long bucket = 368L + 4L * (hash & (uint)(length - 1));
            uint first = BitConverter.ToUInt32(Slice(profile, root, "index", bucket, 4), 0);
            var seen = new HashSet<uint>();
            for (uint addr = first; addr != 0 && seen.Count < 64 && seen.Add(addr);)
            {
                if (((addr >> 28) & 7) != 2) return null;
                byte[] entry = Block(profile, root, addr, 96 + wanted.Length);
                if (BitConverter.ToUInt32(entry, 0) == hash && BitConverter.ToInt32(entry, 20) == 0 &&
                    BitConverter.ToInt32(entry, 32) == wanted.Length && BitConverter.ToUInt32(entry, 36) == 0 &&
                    wanted.SequenceEqual(entry.Skip(96)))
                {
                    uint metaAddr = BitConverter.ToUInt32(entry, 56), bodyAddr = BitConverter.ToUInt32(entry, 60);
                    int metaSize = BitConverter.ToInt32(entry, 40), bodySize = BitConverter.ToInt32(entry, 44);
                    byte[] meta = Block(profile, root, metaAddr, metaSize);
                    string encoding;
                    DateTimeOffset sampled;
                    if (!Headers(meta, now, out sampled, out encoding)) return null;
                    byte[] data = Block(profile, root, bodyAddr, bodySize);
                    // Chromium may recycle entries or rewrite a stream while the account is open.
                    if (!entry.SequenceEqual(Block(profile, root, addr, entry.Length)) ||
                        !meta.SequenceEqual(Block(profile, root, metaAddr, metaSize)) ||
                        !data.SequenceEqual(Block(profile, root, bodyAddr, bodySize)) ||
                        first != BitConverter.ToUInt32(Slice(profile, root, "index", bucket, 4), 0)) return null;
                    byte[] plain = Decode(data, encoding);
                    if (plain == null || plain.Length == 0) return null;
                    var parsed = UsageParser.Json().DeserializeObject(new UTF8Encoding(false, true).GetString(plain)) as Dictionary<string, object>;
                    return parsed == null ? null : new Response { Json = parsed, ObservedAt = sampled };
                }
                addr = BitConverter.ToUInt32(entry, 4);
            }
            return null;
        }

        // Parse the length-delimited HTTP headers of Chromium's HttpResponseInfo v3 Pickle.
        // Preserve the HTTP Date when reopening an old cached response.
        static bool Headers(byte[] meta, DateTimeOffset now, out DateTimeOffset date, out string encoding)
        {
            date = default(DateTimeOffset); encoding = null;
            if (meta.Length < 32 || BitConverter.ToUInt32(meta, 0) != meta.Length - 4) return false;
            uint flags = BitConverter.ToUInt32(meta, 4);
            if ((flags & 255) != 3 || (flags & (1 << 12)) != 0) return false;
            bool extra = (flags & 0x80000000) != 0;
            int lengthPos = 24 + (extra ? 4 : 0) + (extra && (BitConverter.ToUInt32(meta, 8) & 4) != 0 ? 8 : 0);
            if (lengthPos + 4 > meta.Length) return false;
            int length = BitConverter.ToInt32(meta, lengthPos);
            if (length < 12 || length > meta.Length - lengthPos - 4) return false;
            string[] lines = Encoding.ASCII.GetString(meta, lengthPos + 4, length).Split('\0');
            if (!Regex.IsMatch(lines[0], @"\AHTTP/(?:1\.[01]|2(?:\.0)?) 200(?: [^\r\n]*)?\z")) return false;
            string contentType = null, dateText = null;
            foreach (string line in lines.Skip(1))
            {
                if (line.Length == 0) break;
                int split = line.IndexOf(':'); if (split < 1) continue;
                string field = line.Substring(0, split).ToLowerInvariant(), value = line.Substring(split + 1).Trim();
                if (field == "content-encoding") { if (encoding != null) return false; encoding = value.ToLowerInvariant(); }
                if (field == "date") { if (dateText != null) return false; dateText = value; }
                if (field == "content-type") { if (contentType != null) return false; contentType = value.Split(';')[0].Trim(); }
            }
            return string.Equals(contentType, "application/json", StringComparison.OrdinalIgnoreCase) &&
                DateTimeOffset.TryParseExact(dateText, "r", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out date) &&
                date.Year >= 2000 && date <= now.AddSeconds(5);
        }

        static byte[] Decode(byte[] data, string encoding)
        {
            if (encoding == null || encoding == "identity") return data;
            if (encoding == "br") return TrustedBrotli.Decode(data, MaxBytes);
            if (encoding == "zstd") return ClaudeZstd.DecodeZstd(data, MaxBytes);
            if (encoding != "gzip") return null;
            using (var source = new MemoryStream(data))
            using (var decoder = new GZipStream(source, CompressionMode.Decompress))
            using (var output = new MemoryStream())
            {
                byte[] buffer = new byte[4096];
                int count;
                while ((count = decoder.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (output.Length + count > MaxBytes) return null;
                    output.Write(buffer, 0, count);
                }
                return output.ToArray();
            }
        }
    }

    // .NET Framework lacks Brotli. Use Microsoft's installed .NET decoder from a protected
    // Program Files location. Keep the library loaded for the lifetime of its delegate.
    static class TrustedBrotli
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate int Decompress(UIntPtr encodedLength, byte[] encoded, ref UIntPtr decodedLength, [Out] byte[] decoded);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr LoadLibraryEx(string file, IntPtr reserved, uint flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true)]
        static extern IntPtr GetProcAddress(IntPtr handle, string name);
        [DllImport("kernel32.dll")] static extern bool FreeLibrary(IntPtr handle);
        static readonly Lazy<Decompress> Decoder = new Lazy<Decompress>(Find);

        static Decompress Find()
        {
            string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"dotnet\shared\Microsoft.NETCore.App");
            if (!Directory.Exists(root)) return null;
            foreach (string folder in Directory.EnumerateDirectories(root).OrderByDescending(p => {
                Version v; return Version.TryParse(Path.GetFileName(p), out v) ? v : new Version(0, 0); }))
            {
                string file = Path.Combine(folder, "System.IO.Compression.Native.dll");
                if (!File.Exists(file)) continue;
                IntPtr module = LoadLibraryEx(file, IntPtr.Zero, 0x100 | 0x800);
                if (module == IntPtr.Zero) continue;
                IntPtr entry = GetProcAddress(module, "BrotliDecoderDecompress");
                if (entry != IntPtr.Zero) return (Decompress)Marshal.GetDelegateForFunctionPointer(entry, typeof(Decompress));
                FreeLibrary(module);
            }
            return null;
        }

        public static byte[] Decode(byte[] data, int limit)
        {
            Decompress decode = Decoder.Value;
            if (decode == null) return null;
            byte[] output = new byte[limit]; UIntPtr length = (UIntPtr)(uint)limit;
            if (decode((UIntPtr)(uint)data.Length, data, ref length, output) != 1 || length.ToUInt64() > (ulong)limit) return null;
            Array.Resize(ref output, (int)length.ToUInt64());
            return output;
        }
    }
}
