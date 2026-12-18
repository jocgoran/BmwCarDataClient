using System.ComponentModel;
using System.Globalization;
using System.Resources;
using System.Threading;

namespace BmwCarDataClient.Localization
{
    public class TranslationSource : INotifyPropertyChanged
    {
        private static readonly TranslationSource instance = new TranslationSource();
        public static TranslationSource Instance => instance;

        // Assicurati che Localization.Resources sia accessibile (Access Modifier = Public nel file .resx)
        private readonly ResourceManager resourceManager = Localization.Resources.ResourceManager;

        public event PropertyChangedEventHandler? PropertyChanged;

        // Questo indexer permette di fare il binding direttamente alla chiave: Path=[Chiave]
        public string this[string key] => resourceManager.GetString(key, ResourceCulture(CurrentCulture)) ?? $"[{key}]";

        // Resource files exist for these cultures; the neutral Resources.resx is Italian.
        private static readonly string[] Supported = { "en-US", "de-DE", "fr-FR", "es-ES", "pt-BR", "pl-PL", "hr-HR", "zh-CN" };

        /// <summary>
        /// Picks the resource culture for a Windows culture: regional variants use their language
        /// (de-CH/de-AT -> de-DE, en-GB -> en-US, fr-CH -> fr-FR...), Italian uses the neutral resources,
        /// any other language falls back to English instead of Italian.
        /// </summary>
        public static CultureInfo ResourceCulture(CultureInfo culture)
        {
            if (culture.TwoLetterISOLanguageName == "it") return culture;
            foreach (var s in Supported)
                if (string.Equals(s, culture.Name, System.StringComparison.OrdinalIgnoreCase)) return culture;
            foreach (var s in Supported)
                if (new CultureInfo(s).TwoLetterISOLanguageName == culture.TwoLetterISOLanguageName) return new CultureInfo(s);
            return new CultureInfo("en-US");
        }

        public CultureInfo CurrentCulture
        {
            get => Thread.CurrentThread.CurrentUICulture;
            set
            {
                if (Equals(Thread.CurrentThread.CurrentUICulture, value)) return;
                
                Thread.CurrentThread.CurrentCulture = value;
                Thread.CurrentThread.CurrentUICulture = value;
                
                // Notificare un cambiamento con string.Empty o null aggiorna TUTTI i binding agganciati a questa istanza!
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
            }
        }
    }
}
