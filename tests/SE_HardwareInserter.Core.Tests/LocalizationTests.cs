using System.Globalization;
using FluentAssertions;
using SE_HardwareInserter.Core.Localization;
using Xunit;

namespace SE_HardwareInserter.Core.Tests
{
    // Ningún test cambia L10n.Language: es global y las clases de test corren en paralelo.
    public sealed class LocalizationTests
    {
        [Theory]
        [InlineData("english", "es-ES", UiLanguage.English)]
        [InlineData("spanish", "en-US", UiLanguage.Spanish)]
        [InlineData(" Spanish ", "en-US", UiLanguage.Spanish)]
        [InlineData(null, "es-MX", UiLanguage.Spanish)]
        [InlineData(null, "en-GB", UiLanguage.English)]
        [InlineData("", "de-DE", UiLanguage.English)]
        [InlineData("german", "es-ES", UiLanguage.Spanish)]
        public void Resolve_ElInstaladorMandaYSinElDecideWindows(
            string? installerLanguage,
            string windowsUiCulture,
            UiLanguage expected)
        {
            InstallerLanguage.Resolve(installerLanguage, CultureInfo.GetCultureInfo(windowsUiCulture))
                .Should().Be(expected);
        }

        [Theory]
        [InlineData(UiLanguage.English, "english")]
        [InlineData(UiLanguage.Spanish, "spanish")]
        public void NameOf_DevuelveElNombreQueResolveReconoce(UiLanguage language, string expectedName)
        {
            var name = InstallerLanguage.NameOf(language);

            name.Should().Be(expectedName);
            InstallerLanguage.Resolve(name, CultureInfo.InvariantCulture).Should().Be(language);
        }

        [Fact]
        public void Pick_DevuelveElTextoDelIdiomaPedido()
        {
            L10n.Pick(UiLanguage.English, "Folder", "Carpeta").Should().Be("Folder");
            L10n.Pick(UiLanguage.Spanish, "Folder", "Carpeta").Should().Be("Carpeta");
        }

        [Fact]
        public void T_SinIdiomaFijado_DevuelveElTextoEnIngles()
        {
            L10n.T("Folder", "Carpeta").Should().Be("Folder");
        }
    }
}
