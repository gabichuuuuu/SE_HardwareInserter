using System;
using System.IO;
using FluentAssertions;
using SE_HardwareInserter.Core.Preferences;
using Xunit;

namespace SE_HardwareInserter.Core.Tests
{
    public sealed class LibraryDefaultsTests : IDisposable
    {
        private const string VariableName = "SE_HARDWARE_INSERTER_TEST_ROOT";
        private readonly string _root;

        public LibraryDefaultsTests()
        {
            _root = Path.Combine(Path.GetTempPath(), "se-hi-defaults-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
        }

        public void Dispose()
        {
            Environment.SetEnvironmentVariable(VariableName, null);
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }

        [Fact]
        public void ReadDefaultRootPath_ExpandeVariablesDeEntornoPorUsuario()
        {
            Environment.SetEnvironmentVariable(VariableName, _root);
            var defaults = WriteDefaults("{\"defaultRootPath\":\"%" + VariableName + "%\\\\Libreria\\\\Hardware\"}");

            var result = LibraryDefaults.ReadDefaultRootPath(defaults);

            result.Should().Be(Path.Combine(_root, "Libreria", "Hardware"));
        }

        [Theory]
        [InlineData("{\"defaultRootPath\":\"%SE_HI_VARIABLE_QUE_NO_EXISTE%\\\\Hardware\"}")]
        [InlineData("{\"defaultRootPath\":\"Hardware\\\\Relativa\"}")]
        [InlineData("{\"defaultRootPath\":\"\"}")]
        [InlineData("{}")]
        [InlineData("no es json")]
        public void ReadDefaultRootPath_ValorNoUtilizable_DevuelveNull(string content)
        {
            LibraryDefaults.ReadDefaultRootPath(WriteDefaults(content)).Should().BeNull();
        }

        [Fact]
        public void ReadDefaultRootPath_SinArchivo_DevuelveNull()
        {
            LibraryDefaults.ReadDefaultRootPath(Path.Combine(_root, "defaults.json")).Should().BeNull();
        }

        [Fact]
        public void ResolveInitialRoot_CarpetaGuardadaExistente_Prevalece()
        {
            var saved = Directory.CreateDirectory(Path.Combine(_root, "guardada")).FullName;
            var installed = Directory.CreateDirectory(Path.Combine(_root, "instalacion")).FullName;

            LibraryDefaults.ResolveInitialRoot(saved, installed).Should().Be(saved);
        }

        [Fact]
        public void ResolveInitialRoot_SinCarpetaGuardadaValida_UsaLaDeLaInstalacion()
        {
            var installed = Directory.CreateDirectory(Path.Combine(_root, "instalacion")).FullName;

            LibraryDefaults.ResolveInitialRoot(Path.Combine(_root, "borrada"), installed).Should().Be(installed);
            LibraryDefaults.ResolveInitialRoot(string.Empty, installed).Should().Be(installed);
        }

        [Fact]
        public void ResolveInitialRoot_NingunaCarpetaExiste_DevuelveNull()
        {
            LibraryDefaults.ResolveInitialRoot(null, Path.Combine(_root, "no-existe")).Should().BeNull();
        }

        [Fact]
        public void ReadDiameterPropertyNames_SinConfiguracion_UsaElSimboloNormalizado()
        {
            LibraryDefaults.ReadDiameterPropertyNames(WriteDefaults("{}")).Should().Equal("d");
            LibraryDefaults.ReadDiameterPropertyNames(Path.Combine(_root, "no-existe.json")).Should().Equal("d");
            LibraryDefaults.ReadDiameterPropertyNames(WriteDefaults("no es json")).Should().Equal("d");
        }

        [Fact]
        public void ReadDiameterPropertyNames_ListaConfigurada_SeRespetaSinVaciosNiDuplicados()
        {
            var defaults = WriteDefaults("{\"diameterPropertyNames\":[\" Diametro \",\"\",\"d\",\"D\"]}");

            LibraryDefaults.ReadDiameterPropertyNames(defaults).Should().Equal("Diametro", "d");
        }

        [Fact]
        public void ReadCheckForUpdates_SoloFalseLoDesactiva()
        {
            LibraryDefaults.ReadCheckForUpdates(Path.Combine(_root, "no-existe.json")).Should().BeTrue();
            LibraryDefaults.ReadCheckForUpdates(WriteDefaults("{}")).Should().BeTrue();
            LibraryDefaults.ReadCheckForUpdates(WriteDefaults("no es json")).Should().BeTrue();
            LibraryDefaults.ReadCheckForUpdates(WriteDefaults("{\"checkForUpdates\":true}")).Should().BeTrue();
            LibraryDefaults.ReadCheckForUpdates(WriteDefaults("{\"checkForUpdates\":false}")).Should().BeFalse();
        }

        private string WriteDefaults(string content)
        {
            var path = Path.Combine(_root, "defaults.json");
            File.WriteAllText(path, content);
            return path;
        }
    }
}
