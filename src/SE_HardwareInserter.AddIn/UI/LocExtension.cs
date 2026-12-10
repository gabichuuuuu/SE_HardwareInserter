using System;
using System.Windows.Markup;
using SE_HardwareInserter.Core.Localization;

namespace SE_HardwareInserter.AddIn.UI
{
    /// <summary>
    /// Texto del panel en los dos idiomas, escrito en el propio XAML:
    /// <c>{local:Loc En='Folder...', Es='Carpeta...'}</c>. Se resuelve al cargar el panel, con el
    /// idioma ya fijado en <see cref="L10n"/>.
    /// </summary>
    [MarkupExtensionReturnType(typeof(string))]
    public sealed class LocExtension : MarkupExtension
    {
        /// <summary>Texto en inglés.</summary>
        public string En { get; set; } = string.Empty;

        /// <summary>Texto en español.</summary>
        public string Es { get; set; } = string.Empty;

        public override object ProvideValue(IServiceProvider serviceProvider) => L10n.T(En, Es);
    }
}
