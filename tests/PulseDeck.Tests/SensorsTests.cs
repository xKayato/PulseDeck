using System.Collections.Generic;
using PulseDeck.Core;
using PulseDeck.Sensors;
using Xunit;

namespace PulseDeck.Tests
{
    public class SensorsTests
    {
        private static GpuDevice Gpu(string id, bool integrated, double vram) =>
            new GpuDevice { Id = id, Name = id, Integrated = integrated, DedicatedMb = vram, Luid = "luid_" + id };

        [Fact]
        public void FirstSourceWins()
        {
            var f = new SensorFrame(new GpuDevice[0]);
            SensorFrame.Fill(ref f.CpuData.Temp, 50, f.CpuData.Src, "temp", "Afterburner");
            SensorFrame.Fill(ref f.CpuData.Temp, 70, f.CpuData.Src, "temp", "HWiNFO");
            SensorFrame.Fill(ref f.CpuData.Load, double.NaN, f.CpuData.Src, "load", "X");
            Assert.Equal(50, f.CpuData.Temp);
            Assert.Equal("Afterburner", f.CpuData.Src["temp"]);
            Assert.Null(f.CpuData.Load);
        }

        [Fact]
        public void DefaultGpuIsDedicatedWithMostVram()
        {
            var list = new List<GpuDevice> { Gpu("igpu", true, 512), Gpu("small", false, 4096), Gpu("big", false, 10240) };
            Assert.Equal("big", GpuEnumerator.PickDefault(list).Id);
            Assert.Equal("igpu", GpuEnumerator.PickDefault(new List<GpuDevice> { Gpu("igpu", true, 512) }).Id);
            Assert.Null(GpuEnumerator.PickDefault(new List<GpuDevice>()));
        }

        [Fact]
        public void PdhEngineInstanceParsing()
        {
            Assert.True(PdhGpuProvider.ParseEngine("pid_1234_luid_0x00000000_0x0000D1A3_phys_0_eng_3_engtype_3D", out var luid, out var engine));
            Assert.Equal("luid_0x00000000_0x0000D1A3", luid);
            Assert.Equal("luid_0x00000000_0x0000D1A3_phys_0_eng_3", engine);
            Assert.False(PdhGpuProvider.ParseEngine("garbage", out _, out _));
        }

        [Fact]
        public void HistoryKeepsLastNSamples()
        {
            var h = new History(30);
            var gpu = Gpu("g", false, 1000);
            for (int i = 0; i < 40; i++)
            {
                var f = new SensorFrame(new[] { gpu }) { SelectedGpuId = "g" };
                f.CpuData.Load = i;
                f.Gpus[0].VramUsedMb = 500;
                h.Push(f);
            }
            var snap = h.Snapshot();
            var cpu = (List<object>)snap.Obj("series")["cpu.load"];
            Assert.Equal(30, cpu.Count);
            Assert.Equal(10.0, cpu[0]);
            Assert.Equal(39.0, cpu[29]);
            Assert.Equal(50.0, ((List<object>)snap.Obj("series")["vram.pct"])[0]);
            Assert.Null(((List<object>)snap.Obj("series")["fps"])[0]);
        }
    }
}
