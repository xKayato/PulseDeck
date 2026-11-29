using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace PulseDeck.Pairing
{
    /// <summary>Encodeur QR Code minimal (ISO/IEC 18004), mode octets, versions 1 à 40, sans dépendance.
    /// Écrit pour PulseDeck d'après la spécification et l'algorithme de référence de Project Nayuki.</summary>
    public sealed class QrCode
    {
        public enum Ecc { Low = 0, Medium = 1, Quartile = 2, High = 3 }

        private static readonly int[] FormatBits = { 1, 0, 3, 2 }; // L, M, Q, H

        private static readonly sbyte[,] EccPerBlock =
        {
            { -1, 7, 10, 15, 20, 26, 18, 20, 24, 30, 18, 20, 24, 26, 30, 22, 24, 28, 30, 28, 28, 28, 28, 30, 30, 26, 28, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30 },
            { -1, 10, 16, 26, 18, 24, 16, 18, 22, 22, 26, 30, 22, 22, 24, 24, 28, 28, 26, 26, 26, 26, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28 },
            { -1, 13, 22, 18, 26, 18, 24, 18, 22, 20, 24, 28, 26, 24, 20, 30, 24, 28, 28, 26, 30, 28, 30, 30, 30, 30, 28, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30 },
            { -1, 17, 28, 22, 16, 22, 28, 26, 26, 24, 28, 24, 28, 22, 24, 24, 30, 28, 28, 26, 28, 30, 24, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30 },
        };

        private static readonly sbyte[,] NumBlocks =
        {
            { -1, 1, 1, 1, 1, 1, 2, 2, 2, 2, 4, 4, 4, 4, 4, 6, 6, 6, 6, 7, 8, 8, 9, 9, 10, 12, 12, 12, 13, 14, 15, 16, 17, 18, 19, 19, 20, 21, 22, 24, 25 },
            { -1, 1, 1, 1, 2, 2, 4, 4, 4, 5, 5, 5, 8, 9, 9, 10, 10, 11, 13, 14, 16, 17, 17, 18, 20, 21, 23, 25, 26, 28, 29, 31, 33, 35, 37, 38, 40, 43, 45, 47, 49 },
            { -1, 1, 1, 2, 2, 4, 4, 6, 6, 8, 8, 8, 10, 12, 16, 12, 17, 16, 18, 21, 20, 23, 23, 25, 27, 29, 34, 34, 35, 38, 40, 43, 45, 48, 51, 53, 56, 59, 62, 65, 68 },
            { -1, 1, 1, 2, 4, 4, 4, 5, 6, 8, 8, 11, 11, 16, 16, 18, 16, 19, 21, 25, 25, 25, 34, 30, 32, 35, 37, 40, 42, 45, 48, 51, 54, 57, 60, 63, 66, 70, 74, 77, 81 },
        };

        public int Version { get; }
        public int Size { get; }
        public Ecc ErrorCorrection { get; }
        private readonly bool[,] _modules;   // [y, x]
        private readonly bool[,] _function;

        public bool this[int x, int y] => x >= 0 && y >= 0 && x < Size && y < Size && _modules[y, x];

        // --------------------------------------------------------------- encodage
        public static QrCode EncodeText(string text, Ecc ecc = Ecc.Medium) => EncodeBytes(Encoding.UTF8.GetBytes(text), ecc);

        public static QrCode EncodeBytes(byte[] data, Ecc ecc)
        {
            int version = 1, capacityBits = 0;
            for (; version <= 40; version++)
            {
                capacityBits = NumDataCodewords(version, ecc) * 8;
                int ccBits = version <= 9 ? 8 : 16;
                if (4 + ccBits + data.Length * 8 <= capacityBits) break;
            }
            if (version > 40) throw new ArgumentException("données trop longues pour un QR Code");

            var bits = new List<bool>();
            void Append(int val, int len) { for (int i = len - 1; i >= 0; i--) bits.Add(((val >> i) & 1) != 0); }
            Append(0x4, 4);                                   // mode octets
            Append(data.Length, version <= 9 ? 8 : 16);
            foreach (byte b in data) Append(b, 8);
            Append(0, Math.Min(4, capacityBits - bits.Count)); // terminateur
            Append(0, (8 - bits.Count % 8) % 8);
            for (int pad = 0xEC; bits.Count < capacityBits; pad ^= 0xEC ^ 0x11) Append(pad, 8);

            var codewords = new byte[bits.Count / 8];
            for (int i = 0; i < bits.Count; i++) if (bits[i]) codewords[i >> 3] |= (byte)(1 << (7 - (i & 7)));
            return new QrCode(version, ecc, codewords);
        }

        private QrCode(int version, Ecc ecc, byte[] dataCodewords)
        {
            Version = version;
            ErrorCorrection = ecc;
            Size = version * 4 + 17;
            _modules = new bool[Size, Size];
            _function = new bool[Size, Size];
            DrawFunctionPatterns();
            DrawCodewords(AddEccAndInterleave(dataCodewords));

            int bestMask = 0;
            long bestPenalty = long.MaxValue;
            for (int m = 0; m < 8; m++)
            {
                ApplyMask(m);
                DrawFormatBits(m);
                long p = Penalty();
                if (p < bestPenalty) { bestPenalty = p; bestMask = m; }
                ApplyMask(m); // annulation (XOR)
            }
            ApplyMask(bestMask);
            DrawFormatBits(bestMask);
        }

        // --------------------------------------------------- motifs de fonction
        private void SetFunction(int x, int y, bool dark)
        {
            _modules[y, x] = dark;
            _function[y, x] = true;
        }

        private void DrawFunctionPatterns()
        {
            for (int i = 0; i < Size; i++)
            {
                SetFunction(6, i, i % 2 == 0);
                SetFunction(i, 6, i % 2 == 0);
            }
            DrawFinder(3, 3);
            DrawFinder(Size - 4, 3);
            DrawFinder(3, Size - 4);

            var pos = AlignmentPositions();
            int n = pos.Length;
            for (int i = 0; i < n; i++)
                for (int j = 0; j < n; j++)
                    if (!((i == 0 && j == 0) || (i == 0 && j == n - 1) || (i == n - 1 && j == 0)))
                        DrawAlignment(pos[i], pos[j]);

            DrawFormatBits(0); // réserve la zone
            DrawVersion();
        }

        private void DrawFinder(int x, int y)
        {
            for (int dy = -4; dy <= 4; dy++)
                for (int dx = -4; dx <= 4; dx++)
                {
                    int dist = Math.Max(Math.Abs(dx), Math.Abs(dy));
                    int xx = x + dx, yy = y + dy;
                    if (xx >= 0 && xx < Size && yy >= 0 && yy < Size) SetFunction(xx, yy, dist != 2 && dist != 4);
                }
        }

        private void DrawAlignment(int x, int y)
        {
            for (int dy = -2; dy <= 2; dy++)
                for (int dx = -2; dx <= 2; dx++)
                    SetFunction(x + dx, y + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
        }

        private int[] AlignmentPositions()
        {
            if (Version == 1) return new int[0];
            int num = Version / 7 + 2;
            int step = Version == 32 ? 26 : (Version * 4 + num * 2 + 1) / (num * 2 - 2) * 2;
            var result = new int[num];
            result[0] = 6;
            for (int i = num - 1, pos = Size - 7; i >= 1; i--, pos -= step) result[i] = pos;
            return result;
        }

        private void DrawFormatBits(int mask)
        {
            int data = FormatBits[(int)ErrorCorrection] << 3 | mask;
            int rem = data;
            for (int i = 0; i < 10; i++) rem = (rem << 1) ^ ((rem >> 9) * 0x537);
            int bits = (data << 10 | rem) ^ 0x5412;

            for (int i = 0; i <= 5; i++) SetFunction(8, i, Bit(bits, i));
            SetFunction(8, 7, Bit(bits, 6));
            SetFunction(8, 8, Bit(bits, 7));
            SetFunction(7, 8, Bit(bits, 8));
            for (int i = 9; i < 15; i++) SetFunction(14 - i, 8, Bit(bits, i));

            for (int i = 0; i < 8; i++) SetFunction(Size - 1 - i, 8, Bit(bits, i));
            for (int i = 8; i < 15; i++) SetFunction(8, Size - 15 + i, Bit(bits, i));
            SetFunction(8, Size - 8, true); // module sombre fixe
        }

        private void DrawVersion()
        {
            if (Version < 7) return;
            int rem = Version;
            for (int i = 0; i < 12; i++) rem = (rem << 1) ^ ((rem >> 11) * 0x1F25);
            int bits = Version << 12 | rem;
            for (int i = 0; i < 18; i++)
            {
                bool bit = Bit(bits, i);
                int a = Size - 11 + i % 3, b = i / 3;
                SetFunction(a, b, bit);
                SetFunction(b, a, bit);
            }
        }

        private static bool Bit(int x, int i) => ((x >> i) & 1) != 0;

        // ---------------------------------------------------- correction d'erreurs
        private static int NumRawDataModules(int ver)
        {
            int result = (16 * ver + 128) * ver + 64;
            if (ver >= 2)
            {
                int numAlign = ver / 7 + 2;
                result -= (25 * numAlign - 10) * numAlign - 55;
                if (ver >= 7) result -= 36;
            }
            return result;
        }

        private static int NumDataCodewords(int ver, Ecc ecc) =>
            NumRawDataModules(ver) / 8 - EccPerBlock[(int)ecc, ver] * NumBlocks[(int)ecc, ver];

        private byte[] AddEccAndInterleave(byte[] data)
        {
            int numBlocks = NumBlocks[(int)ErrorCorrection, Version];
            int blockEccLen = EccPerBlock[(int)ErrorCorrection, Version];
            int rawCodewords = NumRawDataModules(Version) / 8;
            int numShortBlocks = numBlocks - rawCodewords % numBlocks;
            int shortBlockLen = rawCodewords / numBlocks;

            var divisor = RsDivisor(blockEccLen);
            var blocks = new List<byte[]>();
            for (int i = 0, k = 0; i < numBlocks; i++)
            {
                int datLen = shortBlockLen - blockEccLen + (i < numShortBlocks ? 0 : 1);
                var dat = new byte[datLen];
                Array.Copy(data, k, dat, 0, datLen);
                k += datLen;
                var ecc = RsRemainder(dat, divisor);
                var block = new byte[shortBlockLen + 1];
                Array.Copy(dat, 0, block, 0, datLen);
                // les blocs courts ont une case vide (ignorée à l'entrelacement)
                Array.Copy(ecc, 0, block, block.Length - blockEccLen, blockEccLen);
                blocks.Add(block);
            }

            var result = new List<byte>(rawCodewords);
            for (int i = 0; i < shortBlockLen + 1; i++)
                for (int j = 0; j < blocks.Count; j++)
                    if (i != shortBlockLen - blockEccLen || j >= numShortBlocks)
                        result.Add(blocks[j][i]);
            return result.ToArray();
        }

        private static byte[] RsDivisor(int degree)
        {
            var result = new byte[degree];
            result[degree - 1] = 1;
            int root = 1;
            for (int i = 0; i < degree; i++)
            {
                for (int j = 0; j < degree; j++)
                {
                    result[j] = GfMul(result[j], root);
                    if (j + 1 < degree) result[j] ^= result[j + 1];
                }
                root = GfMul(root, 0x02);
            }
            return result;
        }

        private static byte[] RsRemainder(byte[] data, byte[] divisor)
        {
            var result = new byte[divisor.Length];
            foreach (byte b in data)
            {
                int factor = b ^ result[0];
                Array.Copy(result, 1, result, 0, result.Length - 1);
                result[result.Length - 1] = 0;
                for (int i = 0; i < result.Length; i++) result[i] ^= GfMul(divisor[i], factor);
            }
            return result;
        }

        private static byte GfMul(int x, int y)
        {
            int z = 0;
            for (int i = 7; i >= 0; i--)
            {
                z = (z << 1) ^ ((z >> 7) * 0x11D);
                z ^= ((y >> i) & 1) * x;
            }
            return (byte)z;
        }

        // ------------------------------------------------------ placement / masque
        private void DrawCodewords(byte[] data)
        {
            int i = 0;
            for (int right = Size - 1; right >= 1; right -= 2)
            {
                if (right == 6) right = 5;
                for (int vert = 0; vert < Size; vert++)
                {
                    for (int j = 0; j < 2; j++)
                    {
                        int x = right - j;
                        bool upward = ((right + 1) & 2) == 0;
                        int y = upward ? Size - 1 - vert : vert;
                        if (!_function[y, x] && i < data.Length * 8)
                        {
                            _modules[y, x] = ((data[i >> 3] >> (7 - (i & 7))) & 1) != 0;
                            i++;
                        }
                    }
                }
            }
        }

        private void ApplyMask(int mask)
        {
            for (int y = 0; y < Size; y++)
                for (int x = 0; x < Size; x++)
                {
                    bool invert;
                    switch (mask)
                    {
                        case 0: invert = (x + y) % 2 == 0; break;
                        case 1: invert = y % 2 == 0; break;
                        case 2: invert = x % 3 == 0; break;
                        case 3: invert = (x + y) % 3 == 0; break;
                        case 4: invert = (x / 3 + y / 2) % 2 == 0; break;
                        case 5: invert = x * y % 2 + x * y % 3 == 0; break;
                        case 6: invert = (x * y % 2 + x * y % 3) % 2 == 0; break;
                        default: invert = ((x + y) % 2 + x * y % 3) % 2 == 0; break;
                    }
                    if (invert && !_function[y, x]) _modules[y, x] = !_modules[y, x];
                }
        }

        /// <summary>Pénalité simplifiée (séries, blocs 2×2, équilibre) : sert seulement à choisir
        /// le masque le plus lisible ; tous les masques donnent un code valide.</summary>
        private long Penalty()
        {
            long p = 0;
            for (int y = 0; y < Size; y++)
            {
                int runX = 1, runY = 1;
                for (int x = 1; x < Size; x++)
                {
                    if (_modules[y, x] == _modules[y, x - 1]) { if (++runX == 5) p += 3; else if (runX > 5) p++; } else runX = 1;
                    if (_modules[x, y] == _modules[x - 1, y]) { if (++runY == 5) p += 3; else if (runY > 5) p++; } else runY = 1;
                }
            }
            int dark = 0;
            for (int y = 0; y < Size; y++)
                for (int x = 0; x < Size; x++)
                {
                    if (_modules[y, x]) dark++;
                    if (x < Size - 1 && y < Size - 1)
                    {
                        bool c = _modules[y, x];
                        if (c == _modules[y, x + 1] && c == _modules[y + 1, x] && c == _modules[y + 1, x + 1]) p += 3;
                    }
                }
            int total = Size * Size;
            int k = (Math.Abs(dark * 20 - total * 10) + total - 1) / total - 1;
            return p + Math.Max(0, k) * 10;
        }

        // ------------------------------------------------------------------ rendu
        /// <summary>Image bitmap (pour la fenêtre d'appairage de la barre des tâches).</summary>
        public System.Drawing.Bitmap ToBitmap(int scale, int border = 4)
        {
            int dim = (Size + border * 2) * scale;
            var bmp = new System.Drawing.Bitmap(dim, dim);
            using (var g = System.Drawing.Graphics.FromImage(bmp))
            {
                g.Clear(System.Drawing.Color.White);
                for (int y = 0; y < Size; y++)
                    for (int x = 0; x < Size; x++)
                        if (_modules[y, x])
                            g.FillRectangle(System.Drawing.Brushes.Black, (x + border) * scale, (y + border) * scale, scale, scale);
            }
            return bmp;
        }

        /// <summary>SVG (modules noirs sur fond blanc, marge de 4 modules).</summary>
        public string ToSvg(int border = 4)
        {
            int dim = Size + border * 2;
            var sb = new StringBuilder();
            sb.Append("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 ").Append(dim).Append(' ').Append(dim)
              .Append("\" shape-rendering=\"crispEdges\"><rect width=\"100%\" height=\"100%\" fill=\"#fff\"/><path fill=\"#000\" d=\"");
            for (int y = 0; y < Size; y++)
                for (int x = 0; x < Size; x++)
                    if (_modules[y, x])
                        sb.Append('M').Append((x + border).ToString(CultureInfo.InvariantCulture)).Append(',')
                          .Append((y + border).ToString(CultureInfo.InvariantCulture)).Append("h1v1h-1z");
            sb.Append("\"/></svg>");
            return sb.ToString();
        }
    }
}
