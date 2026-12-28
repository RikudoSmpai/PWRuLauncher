using System;
using System.IO;
using System.Security.Cryptography;

namespace PWRuLauncher.Tests
{
    internal static class Fake
    {
        public static byte[] Noise(int seed, int size) { var b = new byte[size]; new Random(seed).NextBytes(b); return b; }

        public static string Sha(byte[] data)
        {
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
        }
    }
}
