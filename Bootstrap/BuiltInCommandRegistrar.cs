using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Bootstrap;
using CUCoreLib.BugReporting;
using CUCoreLib.ContentReload;
using CUCoreLib.Helpers;
using CUCoreLib.Registries;

namespace CUCoreLib.Bootstrap
{
    internal static class BuiltInCommandRegistrar
    {
        internal static void Register()
        {
            ConsoleCommandRegistry.Register("createLocale",
                LocaleLoader.Get("ccl_cmd_createLocale_desc",
                    "Writes or updates CUCoreLib generated locale data. WARNING: Overrides generated keys in the target file"),
                delegate(string[] args)
                {
                    string modGuid = null;
                    string path = null;

                    if (args.Length > 1)
                    {
                        if (LooksLikeLocalePath(args[1])) path = args[1];
                        else modGuid = args[1];
                    }

                    if (args.Length > 2) path = args[2];

                    var writtenPath = LocaleRegistry.WriteLocaleFile(path, modGuid);
                    var message = !string.IsNullOrWhiteSpace(writtenPath)
                        ? LocaleLoader.Format("ccl_cmd_createLocale_created", "created locale at {0}", writtenPath)
                        : !string.IsNullOrWhiteSpace(modGuid)
                            ? LocaleLoader.Format("ccl_cmd_createLocale_empty_mod",
                                "no locale entries were registered by '{0}'! Nothing was written :(", modGuid.Trim())
                            : LocaleLoader.Get("ccl_cmd_createLocale_empty",
                                "no locale entries were registered in your mods. Nothing was written as such :(");
                    CUCoreLibPlugin.Log.LogInfo(message);
                    CUCoreUtils.ConsoleLog(ConsoleScript.instance, message);
                },
                new Dictionary<int, List<string>>
                {
                    [0] = ContentReloadManager.GetLoadedModGuids().ToList()
                },
                (LocaleLoader.Get("ccl_cmd_createLocale_arg0_name", "modGuid"),
                    LocaleLoader.Get("ccl_cmd_createLocale_arg0_desc",
                        "Optional (you should really have it though) BepInEx plugin GUID. When given, writes only that mod's entries to EN-<modGuid>.json.")),
                (LocaleLoader.Get("ccl_cmd_createLocale_arg1_name", "path"),
                    LocaleLoader.Get("ccl_cmd_createLocale_arg1_desc",
                        "Optional output file or folder. Defaults to BepInEx/config/CUCoreLib/Locales/EN-<modGuid>.json")));

            ConsoleCommandRegistry.Register("modlist",
                LocaleLoader.Get("ccl_cmd_modlist_desc",
                    "Prints the loaded BepInEx plugin list to the in-game console and Unity log."),
                delegate
                {
                    var unknownPlugin = LocaleLoader.Get("ccl_cmd_modlist_unknown_plugin", "Unknown Plugin");
                    var loadedPlugins = Chainloader.PluginInfos.Values
                        .OrderBy(plugin => plugin.Metadata?.Name ?? plugin.Metadata?.GUID ?? string.Empty)
                        .Select(plugin =>
                        {
                            var name = plugin.Metadata?.Name ?? plugin.Metadata?.GUID ?? unknownPlugin;
                            var version = plugin.Metadata?.Version?.ToString() ?? "unknown";
                            var guid = plugin.Metadata?.GUID ?? "unknown.guid";
                            return $"  {name} v{version} ({guid})";
                        }).ToList();

                    var summary = LocaleLoader.Format("ccl_cmd_modlist_summary", "Loaded mods ({0}):",
                        loadedPlugins.Count);
                    CUCoreLibPlugin.Log.LogInfo(summary);
                    foreach (var line in loadedPlugins) CUCoreLibPlugin.Log.LogInfo(line);

                    var console = ConsoleScript.instance;
                    if (console == null) return;
                    CUCoreUtils.ConsoleLog(console, summary);
                    foreach (var line in loadedPlugins) CUCoreUtils.ConsoleLog(console, line);
                });

            ConsoleCommandRegistry.Register("bug-report",
                LocaleLoader.Get("ccl_cmd_bugreport_desc",
                    "Sends a diagnostic bug report with debug logs. Thanks!"),
                BugReportService.RunCommand,
                new Dictionary<int, List<string>>
                {
                    [2] = new List<string> { "low", "medium", "high", "critical" }
                },
                (LocaleLoader.Get("ccl_cmd_bugreport_arg0_name", "description"),
                    LocaleLoader.Get("ccl_cmd_bugreport_arg0_desc",
                        "Optional description in quotation marks \"\". Optional, but highly recommended.")),
                (LocaleLoader.Get("ccl_cmd_bugreport_arg1_name", "bool screenshot"),
                    LocaleLoader.Get("ccl_cmd_bugreport_arg1_desc",
                        "True/false. Captures the current game screen if true. Optional.")),
                (LocaleLoader.Get("ccl_cmd_bugreport_arg2_name", "severity"),
                    LocaleLoader.Get("ccl_cmd_bugreport_arg2_desc", "low/medium/high/critical. Optional.")));

            ConsoleCommandRegistry.Register("reloadcontent",
                LocaleLoader.Get("ccl_cmd_reloadcontent_desc",
                    "Strictly reloads item/liquid/recipe/locale content from a rebuilt mod DLL."),
                delegate(string[] args)
                {
                    if (args.Length < 2)
                        throw new Exception(LocaleLoader.Get("ccl_cmd_reloadcontent_usage",
                            "Usage: reloadcontent [modGuid]"));
                    var result = ContentReloadManager.Reload(args[1]);
                    ContentReloadManager.WriteReloadSummaryToConsole(ConsoleScript.instance, result);
                }, new Dictionary<int, List<string>>
                {
                    [0] = ContentReloadManager.GetLoadedModGuids().ToList()
                },
                (LocaleLoader.Get("ccl_cmd_reloadcontent_arg0_name", "modGuid"),
                    LocaleLoader.Get("ccl_cmd_reloadcontent_arg0_desc",
                        "BepInEx plugin GUID to strictly reload from a rebuilt DLL.")));

            ConsoleCommandRegistry.Register("autohotreload",
                LocaleLoader.Get("ccl_cmd_autohotreload_desc",
                    "Enables automatic hot reloading after detecting a loaded mod DLL file change."),
                delegate(string[] args)
                {
                    if (args.Length < 3)
                        throw new Exception(LocaleLoader.Get("ccl_cmd_autohotreload_usage",
                            "Usage: autohotreload [modGuid] [enable]"));
                    if (!bool.TryParse(args[2], out var enabled))
                        throw new Exception(LocaleLoader.Get("ccl_cmd_autohotreload_bool",
                            "Enable must be 'true' or 'false'."));

                    var success = ContentReloadManager.ConfigureAutoHotRefresh(args[1], enabled, out var message);
                    if (!success) throw new Exception(message);
                    CUCoreUtils.ConsoleLog(ConsoleScript.instance, message);
                }, null,
                (LocaleLoader.Get("ccl_cmd_autohotreload_arg0_name", "modGuid"),
                    LocaleLoader.Get("ccl_cmd_autohotreload_arg0_desc",
                        "BepInEx plugin GUID that previously called ContentReloadManager.EnableHotReload(GUID).")),
                (LocaleLoader.Get("ccl_cmd_autohotreload_arg1_name", "enable"),
                    LocaleLoader.Get("ccl_cmd_autohotreload_arg1_desc",
                        "true to enable watch mode for that DLL, false to disable it.")));
        }

