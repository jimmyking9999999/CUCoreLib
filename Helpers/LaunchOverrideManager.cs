using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using CUCoreLib.Networking;
using UnityEngine.SceneManagement;
using UnityEngine;

namespace CUCoreLib.Helpers
{
    internal static class LaunchOverrideManager
    {
        private const string SectionName = "Launch Overrides";
        private const string QuickTestStateDirectoryName = "CUCoreLib";
        private const string QuickTestStateFileName = "multiplayerQuickTest.state";
        private const string DefaultQuickTestAddress = "127.0.0.1:7790";
        private const string HostUserName = "Host";
        private const string ClientUserName = "Client";

        private static ConfigFile _configFile;
        private static ConfigEntry<bool> _launchInSandbox;
        private static ConfigEntry<bool> _launchInDebugWorld;
        private static ConfigEntry<bool> _multiplayerQuickTest;
        private static ConfigEntry<string> _multiplayerQuickTestAddress;
        private static bool _launchOverrideConsumed;
        private static bool _pendingSandboxCourse;
        private static bool _multiplayerQuickTestConsumed;
        private static string _quickTestStatePath;

        internal static void Initialize()
        {
            if (_configFile != null) return;

            _quickTestStatePath = Path.Combine(Paths.ConfigPath, QuickTestStateDirectoryName, QuickTestStateFileName);
            _configFile = CUCoreLibPlugin.GetOrCreateSharedConfig();
            _launchInSandbox = CUCoreLibPlugin.BindSharedConfig(
                SectionName,
                "launchInSandbox",
                false,
                "When true, every game launch skips the menu and opens the tutorial sandbox course.");
            _launchInDebugWorld = CUCoreLibPlugin.BindSharedConfig(
                SectionName,
                "launchInDebugWorld",
                false,
                "When true, every game launch skips the menu and starts a normal run with debugworld enabled.");
            _multiplayerQuickTest = CUCoreLibPlugin.BindSharedConfig(
                SectionName,
                "multiplayerQuickTest",
                false,
                "When true, the first local game instance becomes localhost Host and the second becomes localhost Client for quick multiplayer testing.");
            _multiplayerQuickTestAddress = CUCoreLibPlugin.BindSharedConfig(
                SectionName,
                "multiplayerQuickTestAddress",
                DefaultQuickTestAddress,
                "The localhost multiplayer address used by multiplayerQuickTest.");
        }

        internal static bool TryConsumeMenuLaunchOverride(PreRunScript menu)
        {
            if (_launchOverrideConsumed || menu == null) return false;

            _launchOverrideConsumed = true;

            if (TryConsumeMultiplayerQuickTest(menu)) return true;

            if (_launchInSandbox != null && _launchInSandbox.Value)
            {
                _pendingSandboxCourse = true;
                SaveSystem.loadedRun = false;
                PlayerPrefs.SetInt("tutorial", 1);
                PlayerPrefs.SetInt("radlinedisable", 0);
                WorldGeneration.runSettings = null;
                menu.StartCoroutine(menu.WaitLoad());
                //CUCoreLibPlugin.Log?.LogInfo("launchInSandbox is on in CUCoreLib.cfg, skipping the menu to the sandbox course...");
                return true;
            }

            if (_launchInDebugWorld == null || !_launchInDebugWorld.Value) return false;

            SaveSystem.loadedRun = false;
            WorldGeneration.runSettings = new Dictionary<string, object>(RunSettings.GetPreset("normal").presetValues);
            SceneManager.sceneLoaded += ApplyPendingDebugWorld;
            menu.StartCoroutine(menu.WaitLoad());
            CUCoreLibPlugin.Log?.LogInfo("Starting normal debug world...");
            return true;
        }

        private static void ApplyPendingDebugWorld(Scene scene, LoadSceneMode mode)
        {
            if (WorldGeneration.world == null) return;

            SceneManager.sceneLoaded -= ApplyPendingDebugWorld;
            WorldGeneration.world.biomeOverride = WorldGeneration.OverrideSceneType.Debug;
        }

