using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Precept.Dashboard.Projects;

/// <summary>
/// The scrypt key function of RFC 7914. .NET has none, and a shared string from the VS Code extension
/// is encrypted with a key made by it. A cryptography package for this one function would add
/// megabytes to the tool; the RFC's own vectors are in the tests.
/// </summary>
internal static class Scrypt
{
    /// <param name="password">What the key is made from.</param>
    /// <param name="salt">The salt.</param>
    /// <param name="n">The cost, a power of two. Memory used is 128 * <paramref name="n"/> * <paramref name="r"/> bytes.</param>
    /// <param name="r">The block size.</param>
    /// <param name="p">How many blocks are mixed.</param>
    /// <param name="length">The length of the key.</param>
    public static byte[] DeriveKey(ReadOnlySpan<byte> password, ReadOnlySpan<byte> salt, int n, int r, int p, int length)
    {
        var words = 32 * r;
        var bytes = Rfc2898DeriveBytes.Pbkdf2(password, salt, 1, HashAlgorithmName.SHA256, p * words * sizeof(uint));
        var blocks = new uint[p * words];
        Swap(MemoryMarshal.Cast<byte, uint>(bytes), blocks);

        var memory = new uint[(long)n * words];
        var scratch = new uint[words];
        for (var i = 0; i < p; i++)
        {
            Mix(blocks.AsSpan(i * words, words), memory, scratch, n);
        }

        Swap(blocks, MemoryMarshal.Cast<byte, uint>(bytes.AsSpan()));
        return Rfc2898DeriveBytes.Pbkdf2(password, bytes, 1, HashAlgorithmName.SHA256, length);
    }

    // The function is defined on little-endian words.
    private static void Swap(ReadOnlySpan<uint> from, Span<uint> to)
    {
        if (BitConverter.IsLittleEndian)
        {
            from.CopyTo(to);
        }
        else
        {
            BinaryPrimitives.ReverseEndianness(from, to);
        }
    }

    // scryptROMix.
    private static void Mix(Span<uint> block, uint[] memory, uint[] scratch, int n)
    {
        var words = block.Length;
        for (var i = 0; i < n; i++)
        {
            block.CopyTo(memory.AsSpan(i * words, words));
            MixBlock(block, scratch);
        }

        for (var i = 0; i < n; i++)
        {
            var j = (int)(block[words - 16] & (uint)(n - 1));
            Xor(block, memory.AsSpan(j * words, words));
            MixBlock(block, scratch);
        }
    }

    // scryptBlockMix: even chunks go to the first half, odd ones to the second.
    private static void MixBlock(Span<uint> block, Span<uint> scratch)
    {
        Span<uint> x = stackalloc uint[16];
        block[^16..].CopyTo(x);

        var chunks = block.Length / 16;
        for (var i = 0; i < chunks; i++)
        {
            Xor(x, block.Slice(i * 16, 16));
            Salsa(x);
            x.CopyTo(scratch.Slice(((i / 2) + (i % 2 * (chunks / 2))) * 16, 16));
        }

        scratch.CopyTo(block);
    }

    private static void Xor(Span<uint> target, ReadOnlySpan<uint> other)
    {
        for (var i = 0; i < target.Length; i++)
        {
            target[i] ^= other[i];
        }
    }

    // Salsa20/8: four double rounds, columns then rows.
    private static void Salsa(Span<uint> block)
    {
        Span<uint> x = stackalloc uint[16];
        block.CopyTo(x);

        for (var i = 0; i < 4; i++)
        {
            Quarter(x, 0, 4, 8, 12);
            Quarter(x, 5, 9, 13, 1);
            Quarter(x, 10, 14, 2, 6);
            Quarter(x, 15, 3, 7, 11);
            Quarter(x, 0, 1, 2, 3);
            Quarter(x, 5, 6, 7, 4);
            Quarter(x, 10, 11, 8, 9);
            Quarter(x, 15, 12, 13, 14);
        }

        for (var i = 0; i < 16; i++)
        {
            block[i] += x[i];
        }
    }

    private static void Quarter(Span<uint> x, int a, int b, int c, int d)
    {
        x[b] ^= BitOperations.RotateLeft(x[a] + x[d], 7);
        x[c] ^= BitOperations.RotateLeft(x[b] + x[a], 9);
        x[d] ^= BitOperations.RotateLeft(x[c] + x[b], 13);
        x[a] ^= BitOperations.RotateLeft(x[d] + x[c], 18);
    }
}
