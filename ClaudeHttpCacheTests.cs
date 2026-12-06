using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace ClaudeAccountSync
{
    static class ClaudeHttpCacheTests
    {
        internal const string Account = "11111111-1111-4111-8111-111111111111";
        internal const string Org = "22222222-2222-4222-8222-222222222222";
        internal const string ProfileKey = "1/0/https://api.anthropic.com/api/oauth/profile";
        internal const string ProfileJson = "{\"account\":{\"uuid\":\"" + Account + "\",\"email\":\"pet@example.test\"}}";

        // Write a single Chromium v3 index entry with independent response and body streams.
        internal static void Fixture(string profile, string key, string json, DateTimeOffset at, int status = 200)
        {
            string root = Path.Combine(profile, @"Cache\Cache_Data");
            Directory.CreateDirectory(root);
            var keyBytes = Encoding.ASCII.GetBytes(key);
            uint hash = ClaudeHttpCache.HashKey(keyBytes);
            var index = new byte[368 + 4 * 256];
            Put(index, 0, 0xc103cac3); Put(index, 4, 0x30000); Put(index, 28, 256);
            Put(index, 368 + 4 * (int)(hash & 255), 0xa0010000);
            var headerText = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + " Response\0date: " + at.UtcDateTime.ToString("R", CultureInfo.InvariantCulture) +
                "\0content-type: application/json\0\0");
            var meta = new byte[28 + headerText.Length];
            Put(meta, 0, (uint)meta.Length - 4); Put(meta, 4, 3); Put(meta, 24, (uint)headerText.Length);
            Array.Copy(headerText, 0, meta, 28, headerText.Length);
            var body = Encoding.UTF8.GetBytes(json);
            var data = new byte[8192 + 256];
            Put(data, 8192, hash); Put(data, 8192 + 32, (uint)keyBytes.Length); Put(data, 8192 + 40, (uint)meta.Length); Put(data, 8192 + 44, (uint)body.Length);
            Put(data, 8192 + 56, 0x80000001); Put(data, 8192 + 60, 0x80000002);
            Array.Copy(keyBytes, 0, data, 8192 + 96, keyBytes.Length);
            File.WriteAllBytes(Path.Combine(root, "index"), index);
            File.WriteAllBytes(Path.Combine(root, "data_1"), data);
            File.WriteAllBytes(Path.Combine(root, "f_000001"), meta);
            File.WriteAllBytes(Path.Combine(root, "f_000002"), body);
        }

        static void Put(byte[] bytes, int offset, uint value)
        { Array.Copy(BitConverter.GetBytes(value), 0, bytes, offset, 4); }

        internal static int Run(string root)
        {
            int passed = 0;
            Action<bool> check = ok => { if (!ok) throw new Exception("Official profile cache test failed at check " + (passed + 1)); passed++; };
            var profile = new Profile { Dir = root };
            var time = DateTimeOffset.UtcNow.AddMinutes(-2);
            Fixture(root, ProfileKey, ProfileJson, time);
            check(ClaudeHttpCache.AccountEmail(profile, Account) == "pet@example.test");
            check(ClaudeHttpCache.AccountEmail(profile, Org) == null);
            check(ClaudeHttpCache.ReadJson(root, "/api/other", time.AddMinutes(5)) == null);
            Fixture(root, ProfileKey, ProfileJson, time, 401);
            check(ClaudeHttpCache.AccountEmail(profile, Account) == null);
            Fixture(root, ProfileKey, ProfileJson, time.AddHours(1));
            check(ClaudeHttpCache.AccountEmail(profile, Account) == null);
            Fixture(root, ProfileKey.Replace("api.anthropic.com", "other.example"), ProfileJson, time);
            check(ClaudeHttpCache.AccountEmail(profile, Account) == null);
            Fixture(root, ProfileKey, ProfileJson.Replace("pet@example.test", "invalid"), time);
            check(ClaudeHttpCache.AccountEmail(profile, Account) == null);
            return passed;
        }
    }
}
