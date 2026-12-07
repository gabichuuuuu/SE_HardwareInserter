#nullable enable

using System.Runtime.Serialization;

namespace SE_HardwareInserter.Core.Preferences
{
    /// <summary>
    /// Preferencias persistentes del add-in. La lectura, escritura y migración pertenecen a
    /// <see cref="SettingsStore"/> para mantener este tipo como un DTO serializable.
    /// </summary>
    [DataContract]
    public sealed class Settings
    {
        /// <summary>Carpeta raíz de la librería de hardware.</summary>
        [DataMember(Name = "rootPath", Order = 1)]
        public string RootPath { get; set; } = string.Empty;

        /// <summary>
        /// El usuario abrió el panel acoplable al menos una vez: desde entonces cada ensamblaje lo
        /// recibe también en las siguientes sesiones de Solid Edge. Un archivo anterior sin el campo
        /// equivale a <c>false</c>.
        /// </summary>
        [DataMember(Name = "showPanel", Order = 2, EmitDefaultValue = false)]
        public bool ShowPanel { get; set; }
    }
}
