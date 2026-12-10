using System;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using SE_HardwareInserter.Core.Library;
using Xunit;

namespace SE_HardwareInserter.Core.Tests
{
    public class LocalHardwareCacheTests : IDisposable
    {
        private readonly string _root;
        private readonly string _assemblyDirectory;
        private readonly string _libraryDirectory;

        public LocalHardwareCacheTests()
        {
            _root = Path.Combine(Path.GetTempPath(), "SE_HardwareInserterCacheTests_" + Guid.NewGuid().ToString("N"));
            _assemblyDirectory = Path.Combine(_root, "Assembly");
            _libraryDirectory = Path.Combine(_root, "Library");
            Directory.CreateDirectory(_assemblyDirectory);
            Directory.CreateDirectory(_libraryDirectory);
        }

        public void Dispose()
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }

        [Fact]
        public void EnsureLocalCopy_CopiaEnCarpetaHardwareSinSubcarpetasNiAuxiliares()
        {
            var first = CreateItem("DIN", "M6.par", "tornillo");
            var second = CreateItem("ISO", "M8.par", "tuerca");
            var cache = new LocalHardwareCache();

            var a = cache.EnsureLocalCopy(_assemblyDirectory, first);
            var b = cache.EnsureLocalCopy(_assemblyDirectory, second);

            a.LocalPath.Should().Be(Path.Combine(HardwareDirectory, "M6.par"));
            b.LocalPath.Should().Be(Path.Combine(HardwareDirectory, "M8.par"));
            Directory.EnumerateDirectories(HardwareDirectory).Should().BeEmpty();
            Directory.EnumerateFiles(HardwareDirectory).Select(Path.GetFileName)
                .Should().BeEquivalentTo("M6.par", "M8.par");
        }

        [Fact]
        public void EnsureLocalCopy_MismoContenido_ReutilizaElArchivo()
        {
            var item = CreateItem("DIN", "M6.par", "version-1");
            var cache = new LocalHardwareCache();

            var first = cache.EnsureLocalCopy(_assemblyDirectory, item);
            var second = cache.EnsureLocalCopy(_assemblyDirectory, item);

            second.LocalPath.Should().Be(first.LocalPath);
            second.Sha256.Should().Be(ComputeSha256(item.FullPath));
            Directory.EnumerateFiles(HardwareDirectory).Should().ContainSingle();
        }

        [Fact]
        public void EnsureLocalCopy_NuevaVersion_NoSobrescribeYAnadeSufijo()
        {
            var item = CreateItem("DIN", "M6.par", "version-1");
            var cache = new LocalHardwareCache();
            var first = cache.EnsureLocalCopy(_assemblyDirectory, item);

            File.WriteAllText(item.FullPath, "version-2");
            var second = cache.EnsureLocalCopy(_assemblyDirectory, item);
            var third = cache.EnsureLocalCopy(_assemblyDirectory, item);

            second.LocalPath.Should().Be(Path.Combine(HardwareDirectory, "M6 (2).par"));
            third.LocalPath.Should().Be(second.LocalPath, "la versión con sufijo se reutiliza");
            File.ReadAllText(first.LocalPath).Should().Be("version-1");
            File.ReadAllText(second.LocalPath).Should().Be("version-2");
        }

        [Fact]
        public void EnsureLocalCopy_MismoNombreEnCarpetasDistintas_NoColisiona()
        {
            var firstItem = CreateItem("DIN", "pieza.par", "contenido-a");
            var secondItem = CreateItem("ISO", "pieza.par", "contenido-b");
            var cache = new LocalHardwareCache();

            var first = cache.EnsureLocalCopy(_assemblyDirectory, firstItem);
            var second = cache.EnsureLocalCopy(_assemblyDirectory, secondItem);

            first.LocalPath.Should().NotBe(second.LocalPath);
            File.ReadAllText(first.LocalPath).Should().Be("contenido-a");
            File.ReadAllText(second.LocalPath).Should().Be("contenido-b");
            Directory.EnumerateDirectories(HardwareDirectory).Should().BeEmpty();
        }

