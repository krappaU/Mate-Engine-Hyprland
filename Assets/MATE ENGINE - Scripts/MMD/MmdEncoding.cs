using System;
using System.Text;
using UnityEngine;

namespace MateEngine.Mmd
{
    /// <summary>
    /// The Shift-JIS (code page 932) names in .vmd files. Unity's Linux player comes without that code page, so its
    /// two-byte characters are in a table (Resources/MmdShiftJis.bytes: UTF-16, lead bytes 81-9F and E0-FC by trail bytes
    /// 40-FC). It is loaded at startup: motions are read on worker threads.
    /// </summary>
    internal static class MmdEncoding
    {
        const int Trails = 0xFD - 0x40;
        static byte[] table;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Load()
        {
            var asset = Resources.Load<TextAsset>("MmdShiftJis");
            table = asset != null ? asset.bytes : null;
            if (table == null || table.Length != (0x1F + 0x1D) * Trails * 2) Debug.LogError("[VMD] no Shift-JIS table: MMD dances won't move her");
        }

        public static string Decode(byte[] bytes, int offset, int length)
        {
            var text = new StringBuilder(length);
            for (int i = offset, end = offset + length; i < end; i++)
            {
                byte b = bytes[i];
                if (b == 0) break;
                if (b < 0x80) text.Append((char)b);
                else if (b >= 0xA1 && b <= 0xDF) text.Append((char)(0xFF61 + b - 0xA1)); // half-width kana
                else if (b >= 0x81 && b <= 0x9F || b >= 0xE0 && b <= 0xFC)
                {
                    // (names are cut at 15 bytes, in the middle of a character too)
                    if (++i >= end || bytes[i] == 0) break;
                    int row = b <= 0x9F ? b - 0x81 : b - 0xE0 + 0x1F, column = bytes[i] - 0x40;
                    int at = (row * Trails + column) * 2;
                    char c = column >= 0 && column < Trails && table != null && at + 1 < table.Length ? (char)(table[at] | table[at + 1] << 8) : '\0';
                    text.Append(c != '\0' ? c : '\uFFFD');
                }
                else text.Append('\uFFFD');
            }
            return text.ToString();
        }
    }
}
