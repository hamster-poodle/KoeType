using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace KoeType.Desktop
{
    /// <summary>
    /// The language people speak, chosen apart from the display language. "auto" (the default) lets each recording
    /// identify its own language; a language code transcribes every recording in that one language, which is faster and
    /// can't be misidentified. Settings keep a BCP-47 language tag, which is also the speech model's code.
    /// </summary>
    internal static class SpeechLanguageChoice
    {
        public const string Auto = "auto";

        private static readonly Regex TagShape = new Regex(@"^[A-Za-z]{2,3}(?:[-_][A-Za-z0-9]{1,8})*$", RegexOptions.CultureInvariant);

        // Old or alternative codes → the tag that is stored.
        private static readonly Dictionary<string, string> TagAliases = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["iw"] = "he",
            ["in"] = "id",
            ["ji"] = "yi",
            ["nb"] = "no",
            ["fil"] = "tl",
            ["cmn"] = "zh",
        };

        // Each language by its own name, for every language the bundled speech model accepts.
        private static readonly Dictionary<string, string> Endonyms = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ar"] = "العربية", ["de"] = "Deutsch", ["el"] = "Ελληνικά", ["en"] = "English", ["es"] = "Español", ["fr"] = "Français",
            ["it"] = "Italiano", ["ja"] = "日本語", ["ko"] = "한국어", ["nl"] = "Nederlands", ["pl"] = "Polski", ["pt"] = "Português",
            ["vi"] = "Tiếng Việt", ["zh"] = "中文",
        };

        internal static IReadOnlyList<string> SupportedTags { get; } = Offered(Endonyms.Keys);

        /// <summary>
        /// "auto", or the language subtag of a well-formed tag ("ko-KR" → "ko", "zh-TW" → "zh"). Anything
        /// else, including null, is "auto". Whether the models accept it is checked when a recording starts.
        /// </summary>
        public static string Normalize(string? value)
        {
            string trimmed = (value ?? string.Empty).Trim();
            if (trimmed.Length == 0 || string.Equals(trimmed, Auto, StringComparison.OrdinalIgnoreCase) || !TagShape.IsMatch(trimmed))
            {
                return Auto;
            }

            string language = trimmed.Replace('_', '-').Split('-')[0].ToLowerInvariant();
            return TagAliases.TryGetValue(language, out string? alias) ? alias : language;
        }

        /// <summary>The code to pass to DictationService.Start: null for "auto", otherwise the tag.</summary>
        public static string? ModelCode(string? preference)
        {
            string tag = Normalize(preference);
            return tag == Auto ? null : tag;
        }

        /// <summary>The stored tag for one of the models' codes.</summary>
        public static string Tag(string modelCode) => Normalize(modelCode);

        public static string Endonym(string tag)
        {
            if (Endonyms.TryGetValue(tag, out string? name))
            {
                return name;
            }

            try
            {
                CultureInfo culture = CultureInfo.GetCultureInfo(tag);
                if (!string.IsNullOrEmpty(culture.NativeName) && !culture.NativeName.StartsWith("Unknown", StringComparison.OrdinalIgnoreCase))
                {
                    return culture.NativeName;
                }
            }
            catch (CultureNotFoundException)
            {
            }

            return tag;
        }

        /// <summary>The tags for the models' codes, ordered by their own names.</summary>
        public static List<string> Offered(IEnumerable<string> modelCodes)
        {
            return modelCodes
                .Select(Tag)
                .Where(tag => tag != Auto)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(Endonym, StringComparer.Create(CultureInfo.InvariantCulture, true))
                .ToList();
        }
    }
}