        [Fact]
        public void EnsureLocalCopy_ArchivoPrevioIgual_SeReutiliza()
        {
            var item = CreateItem("DIN", "M6.par", "contenido");
            Directory.CreateDirectory(HardwareDirectory);
            var existing = Path.Combine(HardwareDirectory, "M6.par");
            File.WriteAllText(existing, "contenido");

            var result = new LocalHardwareCache().EnsureLocalCopy(_assemblyDirectory, item);

            result.LocalPath.Should().Be(existing);
        }

        [Fact]
        public void EnsureLocalCopy_ArchivoPrevioDistinto_PermaneceIntacto()
        {
            var item = CreateItem("DIN", "M6.par", "nuevo");
            Directory.CreateDirectory(HardwareDirectory);
            var legacyPath = Path.Combine(HardwareDirectory, "M6.par");
            File.WriteAllText(legacyPath, "legacy");

            var result = new LocalHardwareCache().EnsureLocalCopy(_assemblyDirectory, item);

            result.LocalPath.Should().NotBe(legacyPath);
            File.ReadAllText(legacyPath).Should().Be("legacy");
            File.ReadAllText(result.LocalPath).Should().Be("nuevo");
        }

        [Fact]
        public async Task EnsureLocalCopy_DosInstanciasConcurrentes_CompartenElMismoArchivo()
        {
            var item = CreateItem("DIN", "M6.par", "contenido-concurrente");

            var results = await Task.WhenAll(
                Task.Run(() => new LocalHardwareCache().EnsureLocalCopy(_assemblyDirectory, item)),
                Task.Run(() => new LocalHardwareCache().EnsureLocalCopy(_assemblyDirectory, item)));

            results[0].LocalPath.Should().Be(results[1].LocalPath);
            Directory.EnumerateFileSystemEntries(HardwareDirectory).Should().ContainSingle();
        }