        internal static bool TryConsumePendingSandboxCourse(TutorialHandler tutorialHandler)
        {
            if (!_pendingSandboxCourse || tutorialHandler == null) return false;

            _pendingSandboxCourse = false;
            tutorialHandler.StartCourse(typeof(SandboxCourse));
            if (tutorialHandler.courseSelectScreen != null) tutorialHandler.courseSelectScreen.SetActive(false);

            // CUCoreLibPlugin.Log?.LogInfo("Started the sandbox course.");
            return true;
        }

        private static bool TryConsumeMultiplayerQuickTest(PreRunScript menu)
        {
            if (_multiplayerQuickTestConsumed || _multiplayerQuickTest == null || !_multiplayerQuickTest.Value)
                return false;

            _multiplayerQuickTestConsumed = true;
            if (!MultiplayerBridge.TryResolveRuntime())
            {
                return false;
            }

            var role = ClaimQuickTestRole(out var clientSlot);
            if (role == QuickTestRole.None)
            {
                return false;
            }

            var address = NormalizeQuickTestAddress(_multiplayerQuickTestAddress?.Value);
            // Host -> Client, Client2, Client3...
            var username = role == QuickTestRole.Host
                ? HostUserName
                : clientSlot <= 1 ? ClientUserName : ClientUserName + clientSlot.ToString(CultureInfo.InvariantCulture);
            if (!MultiplayerBridge.TryConfigureLocalIdentity(username, address))
            {
                return false;
            }

            var started = role == QuickTestRole.Host
                ? MultiplayerBridge.TryStartLocalQuickTestHost(address)
                : MultiplayerBridge.TryStartLocalQuickTestClient(address);

            if (!started)
            {
                CUCoreLibPlugin.Log?.LogWarning("CCL failed to start localhost " + role + ".");
                return false;
            }

            if (role == QuickTestRole.Host)
            {
                MultiplayerBridge.TryEnableHostCheats();

                CUCoreUtils.StartCoroutine(HostQuickTestStartRoutine(menu));
                return true;
            }

            CUCoreUtils.StartCoroutine(ClientQuickTestStartRoutine());
            return true;
        }

        private static System.Collections.IEnumerator HostQuickTestStartRoutine(PreRunScript menu)
        {
            Application.runInBackground = true;
            yield return new WaitForSecondsRealtime(3f);

            TrySkipWarningScreen();
            ScrollableText.ForceClose();

            var liveMenu = menu != null ? menu : UnityEngine.Object.FindObjectOfType<PreRunScript>();
            if (liveMenu == null)
            {
                yield break;
            }

            if (_launchInSandbox != null && _launchInSandbox.Value)
            {
                liveMenu.StartTutorial();
                yield return AutoConfirmCharacterSelectRoutine();
                yield break;
            }

            if (_launchInDebugWorld != null && _launchInDebugWorld.Value)
            {
                MultiplayerBridge.TryStartDebugWorld();
            }

        }

        private static System.Collections.IEnumerator ClientQuickTestStartRoutine()
        {
            Application.runInBackground = true;
            yield return new WaitForSecondsRealtime(1f);
            TrySkipWarningScreen();

            if ((_launchInSandbox != null && _launchInSandbox.Value) ||
                (_launchInDebugWorld != null && _launchInDebugWorld.Value))
                yield return AutoConfirmCharacterSelectRoutine();
        }

        private static System.Collections.IEnumerator AutoConfirmCharacterSelectRoutine()
        {
            while (WorldGeneration.world == null)
            {
                MultiplayerBridge.TryConfirmCharacterSelect();

                yield return new WaitForSecondsRealtime(0.5f);
            }
        }

        private static void TrySkipWarningScreen()
        {
            var warning = GameObject.Find("Canvas/Warning");
            if (warning != null && warning.activeSelf) warning.SetActive(false);
        }

