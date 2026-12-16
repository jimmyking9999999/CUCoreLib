using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Logging;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace CUCoreLib.Helpers
{
    internal static class LocaleLoader
    {
        private static ManualLogSource Logger;
        private static readonly HashSet<string> ActiveNonEnglishKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public static void Initialize(ManualLogSource logger)
        {
            Logger = logger;
        }

        public static void ApplyActiveLocaleOverlay()
        {
            ActiveNonEnglishKeys.Clear();
            if (Locale.currentLang == null) return;

            var localeName = Locale.currentLangName;
            if (string.IsNullOrWhiteSpace(localeName)) return;

            var normalizedLocaleName = localeName.Trim();
            
            var isEnglish = string.Equals(normalizedLocaleName, "EN", StringComparison.OrdinalIgnoreCase);
            if (!isEnglish)
                ApplyLocaleFile("EN", false);

            ApplyLocaleFile(normalizedLocaleName, !isEnglish);
        }

        internal static bool HasActiveNonEnglishKey(string key)
        {
            return !string.IsNullOrWhiteSpace(key) && ActiveNonEnglishKeys.Contains(key.Trim());
        }

        internal static bool IsEnglishLocale()
        {
            var lang = Locale.currentLangName;
            if (string.IsNullOrWhiteSpace(lang))
                lang = PlayerPrefs.GetString("locale");

            if (string.IsNullOrWhiteSpace(lang))
                return Application.systemLanguage != SystemLanguage.Chinese &&
                       Application.systemLanguage != SystemLanguage.ChineseSimplified;

            return string.Equals(lang.Trim(), "EN", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool UseEnglishOrTranslation(string key)
        {
            return IsEnglishLocale() || HasActiveNonEnglishKey(key);
        }

        internal static string Get(string key, string fallback)
        {
            return GetLocalizedText("other", key, fallback);
        }

        internal static string Format(string key, string fallback, params object[] args)
        {
            var template = Get(key, fallback);
            try
            {
                return string.Format(template, args);
            }
            catch (FormatException)
            {
                return string.Format(fallback, args);
            }
        }

        private static void ApplyLocaleFile(string localeName, bool recordActiveKeys = false)
        {
            var embeddedResources = FindEmbeddedOverlayResources(localeName);
            foreach (var resource in embeddedResources)
                try
                {
                    var localeJson = LoadEmbeddedLocaleJson(resource);
                    if (localeJson == null) continue;

                    MergeLocaleJson(Locale.currentLang, localeJson, recordActiveKeys);
                }
                catch (Exception ex)
                {
                    Logger?.LogWarning(
                        $"Failed to load embedded locale overlay '{resource.DisplayName}' while applying locale '{localeName}': {ex.Message}");
                }

            var overlayFiles = FindOverlayFiles(localeName);
            if (overlayFiles.Count == 0) return;

            foreach (var path in overlayFiles)
                try
                {
                    var localeJson = JObject.Parse(File.ReadAllText(path));
                    MergeLocaleJson(Locale.currentLang, localeJson, recordActiveKeys);
                }
                catch (Exception ex)
                {
                    Logger?.LogWarning(
                        $"Failed to load locale overlay '{path}' while applying locale '{localeName}'. Owning plugin: {ResolveOverlayOwner(path)}. {ex.Message}");
                }
        }

        internal static JObject BuildOverlayJsonForLanguage(string languageName)
        {
            var accumulator = new JObject();
            if (string.IsNullOrWhiteSpace(languageName)) return accumulator;

            var normalized = languageName.Trim();
            if (!string.Equals(normalized, "EN", StringComparison.OrdinalIgnoreCase))
                AccumulateLocaleFiles("EN", accumulator);

            AccumulateLocaleFiles(normalized, accumulator);
            return accumulator;
        }

        private static void AccumulateLocaleFiles(string localeName, JObject accumulator)
        {
            foreach (var resource in FindEmbeddedOverlayResources(localeName))
                try
                {
                    var localeJson = LoadEmbeddedLocaleJson(resource);
                    if (localeJson != null) MergeJsonInto(accumulator, localeJson);
                }
                catch (Exception ex)
                {
                    Logger?.LogWarning(
                        $"Failed to read embedded locale overlay '{resource.DisplayName}' for '{localeName}': {ex.Message}");
                }

            foreach (var path in FindOverlayFiles(localeName))
                try
                {
                    MergeJsonInto(accumulator, JObject.Parse(File.ReadAllText(path)));
                }
                catch (Exception ex)
                {
                    Logger?.LogWarning(
                        $"Failed to read locale overlay '{path}' for '{localeName}': {ex.Message}");
                }
        }

        // Fill-only merge (e.g., Existing non-empty values (the client's own overlay files) win, so a client that has the parent mod keeps its translations while a client with only CUCoreLib receives the host's.
        internal static void ApplyNetworkLocaleOverlay(JObject source)
        {
            if (source == null || Locale.currentLang == null) return;

            var target = Locale.currentLang;

            MergeSectionIfAbsent(target.main, source["item"]);
            MergeSectionIfAbsent(target.main, source["main"]);

            MergeSectionIfAbsent(target.buildings, source["building"]);
            MergeSectionIfAbsent(target.buildings, source["buildings"]);

            MergeSectionIfAbsent(target.moodles, source["moodle"]);
            MergeSectionIfAbsent(target.moodles, source["moodles"]);

            MergeSectionIfAbsent(target.other, source["other"]);
            MergeSectionIfAbsent(target.other, source["log"]);
            MergeSectionIfAbsent(target.other, source["command"]);
            MergeSectionIfAbsent(target.other, source["option"]);
            MergeSectionIfAbsent(target.other, source["liquid"]);
            MergeSectionIfAbsent(target.other, source["title"]);
        }

        public static string GetLocalizedText(string category, string key, string fallback = null)
        {
            if (string.IsNullOrWhiteSpace(key)) return string.IsNullOrWhiteSpace(fallback) ? string.Empty : fallback;

            var normalizedKey = key.Trim();
            var normalizedCategory = (category ?? string.Empty).Trim().ToLowerInvariant();

            var value = TryReadValue(Locale.currentLang, normalizedCategory, normalizedKey);
            if (!string.IsNullOrWhiteSpace(value)) return value;

            return !string.IsNullOrWhiteSpace(fallback)
                ? fallback
                : normalizedKey;
        }

        private static List<string> FindOverlayFiles(string localeName)
        {
            var visitedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var genericFileName = localeName + ".json";
            var scopedFileNames = new HashSet<string>(
                GetLoadedPluginGuidsOrdered().Select(guid => localeName + "-" + guid + ".json"),
                StringComparer.OrdinalIgnoreCase);

            var genericFiles = new List<string>();
            AddIfExists(genericFiles, visitedPaths,
                Path.Combine(Paths.ConfigPath, "CUCoreLib", "Locales", genericFileName));
            AddRangeIfExists(genericFiles, visitedPaths, FindPluginGenericOverlayFiles(genericFileName));

            var scopedFiles = new List<string>();
            foreach (var scopedFileName in scopedFileNames.OrderBy(name => name, StringComparer.OrdinalIgnoreCase))
                AddIfExists(scopedFiles, visitedPaths,
                    Path.Combine(Paths.ConfigPath, "CUCoreLib", "Locales", scopedFileName));
            AddRangeIfExists(scopedFiles, visitedPaths,
                FindPluginScopedOverlayFiles(localeName, scopedFileNames));

            // Generic files merge first so scoped '{LangCode}-{modGuid}.json' files win within the loose layer.
            return genericFiles.OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .Concat(scopedFiles.OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
                .ToList();
        }

        private static List<string> FindPluginGenericOverlayFiles(string fileName)
        {
            var results = new List<string>();
            var visitedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var pluginInfo in Chainloader.PluginInfos.Values
                         .Where(info => info != null)
                         .OrderBy(GetPluginSortKey, StringComparer.OrdinalIgnoreCase))
            {
                var pluginLocation = NormalizeExistingPath(pluginInfo.Location);
                if (string.IsNullOrWhiteSpace(pluginLocation)) continue;

                var pluginDirectory = Path.GetDirectoryName(pluginLocation);
                if (string.IsNullOrWhiteSpace(pluginDirectory)) continue;

                AddIfExists(results, visitedPaths, Path.Combine(pluginDirectory, fileName));
                AddIfExists(results, visitedPaths, Path.Combine(pluginDirectory, "Locales", fileName));
                AddRangeIfExists(results, visitedPaths, EnumerateMatchingFiles(pluginDirectory, fileName));
            }

            var pluginRoot = Path.Combine(Path.GetDirectoryName(Paths.ConfigPath) ?? string.Empty, "plugins");
            if (!Directory.Exists(pluginRoot)) return results;

            AddRangeIfExists(results, visitedPaths, EnumerateMatchingFiles(pluginRoot, fileName));

            return results;
        }

        private static List<string> FindPluginScopedOverlayFiles(string localeName, ISet<string> scopedFileNames)
        {
            var results = new List<string>();
            var visitedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var pluginInfo in Chainloader.PluginInfos.Values
                         .Where(info => info != null)
                         .OrderBy(GetPluginSortKey, StringComparer.OrdinalIgnoreCase))
            {
                var pluginLocation = NormalizeExistingPath(pluginInfo.Location);
                if (string.IsNullOrWhiteSpace(pluginLocation)) continue;

                var pluginDirectory = Path.GetDirectoryName(pluginLocation);
                if (string.IsNullOrWhiteSpace(pluginDirectory)) continue;

                foreach (var scopedFileName in scopedFileNames)
                {
                    AddIfExists(results, visitedPaths, Path.Combine(pluginDirectory, scopedFileName));
                    AddIfExists(results, visitedPaths, Path.Combine(pluginDirectory, "Locales", scopedFileName));
                }

                AddRangeIfExists(results, visitedPaths,
                    EnumerateMatchingFiles(pluginDirectory, localeName + "-*.json")
                        .Where(path => scopedFileNames.Contains(Path.GetFileName(path))));
            }

            var pluginRoot = Path.Combine(Path.GetDirectoryName(Paths.ConfigPath) ?? string.Empty, "plugins");
            if (!Directory.Exists(pluginRoot)) return results;

            AddRangeIfExists(results, visitedPaths,
                EnumerateMatchingFiles(pluginRoot, localeName + "-*.json")
                    .Where(path => scopedFileNames.Contains(Path.GetFileName(path))));

            return results;
        }

        private static List<EmbeddedLocaleResource> FindEmbeddedOverlayResources(string localeName)
        {
            var results = new List<EmbeddedLocaleResource>();
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var plugins = Chainloader.PluginInfos.Values
                .Where(info => info != null)
                .OrderBy(GetPluginSortKey, StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach (var pluginInfo in plugins)
                AddMatchingEmbeddedResources(results, visited, pluginInfo, localeName + ".json");

            foreach (var pluginInfo in plugins)
            {
                var guid = pluginInfo.Metadata?.GUID;
                if (string.IsNullOrWhiteSpace(guid)) continue;

                AddMatchingEmbeddedResources(results, visited, pluginInfo, localeName + "-" + guid.Trim() + ".json");
            }

            return results;
        }

        private static void AddMatchingEmbeddedResources(List<EmbeddedLocaleResource> results, ISet<string> visited,
            PluginInfo pluginInfo, string fileName)
        {
            var assembly = ResolvePluginAssembly(pluginInfo);
            if (assembly == null) return;

            var normalizedFileName = NormalizeResourceName(fileName);
            foreach (var resourceName in assembly.GetManifestResourceNames()
                         .Where(name => ResourceNameMatchesLocale(name, normalizedFileName))
                         .OrderBy(name => name, StringComparer.OrdinalIgnoreCase))
            {
                var uniqueKey = (assembly.FullName ?? assembly.GetName().Name ?? string.Empty) + "|" + resourceName;
                if (!visited.Add(uniqueKey)) continue;

                results.Add(new EmbeddedLocaleResource(assembly, resourceName));
            }
        }

        private static List<string> GetLoadedPluginGuidsOrdered()
        {
            return Chainloader.PluginInfos.Values
                .Where(info => info != null && info.Metadata != null &&
                               !string.IsNullOrWhiteSpace(info.Metadata.GUID))
                .Select(info => info.Metadata.GUID.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(guid => guid, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static JObject LoadEmbeddedLocaleJson(EmbeddedLocaleResource resource)
        {
            if (resource == null || resource.Assembly == null || string.IsNullOrWhiteSpace(resource.ResourceName))
                return null;

            var json = AssetLoader.LoadEmbeddedText(resource.ResourceName, resource.Assembly);
            return string.IsNullOrWhiteSpace(json) ? null : JObject.Parse(json);
        }

        private static void MergeLocaleJson(Language target, JObject source, bool recordActiveKeys = false)
        {
            if (target == null || source == null) return;

            MergeSection(target.main, source["item"], recordActiveKeys);
            MergeSection(target.main, source["main"], recordActiveKeys);

            MergeSection(target.buildings, source["building"], recordActiveKeys);
            MergeSection(target.buildings, source["buildings"], recordActiveKeys);

            MergeSection(target.moodles, source["moodle"], recordActiveKeys);
            MergeSection(target.moodles, source["moodles"], recordActiveKeys);

            MergeSection(target.other, source["other"], recordActiveKeys);

            MergeSection(target.other, source["log"], recordActiveKeys);
            MergeSection(target.other, source["command"], recordActiveKeys);
            MergeSection(target.other, source["option"], recordActiveKeys);
            MergeSection(target.other, source["liquid"], recordActiveKeys);
            MergeSection(target.other, source["title"], recordActiveKeys);
        }

        private static void MergeSection(Dictionary<string, string> target, JToken sectionToken, bool recordActiveKeys = false)
        {
            if (target == null || sectionToken == null) return;

            if (!(sectionToken is JObject section)) return;

            foreach (var property in section.Properties())
            {
                if (string.IsNullOrWhiteSpace(property.Name)) continue;

                var value = property.Value.Type == JTokenType.String
                    ? property.Value.Value<string>()
                    : property.Value.ToString();
                if (string.IsNullOrWhiteSpace(value)) continue;

                var key = property.Name.Trim();
                target[key] = value;
                if (recordActiveKeys) ActiveNonEnglishKeys.Add(key);
            }
        }

        private static void MergeSectionIfAbsent(Dictionary<string, string> target, JToken sectionToken)
        {
            if (target == null || sectionToken == null) return;

            if (!(sectionToken is JObject section)) return;

            foreach (var property in section.Properties())
            {
                if (string.IsNullOrWhiteSpace(property.Name)) continue;

                var value = property.Value.Type == JTokenType.String
                    ? property.Value.Value<string>()
                    : property.Value.ToString();
                if (string.IsNullOrWhiteSpace(value)) continue;

                var key = property.Name.Trim();
                if (target.TryGetValue(key, out var existing) && !string.IsNullOrWhiteSpace(existing)) continue;

                target[key] = value;
            }
        }

        internal static void MergeJsonInto(JObject target, JObject source)
        {
            if (target == null || source == null) return;

            foreach (var section in source.Properties())
            {
                if (!(section.Value is JObject sourceSection)) continue;

                if (!(target[section.Name] is JObject targetSection))
                {
                    targetSection = new JObject();
                    target[section.Name] = targetSection;
                }

                foreach (var entry in sourceSection.Properties())
                {
                    if (string.IsNullOrWhiteSpace(entry.Name)) continue;

                    var value = entry.Value.Type == JTokenType.String
                        ? entry.Value.Value<string>()
                        : entry.Value.ToString();
                    if (string.IsNullOrWhiteSpace(value)) continue;

                    targetSection[entry.Name.Trim()] = value;
                }
            }
        }

        private static string TryReadValue(Language language, string category, string key)
        {
            if (language == null || string.IsNullOrWhiteSpace(key)) return string.Empty;

            var section = category == "item" ? language.main :
                category == "building" ? language.buildings :
                category == "moodle" ? language.moodles :
                language.other;

            if (section == null) return string.Empty;

            if (section.TryGetValue(key, out var value)) return value ?? string.Empty;

            return string.Empty;
        }

        private static string GetPluginSortKey(PluginInfo pluginInfo)
        {
            if (pluginInfo?.Metadata != null && !string.IsNullOrWhiteSpace(pluginInfo.Metadata.GUID))
                return pluginInfo.Metadata.GUID.Trim();

            if (!string.IsNullOrWhiteSpace(pluginInfo?.Location))
                return pluginInfo.Location;

            return string.Empty;
        }

        private static Assembly ResolvePluginAssembly(PluginInfo pluginInfo)
        {
            var instanceAssembly = pluginInfo?.Instance != null ? pluginInfo.Instance.GetType().Assembly : null;
            if (instanceAssembly != null) return instanceAssembly;

            var normalizedLocation = NormalizeExistingPath(pluginInfo?.Location);
            if (string.IsNullOrWhiteSpace(normalizedLocation)) return null;

            return AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(assembly =>
                {
                    try
                    {
                        return string.Equals(NormalizeExistingPath(assembly.Location), normalizedLocation,
                            StringComparison.OrdinalIgnoreCase);
                    }
                    catch
                    {
                        return false;
                    }
                });
        }

        private static string NormalizeExistingPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;

            try
            {
                var fullPath = Path.GetFullPath(path);
                return File.Exists(fullPath) ? fullPath : null;
            }
            catch
            {
                return null;
            }
        }

        private static string NormalizeResourceName(string resourceName)
        {
            return string.IsNullOrWhiteSpace(resourceName)
                ? string.Empty
                : resourceName.Trim().Replace('/', '.').Replace('\\', '.');
        }

        private static bool ResourceNameMatchesLocale(string resourceName, string normalizedFileName)
        {
            if (string.IsNullOrWhiteSpace(resourceName) || string.IsNullOrWhiteSpace(normalizedFileName)) return false;

            var normalizedResourceName = NormalizeResourceName(resourceName);
            return string.Equals(normalizedResourceName, normalizedFileName, StringComparison.OrdinalIgnoreCase) ||
                   normalizedResourceName.EndsWith("." + normalizedFileName, StringComparison.OrdinalIgnoreCase);
        }

        private static void AddIfExists(ICollection<string> results, ISet<string> visitedPaths, string path)
        {
            var normalizedPath = NormalizeExistingPath(path);
            if (string.IsNullOrWhiteSpace(normalizedPath) || !visitedPaths.Add(normalizedPath)) return;

            results.Add(normalizedPath);
        }

        private static void AddRangeIfExists(ICollection<string> results, ISet<string> visitedPaths,
            IEnumerable<string> paths)
        {
            if (paths == null) return;

            foreach (var path in paths)
                AddIfExists(results, visitedPaths, path);
        }

        private static IEnumerable<string> EnumerateMatchingFiles(string rootPath, string fileName)
        {
            if (string.IsNullOrWhiteSpace(rootPath) || string.IsNullOrWhiteSpace(fileName) ||
                !Directory.Exists(rootPath))
                return Enumerable.Empty<string>();

            try
            {
                return Directory.EnumerateFiles(rootPath, fileName, SearchOption.AllDirectories);
            }
            catch (Exception ex)
            {
                Logger?.LogWarning($"Failed to scan locale overlays under '{rootPath}': {ex.Message}");
                return Enumerable.Empty<string>();
            }
        }

        private static string ResolveOverlayOwner(string path)
        {
            var normalizedPath = NormalizeExistingPath(path);
            if (string.IsNullOrWhiteSpace(normalizedPath)) return "<unknown>";

            foreach (var pluginInfo in Chainloader.PluginInfos.Values.Where(info => info != null))
            {
                var pluginLocation = NormalizeExistingPath(pluginInfo.Location);
                if (string.IsNullOrWhiteSpace(pluginLocation)) continue;

                var pluginDirectory = Path.GetDirectoryName(pluginLocation);
                if (string.IsNullOrWhiteSpace(pluginDirectory)) continue;

                if (!normalizedPath.StartsWith(pluginDirectory, StringComparison.OrdinalIgnoreCase)) continue;

                if (!string.IsNullOrWhiteSpace(pluginInfo.Metadata?.GUID))
                    return pluginInfo.Metadata.GUID.Trim();

                var assembly = ResolvePluginAssembly(pluginInfo);
                if (assembly != null) return assembly.GetName().Name;

                return pluginDirectory;
            }

            var configLocaleRoot = Path.Combine(Paths.ConfigPath, "CUCoreLib", "Locales");
            if (normalizedPath.StartsWith(configLocaleRoot, StringComparison.OrdinalIgnoreCase))
                return "CUCoreLib config locale folder";

            return Path.GetDirectoryName(normalizedPath) ?? "<unknown>";
        }

        private sealed class EmbeddedLocaleResource
        {
            public EmbeddedLocaleResource(Assembly assembly, string resourceName)
            {
                Assembly = assembly;
                ResourceName = resourceName;
            }

            public Assembly Assembly { get; }
            public string ResourceName { get; }
            public string DisplayName => $"{Assembly.GetName().Name}:{ResourceName}";
        }
    }
}
