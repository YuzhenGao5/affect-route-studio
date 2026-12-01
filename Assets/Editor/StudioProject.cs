using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEditor.XR.Management;
using UnityEditor.XR.Management.Metadata;
using UnityEditor.XR.OpenXR.Features;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.XR.Management;
using UnityEngine.XR.OpenXR;
using UnityEngine.XR.OpenXR.Features;
using UnityEngine.XR.OpenXR.Features.Interactions;

namespace AffectRoute.Editor
{
    public static class StudioProject
    {
        private const string Menu = "Affect Route Studio/";
        private const string ScenePath = "Assets/Scenes/AffectRouteStudio.unity";
        private const string XrSettingsPath = "Assets/XR/XRGeneralSettingsPerBuildTarget.asset";
        private const string OpenXrLoaderType = "UnityEngine.XR.OpenXR.OpenXRLoader";
        private const BuildTargetGroup Standalone = BuildTargetGroup.Standalone;
        private static readonly Type[] ControllerProfileTypes =
        {
            typeof(KHRSimpleControllerProfile),
            typeof(HTCViveControllerProfile),
            typeof(ValveIndexControllerProfile),
            typeof(OculusTouchControllerProfile)
        };

        [InitializeOnLoadMethod]
        private static void ScheduleFirstOpen()
        {
            if (!Application.isBatchMode)
                EditorApplication.update += OpenStudioOnFirstImport;
        }

        private static void OpenStudioOnFirstImport()
        {
            string marker = Path.GetFullPath(Path.Combine(Application.dataPath, "../Library/AffectRouteStudioOpened"));
            if (File.Exists(marker) || EditorApplication.isPlayingOrWillChangePlaymode)
            {
                EditorApplication.update -= OpenStudioOnFirstImport;
                return;
            }
            if (EditorApplication.isCompiling || EditorApplication.isUpdating) return;
            var active = SceneManager.GetActiveScene();
            if (!active.IsValid() || !active.isLoaded) return;
            EditorApplication.update -= OpenStudioOnFirstImport;
            if (string.IsNullOrEmpty(active.path) && !active.isDirty && SceneManager.sceneCount == 1)
                active = EditorSceneManager.OpenScene(ScenePath);
            File.WriteAllText(marker, active.path);
            Debug.Log("Affect Route Studio first import opened scene: " + active.path);
        }

        [MenuItem(Menu + "Open Studio", false, 1)]
        public static void OpenStudio()
        {
            if (EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                EditorSceneManager.OpenScene(ScenePath);
        }

        [MenuItem(Menu + "Enable Windows OpenXR", false, 20)]
        public static void EnableWindowsOpenXr()
        {
            var profiles = LoadControllerProfiles();
            var standalone = GetOrCreateStandaloneXrSettings();
            SetOpenXrLoader(standalone.Manager, true);
            foreach (var profile in profiles)
                SetProfileEnabled(profile, true);
            standalone.InitManagerOnStart = true;
            EditorUtility.SetDirty(standalone);
            AssetDatabase.SaveAssets();
            Debug.Log("Windows OpenXR enabled. Set your headset software's OpenXR runtime before entering Play mode.");
        }

        [MenuItem(Menu + "Disable Windows OpenXR", false, 21)]
        public static void DisableWindowsOpenXr()
        {
            var standalone = XRGeneralSettingsPerBuildTarget.XRGeneralSettingsForBuildTarget(Standalone);
            if (standalone == null)
                return;

            var manager = standalone.Manager;
            SetOpenXrLoader(manager, false);
            if (manager == null || manager.activeLoaders.Count == 0)
                standalone.InitManagerOnStart = false;
            EditorUtility.SetDirty(standalone);
            AssetDatabase.SaveAssets();
            Debug.Log("Windows OpenXR disabled. The scene can now run in desktop mode without an XR runtime.");
        }

        [MenuItem(Menu + "Build Windows Desktop", false, 30)]
        public static void BuildDesktop() => BuildWindowsPlayer("AffectRoute-Desktop", false);

        [MenuItem(Menu + "Build Windows PC VR", false, 31)]
        public static void BuildPCVR() => BuildWindowsPlayer("AffectRoute-PCVR", true);

        public static void BuildBoth()
        {
            BuildDesktop();
            BuildPCVR();
        }

        private static void BuildWindowsPlayer(string folder, bool includeOpenXr)
        {
            const BuildTarget target = BuildTarget.StandaloneWindows64;
            if (!BuildPipeline.IsBuildTargetSupported(Standalone, target))
                throw new InvalidOperationException("Install Windows Build Support (Mono) for this Unity Editor.");

            if (AssetDatabase.LoadAssetAtPath<SceneAsset>(ScenePath) == null)
                throw new FileNotFoundException("Missing build scene",ScenePath);

            // OpenXR build callbacks consult their settings even when the desktop build has no XR loader.
            var profiles = LoadControllerProfiles();
            var previousProfiles = profiles.Select(profile => profile.enabled).ToArray();
            var standalone = XRGeneralSettingsPerBuildTarget.XRGeneralSettingsForBuildTarget(Standalone);
            var previousLoader = HasOpenXrLoader(standalone?.Manager);
            var previousStartup = standalone?.InitManagerOnStart ?? false;
            if (includeOpenXr)
                standalone = GetOrCreateStandaloneXrSettings();

            var projectRoot = Path.GetDirectoryName(Application.dataPath);
            var pack = Path.Combine(Application.dataPath, "Resources", "AffectToolkit", "Layered");
            // Unity bundles every Resources asset, including files from an earlier local import.
            bool hasResearchAudio = Directory.Exists(pack) && Directory.EnumerateFiles(pack, "marcell-*.bytes").Any();
            var outputDirectory = hasResearchAudio ? Path.Combine(projectRoot, "Builds", "ResearchLocal", folder)
                : Path.Combine(projectRoot, "Builds", folder);
            Directory.CreateDirectory(outputDirectory);
            var executable = Path.Combine(outputDirectory, "AffectRoute.exe");

            try
            {
                if (standalone != null)
                {
                    SetOpenXrLoader(standalone.Manager, includeOpenXr);
                    standalone.InitManagerOnStart = includeOpenXr;
                    EditorUtility.SetDirty(standalone);
                }

                if (includeOpenXr)
                {
                    foreach (var profile in profiles)
                        SetProfileEnabled(profile, true);
                }
                AssetDatabase.SaveAssets();

                var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
                {
                    scenes = new[] { ScenePath },
                    locationPathName = executable,
                    target = target,
                    options = BuildOptions.None
                });

                if (report.summary.result != BuildResult.Succeeded)
                    throw new InvalidOperationException($"Windows build {report.summary.result}. See the Unity build log.");

                Debug.Log($"Windows build complete: {executable}");
            }
            finally
            {
                if (standalone != null)
                {
                    SetOpenXrLoader(standalone.Manager, previousLoader);
                    standalone.InitManagerOnStart = previousStartup;
                    EditorUtility.SetDirty(standalone);
                }

                for (int i = 0; i < profiles.Length; i++)
                    SetProfileEnabled(profiles[i], previousProfiles[i]);
                AssetDatabase.SaveAssets();
            }
        }

