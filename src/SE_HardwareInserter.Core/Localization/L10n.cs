namespace SE_HardwareInserter.Core.Localization
{
    /// <summary>Idiomas de la interfaz del add-in.</summary>
    public enum UiLanguage
    {
        /// <summary>Inglés: el idioma mientras no se fija otro.</summary>
        English,

        /// <summary>Español.</summary>
        Spanish,

        /// <summary>Neerlandés.</summary>
        Dutch,

        /// <summary>Malayo (Bahasa Melayu).</summary>
        Malay,
    }

    /// <summary>
    /// Textos de la interfaz en inglés, español, neerlandés y malayo. El idioma es uno por proceso y
    /// se fija al conectar el add-in, antes de crear ningún texto: no sigue la cultura del hilo, que
    /// pertenece a Solid Edge y no llega a los hilos de trabajo. Cada texto se escribe en todos los
    /// idiomas donde se usa y se resuelve en ese momento; una constante o un campo estático lo
    /// fijarían antes de conocer el idioma. Los mensajes del log no se traducen.
    /// </summary>
    public static class L10n
    {
        private static volatile UiLanguage _language = UiLanguage.English;

        /// <summary>Idioma de los textos que devuelve <see cref="T"/>.</summary>
        public static UiLanguage Language
        {
            get => _language;
            set => _language = value;
        }

        /// <summary>Devuelve el texto en el idioma de la interfaz.</summary>
        public static string T(string english, string spanish, string dutch, string malay) =>
            Pick(_language, english, spanish, dutch, malay);

        internal static string Pick(UiLanguage language, string english, string spanish, string dutch, string malay) =>
            language switch
            {
                UiLanguage.Spanish => spanish,
                UiLanguage.Dutch => dutch,
                UiLanguage.Malay => malay,
                _ => english,
            };
    }
}
