using System.Text;

namespace WwanSmsToolkit.Interop;

public class DecodedSmsPdu
{
    public string Sender { get; set; } = string.Empty;
    public DateTime Timestamp { get; set; } = DateTime.Now;
    public string Body { get; set; } = string.Empty;
    public string Encoding { get; set; } = "GSM";
    public bool IsMultipart { get; set; }
    public int ConcatRef { get; set; }
    public int TotalParts { get; set; } = 1;
    public int PartNumber { get; set; } = 1;
    public bool IsStatusReport { get; set; }
}

public class EncodedSmsPdu
{
    public string PduHex { get; set; } = string.Empty;
    public byte TpduLength { get; set; }
}

/// <summary>
/// 3GPP TS 23.040 标准 SMS PDU 编解码器（支持 GSM-7 / UCS-2 中文 / 8-bit 及长短信 UDH 拼接与拆分）。
/// </summary>
public static class PduCodec
{
    private const string Gsm7Basic =
        "@£$¥èéùìòÇ\nØø\rÅåΔ_ΦΓΛΩΠΨΣΘΞ\x1BÆæßÉ !\"#¤%&'()*+,-./0123456789:;<=>?¡ABCDEFGHIJKLMNOPQRSTUVWXYZÄÖÑÜ§¿abcdefghijklmnopqrstuvwxyzäöñüà";

    private static readonly Dictionary<char, char> Gsm7ExtDecode = new()
    {
        ['\x0A'] = '\f', ['\x14'] = '^', ['\x28'] = '{', ['\x29'] = '}',
        ['\x2F'] = '\\', ['\x3C'] = '[', ['\x3D'] = '~', ['\x3E'] = ']',
        ['\x40'] = '|', ['\x65'] = '€'
    };

    private static readonly Dictionary<char, byte> Gsm7ExtEncode = new()
    {
        ['\f'] = 0x0A, ['^'] = 0x14, ['{'] = 0x28, ['}'] = 0x29,
        ['\\'] = 0x2F, ['['] = 0x3C, ['~'] = 0x3D, [']'] = 0x3E,
        ['|'] = 0x40, ['€'] = 0x65
    };

    public static (string EncodingName, int CharCount, int PartsCount) AnalyzeMessage(string text)
    {
        if (string.IsNullOrEmpty(text))
            return ("GSM-7", 0, 1);

        bool isGsm7 = CanEncodeGsm7(text, out int septets);
        if (isGsm7)
        {
            int parts = septets <= 160 ? 1 : (int)Math.Ceiling(septets / 153.0);
            return ("GSM-7", septets, Math.Max(1, parts));
        }
        else
        {
            int len = text.Length;
            int parts = len <= 70 ? 1 : (int)Math.Ceiling(len / 67.0);
            return ("UCS-2", len, Math.Max(1, parts));
        }
    }

    public static bool CanEncodeGsm7(string text, out int septetCount)
    {
        septetCount = 0;
        foreach (char c in text)
        {
            if (Gsm7Basic.IndexOf(c) >= 0 && c != '\x1B')
            {
                septetCount += 1;
            }
            else if (Gsm7ExtEncode.ContainsKey(c))
            {
                septetCount += 2;
            }
            else
            {
                return false;
            }
        }
        return true;
    }