        [Fact]
        public void EnsureLocalCopy_TemporalesResiduales_SeLimpianSalvoLosAbiertos()
        {
            var item = CreateItem("DIN", "M6.par", "contenido");
            Directory.CreateDirectory(HardwareDirectory);
            var staleTemp = Path.Combine(HardwareDirectory, ".copy-stale.tmp");
            var openTemp = Path.Combine(HardwareDirectory, ".copy-open.tmp");
            var foreignFile = Path.Combine(HardwareDirectory, ".other.tmp");
            File.WriteAllText(staleTemp, "residuo");
            File.WriteAllText(openTemp, "abierto");
            File.WriteAllText(foreignFile, "ajeno");

            using (new FileStream(openTemp, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                new LocalHardwareCache().EnsureLocalCopy(_assemblyDirectory, item);
            }

            File.Exists(staleTemp).Should().BeFalse();
            File.Exists(openTemp).Should().BeTrue("un temporal abierto no se debe borrar");
            File.Exists(foreignFile).Should().BeTrue("no es un temporal de la copia");
        }

        [Fact]
        public void EnsureLocalCopy_CopiaLocalAbiertaPorOtroProceso_SeComparaSinFallar()
        {
            var item = CreateItem("DIN", "M6.par", "contenido");
            var cache = new LocalHardwareCache();
            var first = cache.EnsureLocalCopy(_assemblyDirectory, item);

            using (new FileStream(first.LocalPath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
            {
                cache.EnsureLocalCopy(_assemblyDirectory, item).LocalPath.Should().Be(first.LocalPath);
            }
        }

        [Fact]
        public void EnsureLocalCopy_NombreElegido_GuardaConEseNombreYLoReutiliza()
        {
            var item = CreateItem("DIN", "M6.par", "contenido");
            var cache = new LocalHardwareCache();

            var first = cache.EnsureLocalCopy(_assemblyDirectory, item, "Codigo-123");
            var second = cache.EnsureLocalCopy(_assemblyDirectory, item, "Codigo-123.par");

            first.LocalPath.Should().Be(Path.Combine(HardwareDirectory, "Codigo-123.par"));
            second.LocalPath.Should().Be(first.LocalPath);
            Directory.EnumerateFiles(HardwareDirectory).Should().ContainSingle();
        }

        [Fact]
        public void EnsureLocalCopy_NombreElegidoOcupadoConOtroContenido_NoSobrescribeNiAnadeSufijo()
        {
            var first = CreateItem("DIN", "M6.par", "contenido-a");
            var second = CreateItem("DIN", "M8.par", "contenido-b");
            var cache = new LocalHardwareCache();
            var existing = cache.EnsureLocalCopy(_assemblyDirectory, first, "Codigo-123");

            Action action = () => cache.EnsureLocalCopy(_assemblyDirectory, second, "Codigo-123");

            action.Should().Throw<IOException>().WithMessage("*Codigo-123.par*");
            File.ReadAllText(existing.LocalPath).Should().Be("contenido-a");
            Directory.EnumerateFiles(HardwareDirectory).Should().ContainSingle();
        }

        [Fact]
        public void EnsureLocalCopy_NombreElegidoInvalido_RechazaSinCrearCarpeta()
        {
            var item = CreateItem("DIN", "M6.par", "contenido");

            Action action = () => new LocalHardwareCache().EnsureLocalCopy(_assemblyDirectory, item, "..\\fuera");

            action.Should().Throw<ArgumentException>();
            Directory.Exists(HardwareDirectory).Should().BeFalse();
        }

        [Fact]
        public void EnsureLocalCopy_FuenteInexistente_NoCreaCarpetaHardware()
        {
            var missingPath = Path.Combine(_libraryDirectory, "missing.par");
            var item = new LibraryItem(missingPath, "missing.par", "(Raíz)", "missing.par");

            Action action = () => new LocalHardwareCache().EnsureLocalCopy(_assemblyDirectory, item);

            action.Should().Throw<FileNotFoundException>();
            Directory.Exists(HardwareDirectory).Should().BeFalse();
        }

        [Fact]
        public void EnsureLocalCopy_DestinoNoCreable_NoDejaTemporales()
        {
            var item = CreateItem("DIN", "M6.par", "contenido");
            File.WriteAllText(HardwareDirectory, "bloqueo");

            Action action = () => new LocalHardwareCache().EnsureLocalCopy(_assemblyDirectory, item);

            action.Should().Throw<IOException>();
            Directory.EnumerateFiles(_root, "*.tmp", SearchOption.AllDirectories).Should().BeEmpty();
        }

        [Fact]
        public void EnsureLocalCopy_ExtensionDistintaDePar_RechazaAntesDeCrearCarpeta()
        {
            var path = Path.Combine(_libraryDirectory, "pieza.txt");
            File.WriteAllText(path, "contenido");
            var item = new LibraryItem(path, "pieza.txt", "(Raíz)", "pieza.txt");

            Action action = () => new LocalHardwareCache().EnsureLocalCopy(_assemblyDirectory, item);

            action.Should().Throw<ArgumentException>();
            Directory.Exists(HardwareDirectory).Should().BeFalse();
        }

        [Fact]
        public void EnsureLocalCopy_DirectorioEnsamblajeInexistente_Rechaza()
        {
            var item = CreateItem("DIN", "M6.par", "contenido");
            var missingAssembly = Path.Combine(_root, "MissingAssembly");

            Action action = () => new LocalHardwareCache().EnsureLocalCopy(missingAssembly, item);

            action.Should().Throw<DirectoryNotFoundException>();
            Directory.Exists(missingAssembly).Should().BeFalse();
        }

        [Fact]
        public void EnsureLocalCopy_SinPermisoParaCrearHardware_PideCrearlaAMano()
        {
            var item = CreateItem("DIN", "M6.par", "contenido");

            using (DenyCurrentUser(_assemblyDirectory, FileSystemRights.CreateDirectories))
            {
                Action action = () => new LocalHardwareCache().EnsureLocalCopy(_assemblyDirectory, item);

                var thrown = action.Should().Throw<UnauthorizedAccessException>()
                    .WithMessage("Windows did not allow creating the Hardware folder*Create it by hand*Folder: '" + HardwareDirectory + "'.")
                    .Which;
                thrown.InnerException.Should().BeOfType<UnauthorizedAccessException>();
                thrown.Data["copyStep"].Should().Be("create-directory");
                thrown.Data["hardwareExists"].Should().Be("false");
                ((string)thrown.Data["assemblyFolderAttributes"]!).Should().StartWith("0x");
            }
            Directory.Exists(HardwareDirectory).Should().BeFalse();
        }

        [Fact]
        public void EnsureLocalCopy_HardwareCreadaAMano_CopiaAunqueNoPuedaCrearCarpetas()
        {
            var item = CreateItem("DIN", "M6.par", "contenido");
            Directory.CreateDirectory(HardwareDirectory);

            using (DenyCurrentUser(_assemblyDirectory, FileSystemRights.CreateDirectories))
            {
                var copy = new LocalHardwareCache().EnsureLocalCopy(_assemblyDirectory, item);

                copy.LocalPath.Should().Be(Path.Combine(HardwareDirectory, "M6.par"));
                File.Exists(copy.LocalPath).Should().BeTrue();
            }
        }

        [Fact]
        public void EnsureLocalCopy_HardwareSinPermisoDeEscritura_ExplicaQueNoPuedeEscribir()
        {
            var item = CreateItem("DIN", "M6.par", "contenido");
            Directory.CreateDirectory(HardwareDirectory);

            using (DenyCurrentUser(HardwareDirectory, FileSystemRights.CreateFiles))
            {
                Action action = () => new LocalHardwareCache().EnsureLocalCopy(_assemblyDirectory, item);

                action.Should().Throw<UnauthorizedAccessException>()
                    .WithMessage("Windows does not allow writing to the Hardware folder*Folder: '" + HardwareDirectory + "'.")
                    .Which.Data["copyStep"].Should().Be("write-copy");
            }
            Directory.EnumerateFiles(HardwareDirectory).Should().BeEmpty();
        }

        private string HardwareDirectory => Path.Combine(_assemblyDirectory, "Hardware");

        /// <summary>Niega un permiso al usuario actual en <paramref name="directory"/> hasta el Dispose.</summary>
        private static IDisposable DenyCurrentUser(string directory, FileSystemRights rights)
        {
            var user = WindowsIdentity.GetCurrent().User!;
            var rule = new FileSystemAccessRule(user, rights, AccessControlType.Deny);
            var security = Directory.GetAccessControl(directory);
            security.AddAccessRule(rule);
            Directory.SetAccessControl(directory, security);
            return new AclRestorer(directory, rule);
        }

        private sealed class AclRestorer : IDisposable
        {
            private readonly string _directory;
            private readonly FileSystemAccessRule _rule;

            public AclRestorer(string directory, FileSystemAccessRule rule)
            {
                _directory = directory;
                _rule = rule;
            }

            public void Dispose()
            {
                var security = Directory.GetAccessControl(_directory);
                security.RemoveAccessRule(_rule);
                Directory.SetAccessControl(_directory, security);
            }
        }

        private LibraryItem CreateItem(string category, string filename, string content)
        {
            var directory = Path.Combine(_libraryDirectory, category);
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, filename);
            File.WriteAllText(path, content);
            return new LibraryItem(path, Path.Combine(category, filename), category, filename);
        }

        private static string ComputeSha256(string filePath)
        {
            using (var stream = File.OpenRead(filePath))
            using (var sha256 = SHA256.Create())
            {
                var builder = new StringBuilder();
                foreach (var value in sha256.ComputeHash(stream))
                {
                    builder.Append(value.ToString("x2"));
                }
                return builder.ToString();
            }
        }
    }
}
