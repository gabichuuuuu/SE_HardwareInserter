namespace SE_HardwareInserter.AddIn
{
    /// <summary>
    /// IDs de los recursos nativos de tipo "PNG" que <c>NativeResources.targets</c> incrusta en la
    /// DLL del add-in. Solid Edge 2026 los carga desde el archivo de <c>ResourceFilename</c>.
    /// </summary>
    internal static class NativeResourceIds
    {
        /// <summary>Icono de 16 px del botón «Insertar Hardware».</summary>
        public const int InsertButtonMedium = 101;

        /// <summary>Icono de 32 px del botón «Insertar Hardware».</summary>
        public const int InsertButtonLarge = 102;

        /// <summary>Icono de 20 px de la pestaña del panel acoplable.</summary>
        public const int EdgeBarPage = 103;
    }
}
