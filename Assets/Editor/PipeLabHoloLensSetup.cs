using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.MixedReality.Toolkit;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEditor.XR.Management;
using UnityEditor.XR.Management.Metadata;
using UnityEditor.XR.OpenXR.Features;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.XR.OpenXR;
using UnityEngine.XR.OpenXR.Features;

namespace PipeLab.Integration.EditorTools
{
    /// <summary>
    /// Validates and applies the HoloLens 2 settings. Every rule is idempotent: Configure only changes what
    /// Validate reports. Batchmode: -executeMethod PipeLab.Integration.EditorTools.PipeLabHoloLensSetup.ConfigureBatch
    /// (also ValidateBatch and BuildBatch). See HOLOLENS_SETUP.md.
    /// </summary>
    public static class PipeLabHoloLensSetup
    {
        private const string Menu = "PipeLab/HoloLens/";
        private const string Tag = "[PipeLab HoloLens] ";
        private const string ScenePath = "Assets/Scenes/SampleScene.unity";
        private const string ProfileFolder = "Assets/MixedRealityToolkit.Generated/CustomProfiles";
        private const string ProfilePath = ProfileFolder + "/PipeLabHoloLens2Profile.asset";
        private const string Hl2ProfileGuid = "7e7c962b9eb9dfa44993d5b2f2576752"; // MRTK 2.8.3 DefaultHoloLens2ConfigurationProfile
        private const string QualityLevel = "Low"; // no realtime shadows or extra pixel lights, full-resolution textures
        private const string AppName = "PipeLab";
        private const string AppDescription = "Build a pipe network, run water through it and see what bursts.";
        private const string IconFolder = "Assets/PipeLabApp/Icons/";
        private const string DefaultBuildFolder = "Builds/HoloLens";
        /// <summary>Exists only while a build with a server address runs; the client reads it from Resources.</summary>
        private const string ServerFile = "Assets/Resources/PipeLab/ServerAddress.txt";

        private const string MixedReality = "com.microsoft.openxr.feature.hololens";
        private const string HandTracking = "com.microsoft.openxr.feature.handtracking";
        private const string AppRemoting = "com.microsoft.openxr.feature.appremoting";
        private const string PlayModeRemoting = "com.microsoft.openxr.feature.playmoderemoting";
        private const string HandInteraction = "com.unity.openxr.feature.input.handtracking";
        private const string EyeGaze = "com.unity.openxr.feature.input.eyetracking";
        private const string MotionController = "com.unity.openxr.feature.input.microsoftmotioncontroller";

        private static readonly PlayerSettings.WSACapability[] Capabilities =
        {
            PlayerSettings.WSACapability.InternetClient,
            PlayerSettings.WSACapability.InternetClientServer,
            PlayerSettings.WSACapability.PrivateNetworkClientServer,
            PlayerSettings.WSACapability.SpatialPerception,
            PlayerSettings.WSACapability.GazeInput
        };

        private sealed class Rule
        {
            public string name;
            public Func<bool> passes;
            public Action fix;
            public bool required = true;
        }

        // ---------------------------------------------------------------- menu

        [MenuItem(Menu + "1. Validate Setup", priority = 1)]
        private static void ValidateMenu()
        {
            int failures = Validate();
            EditorUtility.DisplayDialog("PipeLab HoloLens", failures == 0
                ? "All required settings are correct." : failures + " required setting(s) need attention. See the Console.", "OK");
        }

        [MenuItem(Menu + "2. Configure Project", priority = 2)]
        private static void ConfigureMenu()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            int failures = Configure();
            EditorUtility.DisplayDialog("PipeLab HoloLens", failures == 0
                ? "The project is configured for HoloLens 2." : failures + " setting(s) could not be applied. See the Console.", "OK");
        }

