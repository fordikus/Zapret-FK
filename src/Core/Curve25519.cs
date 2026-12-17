using System;
using System.Numerics;
using System.Security.Cryptography;

namespace ZapretFK.Cli.Core;

/// <summary>
/// Dependency-free RFC 7748 X25519 scalar multiplication for generating
/// WireGuard / AmneziaWG Curve25519 keypairs.
/// </summary>
public static class Curve25519
{
    private static readonly BigInteger P = (BigInteger.One << 255) - 19;
    private static readonly BigInteger A24 = 121665;

    public static (string PrivateKeyBase64, string PublicKeyBase64) GenerateKeyPair()
    {
        byte[] priv = RandomNumberGenerator.GetBytes(32);
        ClampPrivateKey(priv);
        byte[] pub = GetPublicKey(priv);
        return (Convert.ToBase64String(priv), Convert.ToBase64String(pub));
    }

    public static void ClampPrivateKey(byte[] k)
    {
        if (k.Length != 32)
        {
            throw new ArgumentException("Private key must be 32 bytes.", nameof(k));
        }

        k[0] &= 248;
        k[31] &= 127;
        k[31] |= 64;
    }

    public static byte[] GetPublicKey(ReadOnlySpan<byte> privateKey)
    {
        Span<byte> basePoint = stackalloc byte[32];
        basePoint.Clear();
        basePoint[0] = 9;
        return ScalarMult(privateKey, basePoint);
    }

    public static byte[] ScalarMult(ReadOnlySpan<byte> scalarBytes, ReadOnlySpan<byte> uBytes)
    {
        if (scalarBytes.Length != 32) throw new ArgumentException("Scalar must be 32 bytes.", nameof(scalarBytes));
        if (uBytes.Length != 32) throw new ArgumentException("Coordinate u must be 32 bytes.", nameof(uBytes));

        Span<byte> kBuf = stackalloc byte[32];
        scalarBytes.CopyTo(kBuf);
        ClampPrivateKey(kBuf);

        Span<byte> uBuf = stackalloc byte[32];
        uBytes.CopyTo(uBuf);
        uBuf[31] &= 127;

        BigInteger k = FromLittleEndianUnsigned(kBuf);
        BigInteger x1 = FromLittleEndianUnsigned(uBuf) % P;
        BigInteger x2 = BigInteger.One;
        BigInteger z2 = BigInteger.Zero;
        BigInteger x3 = x1;
        BigInteger z3 = BigInteger.One;
        BigInteger swap = BigInteger.Zero;

        for (int t = 254; t >= 0; t--)
        {
            BigInteger kt = (k >> t) & BigInteger.One;
            swap ^= kt;
            CSwap(swap, ref x2, ref x3);
            CSwap(swap, ref z2, ref z3);
            swap = kt;

            BigInteger a = Mod(x2 + z2);
            BigInteger aa = Mod(a * a);
            BigInteger b = Mod(x2 - z2);
            BigInteger bb = Mod(b * b);
            BigInteger e = Mod(aa - bb);
            BigInteger c = Mod(x3 + z3);
            BigInteger d = Mod(x3 - z3);
            BigInteger da = Mod(d * a);
            BigInteger cb = Mod(c * b);

            BigInteger sum = Mod(da + cb);
            BigInteger diff = Mod(da - cb);
            x3 = Mod(sum * sum);
            z3 = Mod(x1 * Mod(diff * diff));
            x2 = Mod(aa * bb);
            z2 = Mod(e * Mod(aa + Mod(A24 * e)));
        }

        CSwap(swap, ref x2, ref x3);
        CSwap(swap, ref z2, ref z3);

        BigInteger z2Inv = BigInteger.ModPow(z2, P - 2, P);
        BigInteger result = Mod(x2 * z2Inv);
        return ToLittleEndian32(result);
    }

    private static void ClampPrivateKey(Span<byte> k)
    {
        k[0] &= 248;
        k[31] &= 127;
        k[31] |= 64;
    }

    private static void CSwap(BigInteger swap, ref BigInteger a, ref BigInteger b)
    {
        if (!swap.IsZero)
        {
            (a, b) = (b, a);
        }
    }

    private static BigInteger Mod(BigInteger v)
    {
        BigInteger r = v % P;
        return r.Sign < 0 ? r + P : r;
    }

    private static BigInteger FromLittleEndianUnsigned(ReadOnlySpan<byte> bytes)
    {
        return new BigInteger(bytes, isUnsigned: true, isBigEndian: false);
    }

    private static byte[] ToLittleEndian32(BigInteger val)
    {
        byte[] raw = val.ToByteArray(isUnsigned: true, isBigEndian: false);
        byte[] out32 = new byte[32];
        Array.Copy(raw, out32, Math.Min(raw.Length, 32));
        return out32;
    }
}