        private static string NormalizeQuickTestAddress(string address)
        {
            var trimmed = string.IsNullOrWhiteSpace(address) ? DefaultQuickTestAddress : address.Trim();

            // Apparently 'localhost' isn't recognized >>
            return trimmed.StartsWith("localhost", StringComparison.OrdinalIgnoreCase)
                ? "127.0.0.1" + trimmed.Substring("localhost".Length)
                : trimmed;
        }

        private static QuickTestRole ClaimQuickTestRole(out int clientSlot)
        {
            clientSlot = 0;
            try
            {
                var directory = Path.GetDirectoryName(_quickTestStatePath);
                if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);

                var state = LoadQuickTestState().Normalize();
                var processId = Process.GetCurrentProcess().Id;

                if (state.HostProcessId == processId) return QuickTestRole.Host;
                if (state.ClientSlots.TryGetValue(processId, out clientSlot)) return QuickTestRole.Client;

                if (state.HostProcessId == 0)
                {
                    state.HostProcessId = processId;
                    state.ClientSlots.Clear();
                    SaveQuickTestState(state);
                    return QuickTestRole.Host;
                }

                clientSlot = 1;
                while (state.ClientSlots.ContainsValue(clientSlot)) clientSlot++;
                state.ClientSlots[processId] = clientSlot;
                SaveQuickTestState(state);
                return QuickTestRole.Client;
            }
            catch (Exception ex)
            {
                CUCoreLibPlugin.Log?.LogWarning("CUCoreLib multiplayer testing failed to assign role..?\n" + ex);
                return QuickTestRole.None;
            }
        }

        private static QuickTestState LoadQuickTestState()
        {
            var state = new QuickTestState();
            if (!File.Exists(_quickTestStatePath)) return state;

            try
            {
                var parts = File.ReadAllText(_quickTestStatePath, Encoding.UTF8).Split('|');
                state.HostProcessId = ParseInt(parts[0]);
                if (parts.Length < 2) return state;

                foreach (var entry in parts[1].Split(','))
                {
                    var pair = entry.Split(':');
                    if (pair.Length != 2) continue;

                    var pid = ParseInt(pair[0]);
                    var slot = ParseInt(pair[1]);
                    if (pid > 0 && slot > 0) state.ClientSlots[pid] = slot;
                }
            }
            catch
            {
                return new QuickTestState();
            }

            return state;
        }

        private static void SaveQuickTestState(QuickTestState state)
        {
            var clients = new List<string>();
            foreach (var pair in state.ClientSlots)
                clients.Add(pair.Key.ToString(CultureInfo.InvariantCulture) + ":" + pair.Value.ToString(CultureInfo.InvariantCulture));

            var serialized = state.HostProcessId.ToString(CultureInfo.InvariantCulture) + "|" + string.Join(",", clients);
            File.WriteAllText(_quickTestStatePath, serialized, Encoding.UTF8);
        }

        private static int ParseInt(string value)
        {
            return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
        }

        private static bool IsProcessAlive(int processId)
        {
            if (processId <= 0) return false;

            try
            {
                var process = Process.GetProcessById(processId);
                return !process.HasExited && process.ProcessName == Process.GetCurrentProcess().ProcessName;
            }
            catch
            {
                return false;
            }
        }

        private enum QuickTestRole
        {
            None,
            Host,
            Client
        }

        private sealed class QuickTestState
        {
            public int HostProcessId;
            public readonly Dictionary<int, int> ClientSlots = new Dictionary<int, int>();

            public QuickTestState Normalize()
            {
                if (!IsProcessAlive(HostProcessId)) HostProcessId = 0;

                var dead = new List<int>();
                foreach (var pid in ClientSlots.Keys)
                    if (!IsProcessAlive(pid)) dead.Add(pid);
                foreach (var pid in dead) ClientSlots.Remove(pid);

                return this;
            }
        }
    }
}