    public static List<EncodedSmsPdu> EncodeSubmitPdus(string phoneNumber, string text, bool requestStatusReport = false)
    {
        var result = new List<EncodedSmsPdu>();
        bool useGsm7 = CanEncodeGsm7(text, out int totalSeptets);
        string cleanedNumber = phoneNumber.Trim();
        bool isInternational = cleanedNumber.StartsWith('+');
        string digits = new string(cleanedNumber.Where(char.IsDigit).ToArray());

        if (string.IsNullOrEmpty(digits))
            throw new ArgumentException("收件人号码无效");

        byte tonNpi = isInternational ? (byte)0x91 : (byte)0x81;
        string encodedDa = EncodeSemiOctets(digits);
        byte daLen = (byte)digits.Length;

        if (useGsm7)
        {
            var septets = ToGsm7Septets(text);
            if (septets.Count <= 160)
            {
                byte pduType = (byte)(0x11 | (requestStatusReport ? 0x20 : 0x00));
                var tpdu = BuildSubmitTpdu(pduType, 0x00, daLen, tonNpi, encodedDa, 0x00, 0x00, (byte)septets.Count, PackGsm7(septets, 0));
                result.Add(new EncodedSmsPdu { PduHex = "00" + tpdu, TpduLength = (byte)(tpdu.Length / 2) });
            }
            else
            {
                byte refNum = (byte)Random.Shared.Next(1, 255);
                var chunks = SplitList(septets, 153);
                for (int i = 0; i < chunks.Count; i++)
                {
                    byte[] udh = { 0x05, 0x00, 0x03, refNum, (byte)chunks.Count, (byte)(i + 1) };
                    byte[] packed = PackGsm7(chunks[i], 1); // 6 bytes UDH = 48 bits -> 49 bits (1 fill bit)
                    byte[] ud = new byte[udh.Length + packed.Length];
                    Buffer.BlockCopy(udh, 0, ud, 0, udh.Length);
                    Buffer.BlockCopy(packed, 0, ud, udh.Length, packed.Length);
                    byte udl = (byte)(7 + chunks[i].Count);
                    byte pduType = (byte)(0x51 | (requestStatusReport ? 0x20 : 0x00)); // UDHI=1
                    var tpdu = BuildSubmitTpdu(pduType, 0x00, daLen, tonNpi, encodedDa, 0x00, 0x00, udl, ud);
                    result.Add(new EncodedSmsPdu { PduHex = "00" + tpdu, TpduLength = (byte)(tpdu.Length / 2) });
                }
            }
        }
        else
        {
            if (text.Length <= 70)
            {
                byte[] ud = Encoding.BigEndianUnicode.GetBytes(text);
                byte pduType = (byte)(0x11 | (requestStatusReport ? 0x20 : 0x00));
                var tpdu = BuildSubmitTpdu(pduType, 0x00, daLen, tonNpi, encodedDa, 0x00, 0x08, (byte)ud.Length, ud);
                result.Add(new EncodedSmsPdu { PduHex = "00" + tpdu, TpduLength = (byte)(tpdu.Length / 2) });
            }
            else
            {
                byte refNum = (byte)Random.Shared.Next(1, 255);
                var chunks = new List<string>();
                for (int i = 0; i < text.Length; i += 67)
                    chunks.Add(text.Substring(i, Math.Min(67, text.Length - i)));

                for (int i = 0; i < chunks.Count; i++)
                {
                    byte[] udh = { 0x05, 0x00, 0x03, refNum, (byte)chunks.Count, (byte)(i + 1) };
                    byte[] payload = Encoding.BigEndianUnicode.GetBytes(chunks[i]);
                    byte[] ud = new byte[udh.Length + payload.Length];
                    Buffer.BlockCopy(udh, 0, ud, 0, udh.Length);
                    Buffer.BlockCopy(payload, 0, ud, udh.Length, payload.Length);
                    byte pduType = (byte)(0x51 | (requestStatusReport ? 0x20 : 0x00)); // UDHI=1
                    var tpdu = BuildSubmitTpdu(pduType, 0x00, daLen, tonNpi, encodedDa, 0x00, 0x08, (byte)ud.Length, ud);
                    result.Add(new EncodedSmsPdu { PduHex = "00" + tpdu, TpduLength = (byte)(tpdu.Length / 2) });
                }
            }
        }

        return result;
    }

