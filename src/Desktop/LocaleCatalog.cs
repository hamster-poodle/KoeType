using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace KoeType.Desktop
{
    /// <summary>
    /// KoeType's own UI wording for languages other than English and Japanese, embedded in the executable (no download).
    /// Two sources, both "BCP-47 code → { name: endonym, strings: { dotted key: text } }":
    /// the catalog shared with the web preview (preview/press-key/locales.json) and the desktop-only files in
    /// Desktop/Locales (one per language, also with "notices": English source sentence → text).
    /// The shared catalog wins for keys it has. English and Japanese stay in the code as the source wording.
    /// </summary>
    internal static class LocaleCatalog
    {
        private const string ResourcePrefix = "KoeType.Locales.";
        private const string SharedResource = ResourcePrefix + "shared.json";

        private static readonly string[] RightToLeftLanguages = { "ar", "he", "fa", "ur", "ps", "sd", "ug", "yi", "dv", "ckb" };

        // Old or alternative language codes, then Cantonese written in Traditional characters (as in press-key.js).
        private static readonly Dictionary<string, string> LanguageAliases = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["iw"] = "he",
            ["in"] = "id",
            ["no"] = "nb",
            ["nn"] = "nb",
            ["yue"] = "zh",
        };

        private static readonly HashSet<string> TraditionalRegions = new HashSet<string>(StringComparer.Ordinal) { "TW", "HK", "MO" };
        private static readonly Regex TagShape = new Regex(@"^[a-z]{2,3}([-_][a-z0-9]{1,8})*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly object Gate = new object();
        private static Catalog? loaded;

        /// <summary>Codes offered in the language list, in catalog order. Always includes "en" and "ja".</summary>
        public static IReadOnlyList<string> Codes => Load().Codes;

        /// <summary>The language's own name ("한국어", "Deutsch"); the code itself if the catalog has none.</summary>
        public static string Endonym(string code)
        {
            Catalog catalog = Load();
            return catalog.Names.TryGetValue(code, out string? name) && name.Length > 0 ? name : code;
        }

        /// <summary>The text for a key in that language, or null when neither catalog has it.</summary>
        public static string? Get(string code, string key)
        {
            Catalog catalog = Load();
            if (catalog.Shared.TryGetValue(code, out Dictionary<string, string>? shared) && shared.TryGetValue(key, out string? text) && text.Length > 0)
            {
                return text;
            }

            if (catalog.Desktop.TryGetValue(code, out Dictionary<string, string>? desktop) && desktop.TryGetValue(key, out text) && text.Length > 0)
            {
                return text;
            }

            return null;
        }

        /// <summary>A KoeType notice (by its English wording) in that language, or null.</summary>
        public static string? Notice(string code, string english)
        {
            Catalog catalog = Load();
            return catalog.Notices.TryGetValue(code, out Dictionary<string, string>? notices) && notices.TryGetValue(english, out string? text) && text.Length > 0
                ? text
                : null;
        }

        public static bool IsRightToLeft(string code)
        {
            Catalog catalog = Load();
            if (catalog.Directions.TryGetValue(code, out bool rtl))
            {
                return rtl;
            }

            return Array.IndexOf(RightToLeftLanguages, code.Split('-')[0].ToLowerInvariant()) >= 0;
        }

        /// <summary>
        /// The offered code that best fits a BCP-47 tag or Windows language name, or null; the same rule as
        /// resolveLocale in preview/press-key/press-key.js: same language (after aliases), the code's script if it has
        /// one, then a matching region ('zh-TW' → 'zh-Hant', 'yue' → 'zh-Hant', 'pt-PT' → 'pt-BR', 'fr-CA' → 'fr').
        /// </summary>
        public static string? Match(string? tag)
        {
            if (tag == null || !TagShape.IsMatch(tag.Trim()))
            {
                return null;
            }

            Parts want = Parts.Of(tag);
            string? best = null;
            int bestScore = 0;
            foreach (string code in Codes)
            {
                Parts have = Parts.Of(code);
                if (have.Language != want.Language || (have.Script.Length > 0 && have.Script != want.Script))
                {
                    continue;
                }

                int score = 2 + (have.Script.Length > 0 ? 1 : 0) + (have.Region.Length > 0 ? (have.Region == want.Region ? 2 : -1) : 0);
                if (score > bestScore)
                {
                    best = code;
                    bestScore = score;
                }
            }

            return best;
        }

        private readonly struct Parts
        {
            private Parts(string language, string script, string region)
            {
                Language = language;
                Script = script;
                Region = region;
            }

            public string Language { get; }

            public string Script { get; }

            public string Region { get; }

            public static Parts Of(string tag)
            {
                string[] subtags = tag.Trim().Replace('_', '-').Split('-');
                string raw = subtags[0].ToLowerInvariant();
                string script = string.Empty;
                string region = string.Empty;
                for (int i = 1; i < subtags.Length; i++)
                {
                    string sub = subtags[i];
                    if (script.Length == 0 && region.Length == 0 && sub.Length == 4 && IsLetters(sub))
                    {
                        script = char.ToUpperInvariant(sub[0]) + sub.Substring(1).ToLowerInvariant();
                    }
                    else if (region.Length == 0 && ((sub.Length == 2 && IsLetters(sub)) || (sub.Length == 3 && IsDigits(sub))))
                    {
                        region = sub.ToUpperInvariant();
                    }
                }

                string language = LanguageAliases.TryGetValue(raw, out string? alias) ? alias : raw;
                if (language == "zh" && script.Length == 0)
                {
                    script = raw == "yue" || TraditionalRegions.Contains(region) ? "Hant" : "Hans";
                }

                return new Parts(language, script, region);
            }

            private static bool IsLetters(string value)
            {
                foreach (char c in value)
                {
                    if (!((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z'))) return false;
                }

                return true;
            }

            private static bool IsDigits(string value)
            {
                foreach (char c in value)
                {
                    if (c < '0' || c > '9') return false;
                }

                return true;
            }
        }
        private static Catalog Load()
        {
            lock (Gate)
            {
                return loaded ??= Catalog.Read(typeof(LocaleCatalog).Assembly);
            }
        }

        private sealed class Catalog
        {
            public List<string> Codes { get; } = new List<string>();

            public Dictionary<string, string> Names { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            public Dictionary<string, bool> Directions { get; } = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

            public Dictionary<string, Dictionary<string, string>> Shared { get; } = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);

            public Dictionary<string, Dictionary<string, string>> Desktop { get; } = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);

            public Dictionary<string, Dictionary<string, string>> Notices { get; } = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);

            public static Catalog Read(Assembly assembly)
            {
                Catalog catalog = new Catalog();
                List<string> desktopCodes = new List<string>();
                foreach (string resource in assembly.GetManifestResourceNames())
                {
                    if (!resource.StartsWith(ResourcePrefix, StringComparison.Ordinal) || !resource.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    try
                    {
                        using Stream? stream = assembly.GetManifestResourceStream(resource);
                        if (stream == null)
                        {
                            continue;
                        }

                        using JsonDocument document = JsonDocument.Parse(stream, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                        if (resource == SharedResource)
                        {
                            catalog.ReadShared(document.RootElement);
                        }
                        else
                        {
                            string code = resource.Substring(ResourcePrefix.Length, resource.Length - ResourcePrefix.Length - ".json".Length);
                            desktopCodes.Add(code);
                            catalog.ReadLanguage(code, document.RootElement, catalog.Desktop);
                            if (document.RootElement.TryGetProperty("notices", out JsonElement notices))
                            {
                                catalog.Notices[code] = Strings(notices);
                            }
                        }
                    }
                    catch (Exception ex) when (ex is JsonException || ex is IOException || ex is InvalidOperationException)
                    {
                        DesktopLog.Error("表示言語の読込み " + resource, ex);
                    }
                }

                // Without the shared catalog, offer the desktop languages. With it, offer what the preview offers.
                if (catalog.Codes.Count == 0)
                {
                    desktopCodes.Sort(StringComparer.OrdinalIgnoreCase);
                    catalog.Codes.AddRange(desktopCodes);
                }

                foreach (string builtIn in new[] { UiLanguage.Japanese, UiLanguage.English })
                {
                    if (!catalog.Codes.Exists(c => string.Equals(c, builtIn, StringComparison.OrdinalIgnoreCase)))
                    {
                        catalog.Codes.Insert(0, builtIn);
                    }
                }

                for (int i = 0; i < catalog.Codes.Count; i++)
                {
                    if (string.Equals(catalog.Codes[i], UiLanguage.English, StringComparison.OrdinalIgnoreCase)) catalog.Codes[i] = UiLanguage.English;
                    if (string.Equals(catalog.Codes[i], UiLanguage.Japanese, StringComparison.OrdinalIgnoreCase)) catalog.Codes[i] = UiLanguage.Japanese;
                }

                catalog.Names.TryAdd(UiLanguage.English, "English");
                catalog.Names.TryAdd(UiLanguage.Japanese, "日本語");
                return catalog;
            }

            /// <summary>Like the preview: a language is offered only with a name and every string English has.</summary>
            private void ReadShared(JsonElement root)
            {
                if (!root.TryGetProperty(UiLanguage.English, out JsonElement english) || !english.TryGetProperty("strings", out JsonElement englishStrings))
                {
                    return;
                }

                Dictionary<string, string> baseline = Strings(englishStrings);
                foreach (JsonProperty language in root.EnumerateObject())
                {
                    if (language.Value.ValueKind != JsonValueKind.Object || !TagShape.IsMatch(language.Name) ||
                        !language.Value.TryGetProperty("name", out JsonElement name) || name.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(name.GetString()) ||
                        !language.Value.TryGetProperty("strings", out JsonElement strings))
                    {
                        continue;
                    }

                    Dictionary<string, string> values = Strings(strings);
                    bool complete = true;
                    foreach (string key in baseline.Keys)
                    {
                        complete &= values.TryGetValue(key, out string? value) && value.Length > 0;
                    }

                    if (!complete)
                    {
                        DesktopLog.Info("表示言語の共有カタログに訳が欠けている言語: " + language.Name);
                        continue;
                    }

                    Codes.Add(language.Name);
                    Names[language.Name] = name.GetString()!;
                    Shared[language.Name] = values;
                    if (language.Value.TryGetProperty("dir", out JsonElement dir) && dir.ValueKind == JsonValueKind.String)
                    {
                        Directions[language.Name] = string.Equals(dir.GetString(), "rtl", StringComparison.OrdinalIgnoreCase);
                    }
                }
            }

            private void ReadLanguage(string code, JsonElement language, Dictionary<string, Dictionary<string, string>> target)
            {
                if (language.TryGetProperty("name", out JsonElement name) && name.ValueKind == JsonValueKind.String && !Names.ContainsKey(code))
                {
                    Names[code] = name.GetString() ?? string.Empty;
                }

                if (language.TryGetProperty("strings", out JsonElement strings))
                {
                    target[code] = Strings(strings);
                }
            }

            private static Dictionary<string, string> Strings(JsonElement element)
            {
                Dictionary<string, string> result = new Dictionary<string, string>(StringComparer.Ordinal);
                if (element.ValueKind != JsonValueKind.Object)
                {
                    return result;
                }

                foreach (JsonProperty entry in element.EnumerateObject())
                {
                    if (entry.Value.ValueKind == JsonValueKind.String)
                    {
                        result[entry.Name] = entry.Value.GetString() ?? string.Empty;
                    }
                }

                return result;
            }
        }
    }
}