        internal static void RefreshLocalizedCommands()
        {
            UpdateCommand("createLocale",
                LocaleLoader.Get("ccl_cmd_createLocale_desc",
                    "Writes or updates CUCoreLib generated locale data. WARNING: Overrides generated keys in the target file"),
                (LocaleLoader.Get("ccl_cmd_createLocale_arg0_name", "modGuid"),
                    LocaleLoader.Get("ccl_cmd_createLocale_arg0_desc",
                        "Optional (you should really have it though) BepInEx plugin GUID. When given, writes only that mod's entries to EN-<modGuid>.json.")),
                (LocaleLoader.Get("ccl_cmd_createLocale_arg1_name", "path"),
                    LocaleLoader.Get("ccl_cmd_createLocale_arg1_desc",
                        "Optional output file or folder. Defaults to BepInEx/config/CUCoreLib/Locales/EN-<modGuid>.json")));

            UpdateCommand("modlist",
                LocaleLoader.Get("ccl_cmd_modlist_desc",
                    "Prints the loaded BepInEx plugin list to the in-game console and Unity log."));

            UpdateCommand("bug-report",
                LocaleLoader.Get("ccl_cmd_bugreport_desc",
                    "Sends a diagnostic bug report with debug logs. Thanks!"),
                (LocaleLoader.Get("ccl_cmd_bugreport_arg0_name", "description"),
                    LocaleLoader.Get("ccl_cmd_bugreport_arg0_desc",
                        "Optional description in quotation marks \"\". Optional, but highly recommended.")),
                (LocaleLoader.Get("ccl_cmd_bugreport_arg1_name", "bool screenshot"),
                    LocaleLoader.Get("ccl_cmd_bugreport_arg1_desc",
                        "True/false. Captures the current game screen if true. Optional.")),
                (LocaleLoader.Get("ccl_cmd_bugreport_arg2_name", "severity"),
                    LocaleLoader.Get("ccl_cmd_bugreport_arg2_desc", "low/medium/high/critical. Optional.")));

            UpdateCommand("reloadcontent",
                LocaleLoader.Get("ccl_cmd_reloadcontent_desc",
                    "Strictly reloads item/liquid/recipe/locale content from a rebuilt mod DLL."),
                (LocaleLoader.Get("ccl_cmd_reloadcontent_arg0_name", "modGuid"),
                    LocaleLoader.Get("ccl_cmd_reloadcontent_arg0_desc",
                        "BepInEx plugin GUID to strictly reload from a rebuilt DLL.")));

            UpdateCommand("autohotreload",
                LocaleLoader.Get("ccl_cmd_autohotreload_desc",
                    "Enables automatic hot reloading after detecting a loaded mod DLL file change."),
                (LocaleLoader.Get("ccl_cmd_autohotreload_arg0_name", "modGuid"),
                    LocaleLoader.Get("ccl_cmd_autohotreload_arg0_desc",
                        "BepInEx plugin GUID that previously called ContentReloadManager.EnableHotReload(GUID).")),
                (LocaleLoader.Get("ccl_cmd_autohotreload_arg1_name", "enable"),
                    LocaleLoader.Get("ccl_cmd_autohotreload_arg1_desc",
                        "true to enable watch mode for that DLL, false to disable it.")));
        }

        private static void UpdateCommand(string name, string description, params (string, string)[] argDescription)
        {
            var registered = ConsoleCommandRegistry.FindRegistered(name);
            if (registered != null)
            {
                registered.description = description;
                registered.argDescription = argDescription ?? Array.Empty<(string, string)>();
            }

            if (ConsoleScript.Commands == null) return;

            var live = ConsoleScript.SearchExact(name);
            if (live != null && !ReferenceEquals(live, registered))
            {
                live.description = description;
                live.argDescription = argDescription ?? Array.Empty<(string, string)>();
            }
        }

        private static bool LooksLikeLocalePath(string arg)
        {
            if (string.IsNullOrWhiteSpace(arg)) return false;

            var trimmed = arg.Trim();
            return trimmed.IndexOf('/') >= 0 || trimmed.IndexOf('\\') >= 0 ||
                   trimmed.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
        }
    }
}
