using System;
using FluentAssertions;
using SE_HardwareInserter.Core.Library;
using Xunit;

namespace SE_HardwareInserter.Core.Tests
{
    public class HardwareFileNameTests
    {
        [Theory]
        [InlineData("Tornillo-001", "Tornillo-001.par")]
        [InlineData("  Tornillo-001.par  ", "Tornillo-001.par")]
        [InlineData("Tornillo.PAR", "Tornillo.par")]
        [InlineData("M8x30 ISO 4762", "M8x30 ISO 4762.par")]
        public void Normalize_NombreValido_DevuelveUnaSolaExtensionPar(string input, string expected)
        {
            HardwareFileName.Normalize(input).Should().Be(expected);
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData(".par")]
        [InlineData("a/b")]
        [InlineData("a\\b")]
        [InlineData("..\\fuera")]
        [InlineData("a:b")]
        [InlineData("a*b")]
        [InlineData("a?b")]
        [InlineData("a\"b")]
        [InlineData("a<b")]
        [InlineData("a|b")]
        [InlineData("CON")]
        [InlineData("nul.par")]
        [InlineData("com1.txt")]
        [InlineData("acaba.")]
        [InlineData(".oculto")]
        public void Normalize_NombreInvalido_Rechaza(string input)
        {
            Action action = () => HardwareFileName.Normalize(input);

            action.Should().Throw<ArgumentException>();
        }
    }
}