    public static DecodedSmsPdu DecodePdu(string pduHex)
    {
        var res = new DecodedSmsPdu();
        if (string.IsNullOrWhiteSpace(pduHex)) return res;

        byte[] bytes = Convert.FromHexString(pduHex.Trim());
        int pos = 0;

        // 1. SMSC 长度与跳过
        int smscLen = bytes[pos++];
        pos += smscLen;
        if (pos >= bytes.Length) return res;

        // 2. First Octet (TP-MTI, TP-UDHI)
        byte firstOctet = bytes[pos++];
        int mti = firstOctet & 0x03;
        bool hasUdhi = (firstOctet & 0x40) != 0;

        if (mti == 2)
        {
            res.IsStatusReport = true;
            res.Body = "[短信送达报告]";
            return res;
        }

        // 若为 SMS-SUBMIT (mti == 1) 跳过 TP-MR
        if (mti == 1 && pos < bytes.Length)
            pos++;

        // 3. 发送方 / 接收方号码
        if (pos + 2 > bytes.Length) return res;
        int addrDigits = bytes[pos++];
        byte addrType = bytes[pos++];
        int addrBytes = (addrDigits + 1) / 2;
        if (pos + addrBytes > bytes.Length) return res;

        if ((addrType & 0x70) == 0x50) // Alphanumeric (GSM-7)
        {
            int septetLen = (addrDigits * 4) / 7;
            res.Sender = UnpackGsm7(bytes, pos, addrBytes, septetLen, 0);
        }
        else
        {
            string num = DecodeSemiOctets(bytes, pos, addrBytes, addrDigits);
            res.Sender = ((addrType & 0x70) == 0x10) ? "+" + num : num;
        }
        pos += addrBytes;

        // 4. TP-PID & TP-DCS
        if (pos + 2 > bytes.Length) return res;
        pos++; // PID
        byte dcs = bytes[pos++];

        // 5. 时间戳 (仅 SMS-DELIVER 有 7 字节 SCTS)
        if (mti == 0 && pos + 7 <= bytes.Length)
        {
            res.Timestamp = DecodeTimestamp(bytes, pos);
            pos += 7;
        }
        else if (mti == 1)
        {
            int vpf = (firstOctet >> 3) & 0x03;
            if (vpf == 2) pos += 1;
            else if (vpf == 1 || vpf == 3) pos += 7;
        }

        // 6. TP-UDL & TP-UD
        if (pos >= bytes.Length) return res;
        int udl = bytes[pos++];

        int udhByteLen = 0;
        if (hasUdhi && pos < bytes.Length)
        {
            int udhl = bytes[pos];
            udhByteLen = 1 + udhl;
            ParseUdh(bytes, pos + 1, udhl, res);
        }

        int alphabet = (dcs & 0x0C) >> 2;
        if ((dcs & 0xF0) == 0xF0) alphabet = ((dcs & 0x04) != 0) ? 1 : 0;

        if (alphabet == 2) // UCS-2 (UTF-16BE)
        {
            res.Encoding = "UCS-2";
            int textStart = pos + udhByteLen;
            int textLen = Math.Min(udl - udhByteLen, bytes.Length - textStart);
            if (textLen > 0)
                res.Body = Encoding.BigEndianUnicode.GetString(bytes, textStart, textLen);
        }
        else if (alphabet == 1) // 8-bit
        {
            res.Encoding = "8-bit";
            int textStart = pos + udhByteLen;
            int textLen = Math.Min(udl - udhByteLen, bytes.Length - textStart);
            if (textLen > 0)
                res.Body = Encoding.UTF8.GetString(bytes, textStart, textLen);
        }
        else // GSM-7
        {
            res.Encoding = "GSM-7";
            int skipSeptets = 0;
            int fillBits = 0;
            if (udhByteLen > 0)
            {
                int totalBits = udhByteLen * 8;
                fillBits = (7 - (totalBits % 7)) % 7;
                skipSeptets = (totalBits + fillBits) / 7;
            }
            int charSeptets = Math.Max(0, udl - skipSeptets);
            int startByte = pos + udhByteLen;
            int availBytes = Math.Max(0, bytes.Length - startByte);
            res.Body = UnpackGsm7(bytes, startByte, availBytes, charSeptets, fillBits);
        }

        return res;
    }

    private static void ParseUdh(byte[] bytes, int start, int len, DecodedSmsPdu res)
    {
        int end = Math.Min(bytes.Length, start + len);
        int i = start;
        while (i + 2 <= end)
        {
            byte iei = bytes[i++];
            byte iedl = bytes[i++];
            if (i + iedl > end) break;
            if (iei == 0x00 && iedl == 3)
            {
                res.IsMultipart = true;
                res.ConcatRef = bytes[i];
                res.TotalParts = bytes[i + 1];
                res.PartNumber = bytes[i + 2];
            }
            else if (iei == 0x08 && iedl == 4)
            {
                res.IsMultipart = true;
                res.ConcatRef = (bytes[i] << 8) | bytes[i + 1];
                res.TotalParts = bytes[i + 2];
                res.PartNumber = bytes[i + 3];
            }
            i += iedl;
        }
    }

    private static string BuildSubmitTpdu(byte pduType, byte mr, byte daLen, byte tonNpi, string encodedDa, byte pid, byte dcs, byte udl, byte[] ud)
    {
        var sb = new StringBuilder();
        sb.Append(pduType.ToString("X2"));
        sb.Append(mr.ToString("X2"));
        sb.Append(daLen.ToString("X2"));
        sb.Append(tonNpi.ToString("X2"));
        sb.Append(encodedDa);
        sb.Append(pid.ToString("X2"));
        sb.Append(dcs.ToString("X2"));
        sb.Append("A7"); // VP = 24 hours
        sb.Append(udl.ToString("X2"));
        sb.Append(Convert.ToHexString(ud));
        return sb.ToString();
    }

