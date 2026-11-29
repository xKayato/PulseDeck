using System;
using System.IO;
using PulseDeck.Pairing;
using Xunit;

namespace PulseDeck.Tests
{
    public class QrTests
    {
        [Theory]
        [InlineData("A", 1)]
        [InlineData("http://192.168.1.29:8787/auth?token=EXEMPLE-token-fictif-0123456789abcdefghijkl", 5)]
        public void VersionIsMinimal(string text, int expected) =>
            Assert.Equal(expected, QrCode.EncodeText(text, QrCode.Ecc.Medium).Version);

        [Fact]
        public void FinderPatternsAndDarkModule()
        {
            var qr = QrCode.EncodeText("PulseDeck");
            int s = qr.Size;
            Assert.Equal(qr.Version * 4 + 17, s);
            // coins des motifs de repérage
            Assert.True(qr[0, 0]); Assert.True(qr[s - 1, 0]); Assert.True(qr[0, s - 1]);
            Assert.False(qr[1, 1]); Assert.True(qr[3, 3]);
            Assert.True(qr[8, s - 8]); // module sombre obligatoire
        }

        /// <summary>Écrit des PNG dans %PULSEDECK_QR_OUT% (si défini) pour un décodage externe.</summary>
        [Fact]
        public void ExportSamplesForExternalDecoding()
        {
            string dir = Environment.GetEnvironmentVariable("PULSEDECK_QR_OUT");
            if (string.IsNullOrEmpty(dir)) return;
            Directory.CreateDirectory(dir);
            var samples = new[]
            {
                "A",
                "PulseDeck",
                "http://192.168.1.29:8787/auth?token=EXEMPLE-token-fictif-0123456789abcdefghijkl",
                new string('x', 150),
                new string('7', 300) + "é",
                new string('z', 1200),
            };
            for (int i = 0; i < samples.Length; i++)
                foreach (QrCode.Ecc ecc in Enum.GetValues(typeof(QrCode.Ecc)))
                {
                    var qr = QrCode.EncodeText(samples[i], ecc);
                    using (var bmp = qr.ToBitmap(4))
                        bmp.Save(Path.Combine(dir, $"s{i}_{ecc}_v{qr.Version}.png"));
                    File.WriteAllText(Path.Combine(dir, $"s{i}.txt"), samples[i]);
                }
        }
    }
}
