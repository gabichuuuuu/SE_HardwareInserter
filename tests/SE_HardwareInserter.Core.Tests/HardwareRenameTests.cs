using System;
using System.IO;
using FluentAssertions;
using SE_HardwareInserter.Core.Library;
using Xunit;

namespace SE_HardwareInserter.Core.Tests
{
    public sealed class HardwareRenameTests : IDisposable
    {
        private readonly string _assemblyDirectory;
        private readonly string _hardwareDirectory;
        private readonly string _current;

        public HardwareRenameTests()
        {
            _assemblyDirectory = Path.Combine(Path.GetTempPath(), "SE_HardwareInserterTests_" + Guid.NewGuid().ToString("N"));
            _hardwareDirectory = Path.Combine(_assemblyDirectory, "Hardware");
            Directory.CreateDirectory(_hardwareDirectory);
            _current = Path.Combine(_hardwareDirectory, "M8x30.par");
            File.WriteAllText(_current, "pieza");
        }

        public void Dispose()
        {
            if (Directory.Exists(_assemblyDirectory)) Directory.Delete(_assemblyDirectory, recursive: true);
        }

        [Fact]
        public void PlanTarget_NombreNuevo_DevuelveLaRutaEnHardware()
        {
            HardwareRename.PlanTarget(_assemblyDirectory, _current, "Tornillo-001")
                .Should().Be(Path.Combine(_hardwareDirectory, "Tornillo-001.par"));
        }

        [Theory]
        [InlineData("M8x30")]
        [InlineData("m8X30.PAR")]
        public void PlanTarget_MismoNombreAunqueCambienMayusculas_Rechaza(string requested)
        {
            Action action = () => HardwareRename.PlanTarget(_assemblyDirectory, _current, requested);

            action.Should().Throw<InvalidOperationException>().WithMessage("*already named*");
            File.ReadAllText(_current).Should().Be("pieza");
        }

        [Fact]
        public void PlanTarget_NombreQueYaExiste_RechazaSinTocarlo()
        {
            var existing = Path.Combine(_hardwareDirectory, "Otro.par");
            File.WriteAllText(existing, "otra pieza");

            Action action = () => HardwareRename.PlanTarget(_assemblyDirectory, _current, "Otro");

            action.Should().Throw<IOException>().WithMessage("*Otro.par*");
            File.ReadAllText(existing).Should().Be("otra pieza");
        }

        [Fact]
        public void PlanTarget_PiezaFueraDeHardware_Rechaza()
        {
            var outside = Path.Combine(_assemblyDirectory, "placa.par");
            File.WriteAllText(outside, "placa");

            Action action = () => HardwareRename.PlanTarget(_assemblyDirectory, outside, "Placa nueva");

            action.Should().Throw<InvalidOperationException>().WithMessage("*Hardware folder*");
        }

        [Fact]
        public void PlanTarget_PiezaEnSubcarpetaDeHardware_Rechaza()
        {
            var nested = Path.Combine(_hardwareDirectory, ".se-hardware-inserter", "abc", "M8x30.par");
            Directory.CreateDirectory(Path.GetDirectoryName(nested)!);
            File.WriteAllText(nested, "pieza antigua");

            Action action = () => HardwareRename.PlanTarget(_assemblyDirectory, nested, "Nuevo");

            action.Should().Throw<InvalidOperationException>();
        }

        [Fact]
        public void PlanTarget_NombreInvalido_RechazaConElMensajeDeValidacion()
        {
            Action action = () => HardwareRename.PlanTarget(_assemblyDirectory, _current, "a/b");

            action.Should().Throw<ArgumentException>();
        }

        [Fact]
        public void PlanTarget_EnsamblajeSinGuardar_Rechaza()
        {
            Action action = () => HardwareRename.PlanTarget(string.Empty, _current, "Nuevo");

            action.Should().Throw<InvalidOperationException>().WithMessage("*Save the assembly*");
        }
    }
}
