using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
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
        [InlineData("dutch", "en-US", UiLanguage.Dutch)]
        [InlineData("malay", "es-ES", UiLanguage.Malay)]
        [InlineData(null, "es-MX", UiLanguage.Spanish)]
        [InlineData(null, "nl-BE", UiLanguage.Dutch)]
        [InlineData(null, "ms-MY", UiLanguage.Malay)]
        [InlineData(null, "id-ID", UiLanguage.English)]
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
        [InlineData(UiLanguage.Dutch, "dutch")]
        [InlineData(UiLanguage.Malay, "malay")]
        public void NameOf_DevuelveElNombreDelInstalador(UiLanguage language, string expectedName)
        {
            InstallerLanguage.NameOf(language).Should().Be(expectedName);
        }

        [Fact]
        public void NameOf_CadaIdiomaVuelveConResolve()
        {
            foreach (UiLanguage language in Enum.GetValues(typeof(UiLanguage)))
            {
                var name = InstallerLanguage.NameOf(language);
                InstallerLanguage.Resolve(name, CultureInfo.InvariantCulture).Should().Be(language, name);
            }
        }

        // El .iss solo se compila en CI: un idioma o un mensaje propio que falte se ve aquí antes.
        [Fact]
        public void NameOf_CadaIdiomaEstaEnElInstaladorConTodosSusMensajes()
        {
            var script = File.ReadAllText(Path.Combine(RepositoryRoot(), "installer", "SE_HardwareInserter.iss"));
            var customMessages = Regex.Matches(script, @"^(\w+)\.(\w+)=", RegexOptions.Multiline)
                .Cast<Match>()
                .Select(match => (Language: match.Groups[1].Value, Key: match.Groups[2].Value))
                .ToList();
            var keys = customMessages.Select(message => message.Key).Distinct().ToList();

            keys.Should().NotBeEmpty();
            foreach (UiLanguage language in Enum.GetValues(typeof(UiLanguage)))
            {
                var name = InstallerLanguage.NameOf(language);
                script.Should().MatchRegex("(?m)^Name: \"" + name + "\";");
                customMessages.Where(message => message.Language == name).Select(message => message.Key)
                    .Should().BeEquivalentTo(keys, name);
            }
        }

        [Fact]
        public void Pick_DevuelveElTextoDelIdiomaPedido()
        {
            L10n.Pick(UiLanguage.English, "Folder", "Carpeta", "Map", "Folder (ms)").Should().Be("Folder");
            L10n.Pick(UiLanguage.Spanish, "Folder", "Carpeta", "Map", "Folder (ms)").Should().Be("Carpeta");
            L10n.Pick(UiLanguage.Dutch, "Folder", "Carpeta", "Map", "Folder (ms)").Should().Be("Map");
            L10n.Pick(UiLanguage.Malay, "Folder", "Carpeta", "Map", "Folder (ms)").Should().Be("Folder (ms)");
        }

        [Fact]
        public void T_SinIdiomaFijado_DevuelveElTextoEnIngles()
        {
            L10n.T("Folder", "Carpeta", "Map", "Folder (ms)").Should().Be("Folder");
        }

        // Un atributo que falte en {local:Loc} no falla al compilar: dejaría el texto vacío.
        [Fact]
        public void Xaml_CadaTextoLlevaLosCuatroIdiomas()
        {
            var xaml = File.ReadAllText(Path.Combine(
                RepositoryRoot(), "src", "SE_HardwareInserter.AddIn", "UI", "HardwarePickerControl.xaml"));
            var texts = Regex.Matches(xaml, @"\{local:Loc [^}]*\}").Cast<Match>().Select(match => match.Value).ToList();

            texts.Should().NotBeEmpty();
            texts.Should().OnlyContain(text => Regex.IsMatch(
                text, @"^\{local:Loc En='[^']+', Es='[^']+', Nl='[^']+', Ms='[^']+'\}$"));
        }

        private static string RepositoryRoot()
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "SE_HardwareInserter.slnx")))
            {
                directory = directory.Parent;
            }
            return directory?.FullName ?? throw new DirectoryNotFoundException("No se encontró la raíz del repositorio.");
        }
    }
}
