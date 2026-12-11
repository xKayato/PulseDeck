using System.Collections.Generic;
using PulseDeck.Sensors;
using Xunit;

namespace PulseDeck.Tests
{
    /// <summary>Choix des disques surveillés : instances PDH « PhysicalDisk » (« 1 D: », « 0 C: E: »…).</summary>
    public class DriveFilterTests
    {
        private static readonly HashSet<string> OnlyC = new HashSet<string> { "C" };

        [Theory]
        [InlineData("0 C:", true)]
        [InlineData("0 C: E:", true)]        // plusieurs partitions sur le même disque
        [InlineData("1 D:", false)]          // disque dur exclu : jamais additionné
        [InlineData("3 J:", false)]
        [InlineData("4", false)]             // disque sans lettre : exclu quand une sélection existe
        [InlineData("_Total", false)]        // total de Windows : jamais utilisé (il inclurait les disques exclus)
        public void SelectionIsRespected(string instance, bool kept) => Assert.Equal(kept, NetDiskProvider.Keep(instance, OnlyC));

        [Theory]
        [InlineData("0 C:", true)]
        [InlineData("4", true)]
        [InlineData("_Total", false)]
        public void WithoutSelectionAllDisksAreKept(string instance, bool kept) => Assert.Equal(kept, NetDiskProvider.Keep(instance, null));

        [Fact]
        public void LowercaseLettersMatch() => Assert.True(NetDiskProvider.Keep("2 g:", new HashSet<string> { "G" }));
    }
}
