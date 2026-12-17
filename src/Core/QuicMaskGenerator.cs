using System.Security.Cryptography;
using System.Text;

namespace ZapretFK.Cli.Core;

/// <summary>
/// Generates valid RFC 9000/9001 QUIC v1 Initial packets for AmneziaWG CPS I1 obfuscation.
/// Matches the wire format used by modern WARP AmneziaWG generators without external scripts.
/// </summary>
public static class QuicMaskGenerator
{
    private static readonly byte[] QuicV1InitialSalt =
    [
        0x38, 0x76, 0x2c, 0xf7, 0xf5, 0x59, 0x34, 0xb3, 0x4d, 0x17,
        0x9a, 0xe6, 0xa4, 0xc8, 0x0c, 0xad, 0xcc, 0xbb, 0x7f, 0x0a
    ];

    private static readonly string[] SafeCoverDomains =
    [
        "www.cloudflare.com",
        "speed.cloudflare.com",
        "cdnjs.cloudflare.com",
        "www.google.com",
        "microsoft.com",
        "youtube.com",
        "4pda.to",
        "apple.com"
    ];

    public static string PickRandomCoverDomain() =>
        SafeCoverDomains[RandomNumberGenerator.GetInt32(SafeCoverDomains.Length)];

    public static string BuildInitialTagOrFallback(string fallbackTag, string? sni = null)
    {
        try
        {
            string targetSni = string.IsNullOrWhiteSpace(sni) ? PickRandomCoverDomain() : sni.Trim();
            byte[] packet = GenerateInitialPacket(targetSni);
            return $"<b 0x{Convert.ToHexString(packet).ToLowerInvariant()}>";
        }
        catch
        {
            return fallbackTag;
        }
    }

    public static byte[] GenerateInitialPacket(string sni)
    {
        byte[] dcid = new byte[1];
        RandomNumberGenerator.Fill(dcid);
        byte[] pkn = [0x00];

        byte[] clientHello = BuildTlsClientHelloSniOnly(sni);
        byte[] payload = WrapInSplitCryptoFrames(clientHello);
        if (pkn.Length + payload.Length + 16 < 20)
        {
            int pad = 20 - pkn.Length - payload.Length - 16;
            byte[] padded = new byte[payload.Length + pad];
            Buffer.BlockCopy(payload, 0, padded, 0, payload.Length);
            payload = padded;
        }

        byte[] lenVarInt = EncodeQuicVarInt(pkn.Length + payload.Length + 16);
        byte[] header = new byte[5 + 1 + dcid.Length + 1 + 1 + lenVarInt.Length + pkn.Length];
        int o = 0;
        header[o++] = 0xC0; // Long header, Initial packet type, pkn len 1 byte
        header[o++] = 0x00;
        header[o++] = 0x00;
        header[o++] = 0x00;
        header[o++] = 0x01; // QUIC v1
        header[o++] = (byte)dcid.Length;
        Buffer.BlockCopy(dcid, 0, header, o, dcid.Length);
        o += dcid.Length;
        header[o++] = 0x00; // SCID len
        header[o++] = 0x00; // Token len
        Buffer.BlockCopy(lenVarInt, 0, header, o, lenVarInt.Length);
        o += lenVarInt.Length;
        Buffer.BlockCopy(pkn, 0, header, o, pkn.Length);

        byte[] initSecret = HMACSHA256.HashData(QuicV1InitialSalt, dcid);
        byte[] clientSecret = Tls13ExpandLabel(initSecret, "client in", 32);
        byte[] quicKey = Tls13ExpandLabel(clientSecret, "quic key", 16);
        byte[] quicIv = Tls13ExpandLabel(clientSecret, "quic iv", 12);
        byte[] quicHp = Tls13ExpandLabel(clientSecret, "quic hp", 16);
        quicIv[^1] ^= pkn[0];

        byte[] ciphertext = new byte[payload.Length];
        byte[] tag = new byte[16];
        using (var gcm = new AesGcm(quicKey, 16))
        {
            gcm.Encrypt(quicIv, payload, ciphertext, tag, header);
        }

        byte[] encryptedWithTag = new byte[ciphertext.Length + tag.Length];
        Buffer.BlockCopy(ciphertext, 0, encryptedWithTag, 0, ciphertext.Length);
        Buffer.BlockCopy(tag, 0, encryptedWithTag, ciphertext.Length, tag.Length);

        // RFC 9001 Section 5.4.2: sample starts 4 - pknLen bytes after start of Packet Number field (= offset 3 in ciphertext)
        byte[] sample = new byte[16];
        Buffer.BlockCopy(encryptedWithTag, 4 - pkn.Length, sample, 0, 16);

        byte[] mask;
        using (var aes = Aes.Create())
        {
            aes.Key = quicHp;
            aes.Mode = CipherMode.ECB;
            aes.Padding = PaddingMode.None;
            mask = aes.EncryptEcb(sample, PaddingMode.None);
        }

        header[0] ^= (byte)(mask[0] & 0x0F);
        header[^1] ^= mask[1];

        byte[] packet = new byte[header.Length + encryptedWithTag.Length];
        Buffer.BlockCopy(header, 0, packet, 0, header.Length);
        Buffer.BlockCopy(encryptedWithTag, 0, packet, header.Length, encryptedWithTag.Length);
        return packet;
    }