        [MenuItem(Menu + "3. Build Visual Studio Solution", priority = 3)]
        private static void BuildMenu()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            string error = Build(DefaultBuildFolder);
            EditorUtility.DisplayDialog("PipeLab HoloLens", error ?? "Solution written to " + DefaultBuildFolder + ".", "OK");
        }

        [MenuItem(Menu + "Editor Remoting to Headset/Enable", priority = 20)]
        private static void EnableRemoting() => SetRemoting(true);

        [MenuItem(Menu + "Editor Remoting to Headset/Disable", priority = 21)]
        private static void DisableRemoting() => SetRemoting(false);

        // ----------------------------------------------------------- batchmode

        public static void ValidateBatch() => RunBatch(() => Validate() == 0);
        public static void ConfigureBatch() => RunBatch(() => Configure() == 0);

        /// <summary>Needs -buildTarget WindowsStoreApps on the command line. Optional: -pipelabBuildPath folder, -pipelabServer http://192.168.1.20:8000.</summary>
        public static void BuildBatch() => RunBatch(() =>
        {
            string error = Build(Argument("-pipelabBuildPath") ?? DefaultBuildFolder, Argument("-pipelabServer"));
            if (error != null) Debug.LogError(Tag + error);
            return error == null;
        });

        private static string Argument(string name)
        {
            string[] args = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(args, name);
            return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
        }

        private static void RunBatch(Func<bool> action)
        {
            bool success = false;
            try { success = action(); }
            catch (Exception exception) { Debug.LogException(exception); }
            if (Application.isBatchMode) EditorApplication.Exit(success ? 0 : 1);
        }

        // ---------------------------------------------------------------- core

        /// <summary>Logs every rule without changing settings and returns the number of required failures.</summary>
        public static int Validate()
        {
            int failures = 0;
            foreach (Rule rule in Rules()) if (!Passes(rule)) failures += Report(rule);
            failures += CheckScene(false);
            LogModuleState();
            Debug.Log(Tag + "Validation finished: " + failures + " required failure(s).");
            return failures;
        }

        /// <summary>Applies failing rules, then returns the number that are still failing.</summary>
        public static int Configure()
        {
            FeatureHelpers.RefreshFeatures(BuildTargetGroup.WSA);
            FeatureHelpers.RefreshFeatures(BuildTargetGroup.Standalone);
            int failures = 0;
            foreach (Rule rule in Rules())
            {
                if (Passes(rule)) continue;
                try { rule.fix(); }
                catch (Exception exception) { Debug.LogWarning(Tag + rule.name + ": " + exception.Message); }
                if (Passes(rule)) Debug.Log(Tag + "Fixed: " + rule.name);
                else failures += Report(rule);
            }
            failures += CheckScene(true);
            AssetDatabase.SaveAssets();
            LogModuleState();
            Debug.Log(Tag + "Configuration finished: " + failures + " required failure(s).");
            return failures;
        }

        private static bool Passes(Rule rule)
        {
            try { return rule.passes(); }
            catch (Exception exception)
            {
                Debug.LogWarning(Tag + rule.name + " could not be checked: " + exception.Message);
                return false;
            }
        }

        private static int Report(Rule rule)
        {
            if (rule.required) Debug.LogError(Tag + "Needs attention: " + rule.name);
            else Debug.LogWarning(Tag + "Recommended: " + rule.name);
            return rule.required ? 1 : 0;
        }

        private static IEnumerable<Rule> Rules()
        {
            yield return LoaderRule(BuildTargetGroup.WSA);

            yield return FeatureRule(BuildTargetGroup.WSA, MixedReality, true, "Mixed Reality Features");
            yield return FeatureRule(BuildTargetGroup.WSA, HandTracking, true, "Hand Tracking");
            yield return FeatureRule(BuildTargetGroup.WSA, HandInteraction, true, "Microsoft Hand Interaction Profile");
            yield return FeatureRule(BuildTargetGroup.WSA, EyeGaze, true, "Eye Gaze Interaction Profile");
            yield return FeatureRule(BuildTargetGroup.WSA, MotionController, true, "Microsoft Motion Controller Profile");
            yield return FeatureRule(BuildTargetGroup.WSA, AppRemoting, false, "Holographic app remoting");
            yield return FeatureRule(BuildTargetGroup.Standalone, AppRemoting, false, "Holographic app remoting");
            // Without a headset address, Play mode would try to connect to nothing instead of using hand simulation.
            yield return new Rule
            {
                name = "Standalone: Play mode remoting is off unless a headset address is set",
                passes = () => RemotingHostIsSet() ||
                    FeatureHelpers.GetFeatureWithIdForBuildTarget(BuildTargetGroup.Standalone, PlayModeRemoting)?.enabled != true,
                fix = () => SetFeature(BuildTargetGroup.Standalone, PlayModeRemoting, false)
            };

            yield return new Rule
            {
                name = "UWP renders single pass instanced with 16-bit depth submission",
                passes = () =>
                {
                    OpenXRSettings settings = OpenXRSettings.GetSettingsForBuildTargetGroup(BuildTargetGroup.WSA);
                    return settings != null && settings.renderMode == OpenXRSettings.RenderMode.SinglePassInstanced &&
                        settings.depthSubmissionMode == OpenXRSettings.DepthSubmissionMode.Depth16Bit;
                },
                fix = () =>
                {
                    OpenXRSettings settings = OpenXRSettings.GetSettingsForBuildTargetGroup(BuildTargetGroup.WSA);
                    settings.renderMode = OpenXRSettings.RenderMode.SinglePassInstanced;
                    settings.depthSubmissionMode = OpenXRSettings.DepthSubmissionMode.Depth16Bit;
                    EditorUtility.SetDirty(settings);
                }
            };
            yield return new Rule
            {
                name = "Player stereo rendering path is instanced",
                passes = () => PlayerSettings.stereoRenderingPath == StereoRenderingPath.Instancing,
                fix = () => PlayerSettings.stereoRenderingPath = StereoRenderingPath.Instancing
            };

            foreach (PlayerSettings.WSACapability capability in Capabilities)
                yield return new Rule
                {
                    name = "UWP capability " + capability,
                    passes = () => PlayerSettings.WSA.GetCapability(capability),
                    fix = () => PlayerSettings.WSA.SetCapability(capability, true)
                };
            yield return new Rule
            {
                name = "UWP targets the Holographic device family",
                passes = () => PlayerSettings.WSA.GetTargetDeviceFamily(PlayerSettings.WSATargetFamily.Holographic),
                fix = () => PlayerSettings.WSA.SetTargetDeviceFamily(PlayerSettings.WSATargetFamily.Holographic, true)
            };
            yield return new Rule
            {
                name = "UWP uses IL2CPP",
                passes = () => PlayerSettings.GetScriptingBackend(NamedBuildTarget.WindowsStoreApps) == ScriptingImplementation.IL2CPP,
                fix = () => PlayerSettings.SetScriptingBackend(NamedBuildTarget.WindowsStoreApps, ScriptingImplementation.IL2CPP),
                required = ModuleInstalled
            };
            yield return new Rule
            {
                name = "UWP builds an ARM64 D3D project (stored per user, not in the repo)",
                passes = () => EditorUserBuildSettings.wsaArchitecture == "ARM64" &&
                    EditorUserBuildSettings.wsaUWPBuildType == WSAUWPBuildType.D3D,
                fix = () =>
                {
                    EditorUserBuildSettings.wsaArchitecture = "ARM64";
                    EditorUserBuildSettings.wsaUWPBuildType = WSAUWPBuildType.D3D;
                },
                required = ModuleInstalled
            };
            yield return new Rule
            {
                name = "HTTP to the backend is allowed in development builds",
                passes = () => PlayerSettings.insecureHttpOption != InsecureHttpOption.NotAllowed,
                fix = () => PlayerSettings.insecureHttpOption = InsecureHttpOption.DevelopmentOnly
            };
            yield return new Rule
            {
                name = "UWP uses Direct3D 11",
                passes = () => PlayerSettings.GetGraphicsAPIs(BuildTarget.WSAPlayer).FirstOrDefault() == GraphicsDeviceType.Direct3D11,
                fix = () =>
                {
                    PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.WSAPlayer, false);
                    PlayerSettings.SetGraphicsAPIs(BuildTarget.WSAPlayer, new[] { GraphicsDeviceType.Direct3D11 });
                },
                required = false
            };
            yield return new Rule
            {
                name = "The app is called " + AppName,
                passes = () => PlayerSettings.productName == AppName && PlayerSettings.WSA.packageName == AppName &&
                    PlayerSettings.WSA.tileShortName == AppName && PlayerSettings.WSA.applicationDescription == AppDescription,
                fix = () =>
                {
                    PlayerSettings.productName = AppName;
                    PlayerSettings.WSA.packageName = AppName;
                    PlayerSettings.WSA.tileShortName = AppName;
                    PlayerSettings.WSA.applicationDescription = AppDescription;
                    PlayerSettings.WSA.tileBackgroundColor = new Color32(0x1f, 0x24, 0x2c, 0xff);
                    PlayerSettings.WSA.splashScreenBackgroundColor = new Color32(0x1c, 0x20, 0x27, 0xff);
                },
                required = false
            };
            foreach (PlayerSettings.WSAImageType image in new[]
            {
                PlayerSettings.WSAImageType.PackageLogo, PlayerSettings.WSAImageType.UWPSquare44x44Logo,
                PlayerSettings.WSAImageType.UWPSquare71x71Logo, PlayerSettings.WSAImageType.UWPSquare150x150Logo,
                PlayerSettings.WSAImageType.UWPSquare310x310Logo, PlayerSettings.WSAImageType.UWPWide310x150Logo,
                PlayerSettings.WSAImageType.SplashScreenImage
            })
            {
                string file = IconFolder + image.ToString().Replace("UWP", "").Replace("Logo", "").Replace("Package", "StoreLogo")
                    .Replace("SplashScreenImage", "SplashScreen") + ".png";
                yield return new Rule
                {
                    name = "App image " + image,
                    passes = () => PlayerSettings.WSA.GetVisualAssetsImage(image, PlayerSettings.WSAImageScale._200) == file,
                    fix = () => PlayerSettings.WSA.SetVisualAssetsImage(file, image, PlayerSettings.WSAImageScale._200),
                    required = false
                };
            }
            yield return new Rule
            {
                name = "UWP default quality level is " + QualityLevel,
                passes = () =>
                {
                    SerializedProperty entry = UwpQualityEntry(out _);
                    return entry != null && entry.intValue == Array.IndexOf(QualitySettings.names, QualityLevel);
                },
                fix = () =>
                {
                    int level = Array.IndexOf(QualitySettings.names, QualityLevel);
                    SerializedProperty entry = UwpQualityEntry(out SerializedObject settings);
                    if (level < 0 || entry == null) throw new InvalidOperationException("set it in Project Settings > Quality");
                    entry.intValue = level;
                    settings.ApplyModifiedPropertiesWithoutUndo();
                },
                required = false
            };
        }

        private static Rule LoaderRule(BuildTargetGroup group)
        {
            string loader = typeof(OpenXRLoader).FullName;
            return new Rule
            {
                name = group + " starts with the OpenXR loader",
                passes = () =>
                {
                    var general = XRGeneralSettingsPerBuildTarget.XRGeneralSettingsForBuildTarget(group);
                    return general != null && general.InitManagerOnStart && general.Manager != null &&
                        XRPackageMetadataStore.IsLoaderAssigned(loader, group);
                },
                fix = () =>
                {
                    var general = XRGeneralSettingsPerBuildTarget.XRGeneralSettingsForBuildTarget(group);
                    if (general == null || general.Manager == null)
                        throw new InvalidOperationException("open Project Settings > XR Plug-in Management once, then retry");
                    general.InitManagerOnStart = true;
                    if (!XRPackageMetadataStore.IsLoaderAssigned(loader, group))
                        XRPackageMetadataStore.AssignLoader(general.Manager, loader, group);
                    EditorUtility.SetDirty(general);
                    EditorUtility.SetDirty(general.Manager);
                }
            };
        }

        private static Rule FeatureRule(BuildTargetGroup group, string featureId, bool enabled, string label)
        {
            return new Rule
            {
                name = group + ": " + label + (enabled ? " enabled" : " disabled"),
                passes = () =>
                {
                    OpenXRFeature feature = FeatureHelpers.GetFeatureWithIdForBuildTarget(group, featureId);
                    return feature == null ? !enabled : feature.enabled == enabled;
                },
                fix = () => SetFeature(group, featureId, enabled)
            };
        }

        private static void SetFeature(BuildTargetGroup group, string featureId, bool enabled)
        {
            OpenXRFeature feature = FeatureHelpers.GetFeatureWithIdForBuildTarget(group, featureId);
            if (feature == null)
                throw new InvalidOperationException(featureId + " is missing; check that its package is installed");
            feature.enabled = enabled;
            EditorUtility.SetDirty(feature);
        }

        // The plugin stores the address per user, outside the Assets folder.
        private static bool RemotingHostIsSet()
        {
            const string path = "UserSettings/MixedRealityOpenXRRemotingSettings.asset";
            return File.Exists(path) && System.Text.RegularExpressions.Regex.IsMatch(
                File.ReadAllText(path), "RemoteHostName[^:]*:\\s*\"[^\"]+\"");
        }

        private static void SetRemoting(bool enabled)
        {
            try
            {
                if (enabled) SetFeature(BuildTargetGroup.Standalone, AppRemoting, false);
                SetFeature(BuildTargetGroup.Standalone, PlayModeRemoting, enabled);
                AssetDatabase.SaveAssets();
                Debug.Log(Tag + "Editor remoting " + (enabled
                    ? "enabled. Enter the headset address under Mixed Reality > Remoting > Holographic Remoting for Play Mode." : "disabled."));
            }
            catch (Exception exception) { Debug.LogError(Tag + exception.Message); }
        }

        private static SerializedProperty UwpQualityEntry(out SerializedObject settings)
        {
            settings = null;
            UnityEngine.Object asset = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/QualitySettings.asset").FirstOrDefault();
            if (asset == null) return null;
            settings = new SerializedObject(asset);
            SerializedProperty map = settings.FindProperty("m_PerPlatformDefaultQuality");
            for (int i = 0; map != null && i < map.arraySize; i++)
            {
                SerializedProperty pair = map.GetArrayElementAtIndex(i);
                if (pair.FindPropertyRelative("first")?.stringValue == "Windows Store Apps")
                    return pair.FindPropertyRelative("second");
            }
            return null;
        }

        // --------------------------------------------------------------- scene

        private static int CheckScene(bool apply)
        {
            if (!File.Exists(ScenePath))
            {
                Debug.LogError(Tag + "Scene not found: " + ScenePath);
                return 1;
            }
            Scene scene = SceneManager.GetSceneByPath(ScenePath);
            bool opened = !scene.isLoaded;
            if (opened) scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Additive);
            try { return CheckOpenScene(scene, apply); }
            finally { if (opened) EditorSceneManager.CloseScene(scene, true); }
        }

        private static int CheckOpenScene(Scene scene, bool apply)
        {
            int failures = 0;
            bool changed = false;
            GameObject[] roots = scene.GetRootGameObjects();

            MixedRealityToolkit toolkit = roots.SelectMany(root => root.GetComponentsInChildren<MixedRealityToolkit>(true)).FirstOrDefault();
            if (toolkit == null)
            {
                Debug.LogError(Tag + "The scene has no MixedRealityToolkit object. Use Mixed Reality > Toolkit > Add to Scene and Configure.");
                failures++;
            }
            else
            {
                var serialized = new SerializedObject(toolkit);
                SerializedProperty active = serialized.FindProperty("activeProfile");
                var profile = AssetDatabase.LoadAssetAtPath<MixedRealityToolkitConfigurationProfile>(ProfilePath);
                if (profile == null && apply) profile = CreateProfile();
                if (profile != null && apply && active.objectReferenceValue != profile)
                {
                    active.objectReferenceValue = profile;
                    serialized.ApplyModifiedPropertiesWithoutUndo();
                    changed = true;
                }
                if (profile == null || active.objectReferenceValue != profile)
                {
                    Debug.LogError(Tag + "Needs attention: the scene does not use " + ProfilePath);
                    failures++;
                }
            }

            // HoloLens shows pure black as transparent, so anything else would cover the room.
            foreach (Camera camera in roots.SelectMany(root => root.GetComponentsInChildren<Camera>(true)).Where(c => c.CompareTag("MainCamera")))
            {
                if (camera.clearFlags == CameraClearFlags.SolidColor && camera.backgroundColor == Color.clear) continue;
                if (apply)
                {
                    camera.clearFlags = CameraClearFlags.SolidColor;
                    camera.backgroundColor = Color.clear;
                    EditorUtility.SetDirty(camera);
                    changed = true;
                }
                else Debug.LogWarning(Tag + "Recommended: clear the main camera to transparent black.");
            }

            if (changed)
            {
                EditorSceneManager.MarkSceneDirty(scene);
                if (!EditorSceneManager.SaveScene(scene))
                {
                    Debug.LogError(Tag + "Could not save " + ScenePath);
                    failures++;
                }
                else Debug.Log(Tag + "Fixed: scene profile and camera.");
            }
            return failures;
        }

        /// <summary>Copies MRTK's HoloLens 2 profile and hides the diagnostics overlay.</summary>
        private static MixedRealityToolkitConfigurationProfile CreateProfile()
        {
            var source = AssetDatabase.LoadAssetAtPath<MixedRealityToolkitConfigurationProfile>(AssetDatabase.GUIDToAssetPath(Hl2ProfileGuid));
            if (source == null)
            {
                Debug.LogError(Tag + "MRTK's DefaultHoloLens2ConfigurationProfile was not found.");
                return null;
            }
            Directory.CreateDirectory(ProfileFolder);
            AssetDatabase.Refresh();
            MixedRealityToolkitConfigurationProfile copy = UnityEngine.Object.Instantiate(source);
            copy.name = Path.GetFileNameWithoutExtension(ProfilePath);
            var serialized = new SerializedObject(copy);
            serialized.FindProperty("isCustomProfile").boolValue = true;
            serialized.FindProperty("enableDiagnosticsSystem").boolValue = false;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            AssetDatabase.CreateAsset(copy, ProfilePath);
            return copy;
        }

        // --------------------------------------------------------------- build

        private static bool ModuleInstalled => BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.WSA, BuildTarget.WSAPlayer);

        private static void LogModuleState()
        {
            if (!ModuleInstalled)
                Debug.LogWarning(Tag + "Universal Windows Platform Build Support is not installed for this editor. " +
                    "Settings can be prepared, but no HoloLens build is possible until it is added in Unity Hub.");
        }

        /// <summary>Writes a development Visual Studio solution. Returns null on success, otherwise the error.</summary>
        private static string Build(string folder, string server = null)
        {
            if (!ModuleInstalled) return "Install Universal Windows Platform Build Support for this editor in Unity Hub first.";
            if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.WSAPlayer)
            {
                if (Application.isBatchMode) return "Start Unity with -buildTarget WindowsStoreApps.";
                if (!EditorUserBuildSettings.SwitchActiveBuildTarget(BuildTargetGroup.WSA, BuildTarget.WSAPlayer))
                    return "Unity could not switch to the Universal Windows Platform.";
                return "Switched to the Universal Windows Platform. Wait for scripts to compile, then run Build again.";
            }
            if (Configure() > 0) return "Some required settings could not be applied. See the Console.";
            string[] scenes = EditorBuildSettings.scenes.Where(scene => scene.enabled).Select(scene => scene.path).ToArray();
            if (scenes.Length == 0) return "No scene is enabled in Build Settings.";

            // On the headset, 127.0.0.1 is the headset itself, so a build can carry the PC's address.
            if (server != null && (!Uri.TryCreate(server, UriKind.Absolute, out Uri address) || address.IsLoopback))
                return "The server address must be a network address such as http://192.168.1.20:8000.";

            Directory.CreateDirectory(folder);
            BuildReport report;
            try
            {
                if (server != null)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(ServerFile));
                    File.WriteAllText(ServerFile, server);
                    AssetDatabase.ImportAsset(ServerFile, ImportAssetOptions.ForceSynchronousImport);
                }
                report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
                {
                    scenes = scenes,
                    locationPathName = folder,
                    target = BuildTarget.WSAPlayer,
                    targetGroup = BuildTargetGroup.WSA,
                    options = BuildOptions.Development // required while the backend uses plain HTTP
                });
            }
            finally
            {
                if (server != null) AssetDatabase.DeleteAsset(ServerFile);
            }
            return report.summary.result == BuildResult.Succeeded ? null
                : "Build " + report.summary.result + " with " + report.summary.totalErrors + " error(s). See the Console.";
        }
    }
}