    private static string EncodeSemiOctets(string digits)
    {
        if (digits.Length % 2 != 0) digits += "F";
        var sb = new StringBuilder(digits.Length);
        for (int i = 0; i < digits.Length; i += 2)
        {
            sb.Append(digits[i + 1]);
            sb.Append(digits[i]);
        }
        return sb.ToString();
    }

    private static string DecodeSemiOctets(byte[] bytes, int start, int byteCount, int digitCount)
    {
        var sb = new StringBuilder(digitCount);
        for (int i = 0; i < byteCount; i++)
        {
            byte b = bytes[start + i];
            int lo = b & 0x0F;
            int hi = (b >> 4) & 0x0F;
            if (lo <= 9) sb.Append((char)('0' + lo));
            if (sb.Length < digitCount && hi <= 9) sb.Append((char)('0' + hi));
        }
        return sb.ToString();
    }

    private static DateTime DecodeTimestamp(byte[] bytes, int pos)
    {
        try
        {
            int Dec(byte b) => (b & 0x0F) * 10 + ((b >> 4) & 0x0F);
            int year = 2000 + Dec(bytes[pos]);
            int month = Math.Clamp(Dec(bytes[pos + 1]), 1, 12);
            int day = Math.Clamp(Dec(bytes[pos + 2]), 1, 31);
            int hour = Math.Clamp(Dec(bytes[pos + 3]), 0, 23);
            int minute = Math.Clamp(Dec(bytes[pos + 4]), 0, 59);
            int second = Math.Clamp(Dec(bytes[pos + 5]), 0, 59);
            return new DateTime(year, month, day, hour, minute, second, DateTimeKind.Local);
        }
        catch
        {
            return DateTime.Now;
        }
    }

    private static List<byte> ToGsm7Septets(string text)
    {
        var list = new List<byte>();
        foreach (char c in text)
        {
            int idx = Gsm7Basic.IndexOf(c);
            if (idx >= 0 && c != '\x1B')
            {
                list.Add((byte)idx);
            }
            else if (Gsm7ExtEncode.TryGetValue(c, out byte ext))
            {
                list.Add(0x1B);
                list.Add(ext);
            }
            else
            {
                list.Add((byte)'?');
            }
        }
        return list;
    }

    private static byte[] PackGsm7(List<byte> septets, int fillBits)
    {
        int totalBits = fillBits + septets.Count * 7;
        int byteCount = (totalBits + 7) / 8;
        byte[] output = new byte[byteCount];
        int bitPos = fillBits;
        foreach (byte s in septets)
        {
            int byteIdx = bitPos / 8;
            int bitOffset = bitPos % 8;
            output[byteIdx] |= (byte)((s << bitOffset) & 0xFF);
            if (bitOffset > 1 && byteIdx + 1 < byteCount)
                output[byteIdx + 1] |= (byte)(s >> (8 - bitOffset));
            bitPos += 7;
        }
        return output;
    }

    private static string UnpackGsm7(byte[] bytes, int start, int byteCount, int septetCount, int fillBits)
    {
        var sb = new StringBuilder(septetCount);
        bool escape = false;
        int bitPos = fillBits;
        int maxBits = byteCount * 8;
        for (int i = 0; i < septetCount; i++)
        {
            if (bitPos + 7 > maxBits) break;
            int byteIdx = start + (bitPos / 8);
            int bitOffset = bitPos % 8;
            int val = (bytes[byteIdx] >> bitOffset) & 0x7F;
            if (bitOffset > 1 && byteIdx + 1 < bytes.Length)
                val |= (bytes[byteIdx + 1] << (8 - bitOffset)) & 0x7F;
            bitPos += 7;

            if (escape)
            {
                sb.Append(Gsm7ExtDecode.TryGetValue((char)val, out char ec) ? ec : ' ');
                escape = false;
            }
            else if (val == 0x1B)
            {
                escape = true;
            }
            else if (val < Gsm7Basic.Length)
            {
                sb.Append(Gsm7Basic[val]);
            }
        }
        return sb.ToString();
    }

    private static List<List<byte>> SplitList(List<byte> source, int chunkSize)
    {
        var result = new List<List<byte>>();
        for (int i = 0; i < source.Count; i += chunkSize)
            result.Add(source.GetRange(i, Math.Min(chunkSize, source.Count - i)));
        return result;
    }
}