    private static byte[] Tls13ExpandLabel(byte[] secret, string label, int length)
    {
        byte[] fullLabel = Encoding.ASCII.GetBytes("tls13 " + label);
        byte[] hkdfLabel = new byte[2 + 1 + fullLabel.Length + 1 + 1];
        hkdfLabel[0] = (byte)(length >> 8);
        hkdfLabel[1] = (byte)(length & 0xFF);
        hkdfLabel[2] = (byte)fullLabel.Length;
        Buffer.BlockCopy(fullLabel, 0, hkdfLabel, 3, fullLabel.Length);
        hkdfLabel[3 + fullLabel.Length] = 0x00; // Empty context
        hkdfLabel[4 + fullLabel.Length] = 0x01; // First HMAC block

        byte[] hmac = HMACSHA256.HashData(secret, hkdfLabel);
        byte[] outBytes = new byte[length];
        Buffer.BlockCopy(hmac, 0, outBytes, 0, length);
        return outBytes;
    }

    private static byte[] BuildTlsClientHelloSniOnly(string sni)
    {
        byte[] sniBytes = Encoding.ASCII.GetBytes(sni);
        byte[] rnd = new byte[32];
        RandomNumberGenerator.Fill(rnd);

        // ServerName extension body: listLen(2) + typeHostName(1) + nameLen(2) + sniBytes
        int nameListLen = 1 + 2 + sniBytes.Length;
        int extPayloadLen = 2 + nameListLen;
        int extTotalLen = 4 + extPayloadLen;

        // ClientHello body: legacy_version(2) + random(32) + sid/cipher/comp(4) + extensionsLen(2) + extTotalLen
        int bodyLen = 2 + 32 + 4 + 2 + extTotalLen;
        byte[] msg = new byte[4 + bodyLen];
        int o = 0;

        msg[o++] = 0x01; // ClientHello
        msg[o++] = (byte)(bodyLen >> 16);
        msg[o++] = (byte)((bodyLen >> 8) & 0xFF);
        msg[o++] = (byte)(bodyLen & 0xFF);

        msg[o++] = 0x03;
        msg[o++] = 0x03;
        Buffer.BlockCopy(rnd, 0, msg, o, 32);
        o += 32;

        o += 4; // 0 session id, 0 cipher suite, 0 compression len
        msg[o++] = (byte)(extTotalLen >> 8);
        msg[o++] = (byte)(extTotalLen & 0xFF);

        msg[o++] = 0x00; // extension type 0x0000 (SNI)
        msg[o++] = 0x00;
        msg[o++] = (byte)(extPayloadLen >> 8);
        msg[o++] = (byte)(extPayloadLen & 0xFF);
        msg[o++] = (byte)(nameListLen >> 8);
        msg[o++] = (byte)(nameListLen & 0xFF);
        msg[o++] = 0x00; // host_name
        msg[o++] = (byte)(sniBytes.Length >> 8);
        msg[o++] = (byte)(sniBytes.Length & 0xFF);
        Buffer.BlockCopy(sniBytes, 0, msg, o, sniBytes.Length);
        return msg;
    }

    private static byte[] WrapInSplitCryptoFrames(byte[] clientHello)
    {
        if (clientHello.Length <= 38)
        {
            return BuildCryptoFrame(clientHello, 0, clientHello.Length, 0);
        }

        // Level-3 cut matching warp_gen_quic.js: byte 0 first, skip bytes 1..37, then 38..end
        byte[] f1 = BuildCryptoFrame(clientHello, 0, 1, 0);
        byte[] f2 = BuildCryptoFrame(clientHello, 38, clientHello.Length - 38, 38);
        byte[] combined = new byte[f1.Length + f2.Length];
        Buffer.BlockCopy(f1, 0, combined, 0, f1.Length);
        Buffer.BlockCopy(f2, 0, combined, f1.Length, f2.Length);
        return combined;
    }

    private static byte[] BuildCryptoFrame(byte[] src, int srcOffset, int len, int streamOffset)
    {
        byte[] offVar = EncodeQuicVarInt(streamOffset);
        byte[] lenVar = EncodeQuicVarInt(len);
        byte[] frame = new byte[1 + offVar.Length + lenVar.Length + len];
        int o = 0;
        frame[o++] = 0x06; // CRYPTO frame
        Buffer.BlockCopy(offVar, 0, frame, o, offVar.Length);
        o += offVar.Length;
        Buffer.BlockCopy(lenVar, 0, frame, o, lenVar.Length);
        o += lenVar.Length;
        Buffer.BlockCopy(src, srcOffset, frame, o, len);
        return frame;
    }

    private static byte[] EncodeQuicVarInt(int value)
    {
        if (value < 0x40)
        {
            return [(byte)value];
        }
        if (value < 0x4000)
        {
            return [(byte)(0x40 | (value >> 8)), (byte)(value & 0xFF)];
        }
        return
        [
            (byte)(0x80 | ((value >> 24) & 0x3F)),
            (byte)((value >> 16) & 0xFF),
            (byte)((value >> 8) & 0xFF),
            (byte)(value & 0xFF)
        ];
    }
}
