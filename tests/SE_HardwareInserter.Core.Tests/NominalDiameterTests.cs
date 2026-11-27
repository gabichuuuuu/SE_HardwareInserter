using FluentAssertions;
using SE_HardwareInserter.Core.Geometry;
using Xunit;

namespace SE_HardwareInserter.Core.Tests
{
    public class NominalDiameterTests
    {
        [Theory]
        [InlineData("16.000", 16.0)]
        [InlineData("16,5", 16.5)]
        [InlineData(" 8 ", 8.0)]
        [InlineData("M16", 16.0)]
        [InlineData("M 16x100", 16.0)]
        [InlineData("Ø12 mm", 12.0)]
        [InlineData("6.8mm", 6.8)]
        public void TryParse_TextoConDiametro_DevuelveMilimetros(string text, double expected)
        {
            NominalDiameter.TryParse(text).Should().BeApproximately(expected, 1e-9);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("ISO 4014")]
        [InlineData("0")]
        [InlineData("-8")]
        [InlineData("5000")]
        [InlineData(".5")]
        public void TryParse_TextoSinDiametroValido_DevuelveNull(string? text)
        {
            NominalDiameter.TryParse(text).Should().BeNull();
        }
    }
}