        private static bool HasOpenXrLoader(XRManagerSettings manager)
        {
            return manager != null && manager.activeLoaders.Any(loader =>
                loader != null && loader.GetType().FullName == OpenXrLoaderType);
        }

        private static void SetOpenXrLoader(XRManagerSettings manager, bool enabled)
        {
            if (HasOpenXrLoader(manager) == enabled)
                return;

            var changed = enabled
                ? XRPackageMetadataStore.AssignLoader(manager, OpenXrLoaderType, Standalone)
                : XRPackageMetadataStore.RemoveLoader(manager, OpenXrLoaderType, Standalone);
            if (!changed || HasOpenXrLoader(manager) != enabled)
            {
                throw new InvalidOperationException(
                    "Unity could not change the OpenXR loader. Check Project Settings > XR Plug-in Management > Windows, Mac, Linux.");
            }
        }

        private static OpenXRFeature[] LoadControllerProfiles()
        {
            FeatureHelpers.RefreshFeatures(Standalone);
            var settings = OpenXRSettings.GetSettingsForBuildTargetGroup(Standalone);
            if (settings == null)
                throw new InvalidOperationException("Unity could not initialize the standalone OpenXR feature settings.");

            return ControllerProfileTypes.Select(settings.GetFeature).Where(feature => feature != null).ToArray();
        }

        private static void SetProfileEnabled(OpenXRFeature profile, bool enabled)
        {
            if (profile.enabled != enabled)
            {
                profile.enabled = enabled;
                EditorUtility.SetDirty(profile);
            }
        }

        private static XRGeneralSettings GetOrCreateStandaloneXrSettings()
        {
            var settings = GetOrCreateXrSettings();
            if (!settings.HasManagerSettingsForBuildTarget(Standalone))
            {
                settings.CreateDefaultManagerSettingsForBuildTarget(Standalone);
                EditorUtility.SetDirty(settings);
            }
            return settings.SettingsForBuildTarget(Standalone);
        }

        private static XRGeneralSettingsPerBuildTarget GetOrCreateXrSettings()
        {
            var key = XRGeneralSettings.k_SettingsKey;
            if (EditorBuildSettings.TryGetConfigObject<XRGeneralSettingsPerBuildTarget>(key, out var settings))
                return settings;

            settings = AssetDatabase.LoadAssetAtPath<XRGeneralSettingsPerBuildTarget>(XrSettingsPath);
            if (settings == null)
            {
                if (!AssetDatabase.IsValidFolder("Assets/XR"))
                    AssetDatabase.CreateFolder("Assets", "XR");

                settings = ScriptableObject.CreateInstance<XRGeneralSettingsPerBuildTarget>();
                AssetDatabase.CreateAsset(settings, XrSettingsPath);
            }

            EditorBuildSettings.AddConfigObject(key, settings, true);
            return settings;
        }
    }
}
