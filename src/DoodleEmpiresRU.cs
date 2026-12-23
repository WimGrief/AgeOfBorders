using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using System.Text;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.TextCore.LowLevel;
using UnityEngine.Tilemaps;
using UnityEngine.UI;

namespace DoodleEmpiresRU
{
    [BepInPlugin("ru.doodleempires.localization", "Age of Borders Mod", "1.7.3")]
    public class Plugin : BaseUnityPlugin
    {
        internal const string GameDisplayTitle = "Age of Borders";
        internal const string TelegramUrl = "https://t.me/Tirichx";
        internal const string PrefLanguageKey = "ru_language";
        internal const string PrefMapNamesKey = "ru_map_names";
        internal const string PrefPolTerrainKey = "ru_political_terrain";
        internal const string PrefRefreshHzKey = "ru_refresh_hz";
        internal const string PrefAutoSaveKey = "ru_autosave";
        internal const string PrefAutoPauseKey = "ru_autopause";
        internal const string PrefTooltipKey = "ru_tooltip";
        internal const string PrefAutoEraKey = "ru_auto_era";
        internal const string PrefEraStepKey = "ru_era_step";
        internal const string PrefPresetKey = "ru_era_preset";
        internal const string PrefAutoSpeedKey = "ru_auto_speed";

        internal static ManualLogSource Log;
        internal static Dictionary<string, string> ExactMap = new Dictionary<string, string>(StringComparer.Ordinal);
        internal static Dictionary<string, string> TrimmedMap = new Dictionary<string, string>(StringComparer.Ordinal);
        internal static Dictionary<string, string> ReverseMap = new Dictionary<string, string>(StringComparer.Ordinal);
        internal static Dictionary<string, string> ReverseTrimmedMap = new Dictionary<string, string>(StringComparer.Ordinal);
        internal static Dictionary<string, string> ReverseLogicMap = new Dictionary<string, string>(StringComparer.Ordinal);

        internal static Dictionary<int, string> OriginalTexts = new Dictionary<int, string>();
        internal static Dictionary<int, SavedTextStyle> OriginalStyles = new Dictionary<int, SavedTextStyle>();
        internal static Dictionary<int, List<string>> OriginalDropdownOptions = new Dictionary<int, List<string>>();
        internal static HashSet<int> CustomButtonTextIds = new HashSet<int>();
        internal static HashSet<int> InputFieldTextIds = new HashSet<int>();
        internal static HashSet<int> NonInputFieldTextIds = new HashSet<int>();
        internal static Dictionary<int, string> LastRawSetterInput = new Dictionary<int, string>();
        internal static Dictionary<int, string> LastSetterOutput = new Dictionary<int, string>();
        internal static Dictionary<int, bool> LastSetterLang = new Dictionary<int, bool>();

        internal static bool IsRussian = true;
        internal static bool MapNamesEnabled = true;
        internal static bool PoliticalTerrainEnabled = true;
        internal static bool AutoSaveEnabled = true;
        internal static bool AutoPauseEnabled = true;
        internal static int RefreshTargetHz = 0;
        internal static bool SuppressOriginalCapture = false;

        private static readonly string[] LogicKeys = new string[]
        {
            "Political Mode",
            "Terrain Mode",
            "Origin Mode",
            "Faith Mode",
            "Group Mode",
            "Fort Mode",
            "Draw Card",
            "Select Nation"
        };

        internal static Font _markerFont;
        internal static byte[] _ttfBytes;
        internal static TMP_FontAsset _cyrillicFallback;
        private static bool _fontInitialized;
        private static string _pluginDir;

        internal struct SavedTextStyle
        {
            public bool EnableAutoSizing;
            public float FontSize;
        }

        private void Awake()
        {
            Log = Logger;
            _pluginDir = Path.GetDirectoryName(Info.Location);
            IsRussian = PlayerPrefs.GetInt(PrefLanguageKey, 1) != 0;
            MapNamesEnabled = PlayerPrefs.GetInt(PrefMapNamesKey, 1) != 0;
            PoliticalTerrainEnabled = PlayerPrefs.GetInt(PrefPolTerrainKey, 1) != 0;
            AutoSaveEnabled = PlayerPrefs.GetInt(PrefAutoSaveKey, 1) != 0;
            AutoPauseEnabled = PlayerPrefs.GetInt(PrefAutoPauseKey, 1) != 0;
            RefreshTargetHz = PlayerPrefs.GetInt(PrefRefreshHzKey, 0);
            EraManager.LoadPrefs();
            HistoryAutopilot.LoadPrefs();
            WorldUI.LoadPrefs();
            Application.runInBackground = true;
            Application.backgroundLoadingPriority = ThreadPriority.High;
            DisplayPerf.ApplyRefreshRate(null);

            LoadTranslations();
            LoadFontBytes();
            SceneManager.sceneLoaded += OnSceneLoaded;
            SceneManager.sceneUnloaded += OnSceneUnloaded;

            Harmony harmony = new Harmony("ru.doodleempires.localization");
            harmony.PatchAll(typeof(Hooks));
            PatchLogicComparisons(harmony);
            PatchFastLoading(harmony);

            EnsureCyrillicFont();
            SetGameWindowTitle();
            Log.LogInfo("Age of Borders Mod v1.7.3 initialized. Lang=" + (IsRussian ? "RU" : "EN") + ", MapNames=" + MapNamesEnabled + ", PolTerrain=" + PoliticalTerrainEnabled + ", AutoPause=" + AutoPauseEnabled + ", Tooltip=" + WorldUI.IsTooltipEnabled + ", RefreshHz=" + RefreshTargetHz + ", Entries=" + ExactMap.Count);
        }

        private void OnGUI()
        {
            WorldUI.DrawOnGUI();
        }

        private void OnApplicationFocus(bool hasFocus)
        {
            if (!hasFocus)
            {
                TryAutoPauseOnMinimize();
            }
        }

        private void OnApplicationPause(bool pauseStatus)
        {
            if (pauseStatus)
            {
                TryAutoPauseOnMinimize();
            }
        }

        internal static void TryAutoPauseOnMinimize()
        {
            if (!AutoPauseEnabled) return;
            if (!HistoryAutopilot.Enabled || HistoryAutopilot.Paused) return;
            try
            {
                TilemapManager tm = UnityEngine.Object.FindObjectOfType<TilemapManager>();
                if (tm == null || !tm.gameObject.activeInHierarchy) return;
                if (tm.loadScreen != null && tm.loadScreen.activeInHierarchy) return;
                if (tm.card == null || !tm.card.isCreated) return;
                if (tm.tileDataDict == null || tm.tileDataDict.Count == 0) return;
                if (tm.esc != null && (tm.esc.hitEscape || (tm.esc.loadMenu != null && tm.esc.loadMenu.activeInHierarchy))) return;

                HistoryAutopilot.Paused = true;
                AutopilotHUD.UpdateVisibility(tm.card);
            }
            catch
            {
            }
        }

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentProcessId();

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool SetWindowTextW(IntPtr hWnd, string lpString);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr LoadImageW(IntPtr hInst, string lpszName, uint uType, int cxDesired, int cyDesired, uint fuLoad);

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessageW(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll", EntryPoint = "SetClassLongPtrW")]
        private static extern IntPtr SetClassLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        [DllImport("user32.dll", EntryPoint = "SetClassLongW")]
        private static extern IntPtr SetClassLong32(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        private static void SetWindowClassIcon(IntPtr hWnd, int index, IntPtr hIcon)
        {
            if (hIcon == IntPtr.Zero) return;
            if (IntPtr.Size == 8) SetClassLongPtr64(hWnd, index, hIcon);
            else SetClassLong32(hWnd, index, hIcon);
        }

        private const uint IMAGE_ICON = 1;
        private const uint LR_LOADFROMFILE = 0x0010;
        private const uint WM_SETICON = 0x0080;
        private const int GCLP_HICON = -14;
        private const int GCLP_HICONSM = -34;
        private static IntPtr _hIconSmall = IntPtr.Zero;
        private static IntPtr _hIconBig = IntPtr.Zero;
        private static bool _iconsLoaded;

        private static void EnsureCustomIcons()
        {
            if (_iconsLoaded) return;
            _iconsLoaded = true;
            try
            {
                if (string.IsNullOrEmpty(_pluginDir)) return;
                string icoPath = Path.Combine(_pluginDir, "app_icon.ico");
                if (!File.Exists(icoPath)) return;
                _hIconSmall = LoadImageW(IntPtr.Zero, icoPath, IMAGE_ICON, 16, 16, LR_LOADFROMFILE);
                _hIconBig = LoadImageW(IntPtr.Zero, icoPath, IMAGE_ICON, 64, 64, LR_LOADFROMFILE);
                if (_hIconBig == IntPtr.Zero)
                    _hIconBig = LoadImageW(IntPtr.Zero, icoPath, IMAGE_ICON, 48, 48, LR_LOADFROMFILE);
            }
            catch { }
        }

        internal static void SetGameWindowTitle()
        {
            try
            {
                EnsureCustomIcons();
                uint myPid = GetCurrentProcessId();
                EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
                {
                    uint pid;
                    GetWindowThreadProcessId(hWnd, out pid);
                    if (pid == myPid)
                    {
                        StringBuilder cls = new StringBuilder(64);
                        GetClassNameW(hWnd, cls, cls.Capacity);
                        bool isUnityWnd = string.Equals(cls.ToString(), "UnityWndClass", StringComparison.OrdinalIgnoreCase);

                        StringBuilder sb = new StringBuilder(128);
                        int len = GetWindowTextW(hWnd, sb, sb.Capacity);
                        string cur = len > 0 ? sb.ToString() : string.Empty;
                        bool isOldTitle = cur.IndexOf("Doodle Empires", StringComparison.OrdinalIgnoreCase) >= 0;
                        bool isNewTitle = string.Equals(cur, GameDisplayTitle, StringComparison.OrdinalIgnoreCase);
                        if (isOldTitle || (isUnityWnd && len > 0 && !isNewTitle))
                        {
                            SetWindowTextW(hWnd, GameDisplayTitle);
                        }
                        if (isOldTitle || isNewTitle || isUnityWnd)
                        {
                            if (_hIconSmall != IntPtr.Zero)
                            {
                                SendMessageW(hWnd, WM_SETICON, IntPtr.Zero, _hIconSmall);
                                SetWindowClassIcon(hWnd, GCLP_HICONSM, _hIconSmall);
                            }
                            if (_hIconBig != IntPtr.Zero)
                            {
                                SendMessageW(hWnd, WM_SETICON, new IntPtr(1), _hIconBig);
                                SetWindowClassIcon(hWnd, GCLP_HICON, _hIconBig);
                            }
                        }
                    }
                    return true;
                }, IntPtr.Zero);
            }
            catch { }
        }

        internal static string Rebrand(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            if (text.IndexOf("Doodle Empires", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                text = text.Replace("Doodle Empires", GameDisplayTitle);
                text = text.Replace("DOODLE EMPIRES", "AGE OF BORDERS");
                text = text.Replace("doodle empires", GameDisplayTitle);
            }
            return text;
        }

        private void LoadFontBytes()
        {
            string ttfPath = Path.Combine(_pluginDir, "PlaypenSans-ExtraBold.ttf");
            if (File.Exists(ttfPath)) _ttfBytes = File.ReadAllBytes(ttfPath);
            else Log.LogError("Font file not found: " + ttfPath);
        }

        private void LoadTranslations()
        {
            string path = Path.Combine(_pluginDir, "translations.tsv");
            if (!File.Exists(path))
            {
                Log.LogError("translations.tsv not found at: " + path);
                return;
            }

            string[] lines = File.ReadAllLines(path, Encoding.UTF8);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (string.IsNullOrEmpty(line)) continue;
                int tab = line.IndexOf('\t');
                if (tab <= 0) continue;

                string key = Unescape(line.Substring(0, tab));
                string val = Unescape(line.Substring(tab + 1));
                ExactMap[key] = val;

                if (!string.IsNullOrEmpty(val) && val != key)
                {
                    if (!ReverseMap.ContainsKey(val)) ReverseMap[val] = key;
                    string trimmedVal = val.Trim();
                    if (trimmedVal.Length > 0 && !ReverseTrimmedMap.ContainsKey(trimmedVal))
                    {
                        ReverseTrimmedMap[trimmedVal] = key;
                    }
                }

                string trimmedKey = key.Trim();
                if (trimmedKey.Length > 0 && !TrimmedMap.ContainsKey(trimmedKey))
                {
                    TrimmedMap[trimmedKey] = val;
                }
            }

            for (int i = 0; i < LogicKeys.Length; i++)
            {
                string en = LogicKeys[i];
                string ru;
                if (ExactMap.TryGetValue(en, out ru) && !string.IsNullOrEmpty(ru))
                {
                    ReverseLogicMap[ru] = en;
                }
            }
        }

        private static string Unescape(string s)
        {
            if (s.IndexOf('\\') < 0) return s;
            StringBuilder sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\\' && i + 1 < s.Length)
                {
                    char next = s[i + 1];
                    if (next == 'n') { sb.Append('\n'); i++; continue; }
                    if (next == 't') { sb.Append('\t'); i++; continue; }
                    if (next == '\\') { sb.Append('\\'); i++; continue; }
                }
                sb.Append(c);
            }
            return sb.ToString();
        }

        private void PatchLogicComparisons(Harmony harmony)
        {
            MethodInfo transpiler = typeof(Hooks).GetMethod("LogicGetTextTranspiler", BindingFlags.Static | BindingFlags.Public);
            HarmonyMethod hm = new HarmonyMethod(transpiler);

            List<MethodBase> targets = new List<MethodBase>();
            AddMethod(targets, typeof(drawCard), "Update");

            AddMethod(targets, typeof(mapMaker), "flatlandsButton");
            AddMethod(targets, typeof(mapMaker), "hillsButton");
            AddMethod(targets, typeof(mapMaker), "mountainsButton");
            AddMethod(targets, typeof(mapMaker), "jungleButton");
            AddMethod(targets, typeof(mapMaker), "desertButton");
            AddMethod(targets, typeof(mapMaker), "forestButton");
            AddMethod(targets, typeof(mapMaker), "tundraButton");
            AddMethod(targets, typeof(mapMaker), "Undo");
            AddMethod(targets, typeof(mapMaker), "Redo");
            AddNestedMoveNext(targets, typeof(mapMaker), "<politicalMode>");
            AddNestedMoveNext(targets, typeof(mapMaker), "<terrainMode>");

            AddMethod(targets, typeof(mouseBrush), "uniteNations");
            AddNestedMoveNext(targets, typeof(mouseBrush), "<SplitNation>");
            AddNestedMoveNext(targets, typeof(mouseBrush), "<colorBrush>");
            AddNestedMoveNext(targets, typeof(mouseBrush), "<infiniBrush>");
            AddNestedMoveNext(targets, typeof(mouseBrush), "<inspectNation>");

            AddMethod(targets, typeof(TilemapManager), "RandomNationButton");

            for (int i = 0; i < targets.Count; i++)
            {
                try { harmony.Patch(targets[i], null, null, hm); }
                catch (Exception ex)
                {
                    Log.LogWarning("Failed to patch " + targets[i].DeclaringType.Name + "::" + targets[i].Name + ": " + ex.Message);
                }
            }
        }

        private void PatchFastLoading(Harmony harmony)
        {
            MethodInfo transpiler = typeof(Hooks).GetMethod("FastLoadBatchTranspiler", BindingFlags.Static | BindingFlags.Public);
            if (transpiler == null) return;
            HarmonyMethod hm = new HarmonyMethod(transpiler);

            List<MethodBase> targets = new List<MethodBase>();
            Type tm = typeof(TilemapManager);
            AddNestedMoveNext(targets, tm, "<setTerrain>");
            AddNestedMoveNext(targets, tm, "<terrainMode>");
            AddNestedMoveNext(targets, tm, "<fortMode>");
            AddNestedMoveNext(targets, tm, "<setBorders>");
            AddNestedMoveNext(targets, tm, "<SetNationTileCounts>");
            AddNestedMoveNext(targets, tm, "<setBorderColor>");
            AddNestedMoveNext(targets, tm, "<drawBorderColor>");
            AddNestedMoveNext(targets, tm, "<drawNationBorders>");
            AddNestedMoveNext(targets, tm, "<drawFaithBorders>");
            AddNestedMoveNext(targets, tm, "<drawOriginBorders>");
            AddNestedMoveNext(targets, tm, "<drawGroupBorders>");

            for (int i = 0; i < targets.Count; i++)
            {
                try { harmony.Patch(targets[i], null, null, hm); }
                catch (Exception ex)
                {
                    Log.LogWarning("Failed to fast-load patch " + targets[i].DeclaringType.Name + "::" + targets[i].Name + ": " + ex.Message);
                }
            }
        }

        private static void AddMethod(List<MethodBase> list, Type type, string name)
        {
            MethodInfo m = type.GetMethod(name, BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (m != null) list.Add(m);
            else Log.LogWarning("Method not found: " + type.Name + "::" + name);
        }

        private static void AddNestedMoveNext(List<MethodBase> list, Type outer, string prefix)
        {
            Type[] nested = outer.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic);
            for (int i = 0; i < nested.Length; i++)
            {
                if (nested[i].Name.StartsWith(prefix, StringComparison.Ordinal))
                {
                    MethodInfo m = nested[i].GetMethod("MoveNext", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    if (m != null) list.Add(m);
                }
            }
        }

        private static string BuildPrewarmCharset()
        {
            StringBuilder sb = new StringBuilder();
            for (char c = '\u0410'; c <= '\u044F'; c++) sb.Append(c);
            sb.Append('\u0401');
            sb.Append('\u0451');
            sb.Append("«»—–…№×•°₽$€£→");
            for (char c = ' '; c <= '~'; c++) sb.Append(c);
            return sb.ToString();
        }

        internal static void EnsureCyrillicFont()
        {
            try
            {
                if (!_fontInitialized)
                {
                    if (_ttfBytes == null || _ttfBytes.Length == 0) return;

                    _markerFont = new Font("PlaypenSans-ExtraBold");
                    _markerFont.hideFlags = HideFlags.HideAndDontSave;
                    UnityEngine.Object.DontDestroyOnLoad(_markerFont);

                    _cyrillicFallback = TMP_FontAsset.CreateFontAsset(
                        _markerFont,
                        48,
                        5,
                        GlyphRenderMode.SDFAA,
                        1024,
                        1024,
                        AtlasPopulationMode.Dynamic,
                        true
                    );

                    if (_cyrillicFallback != null)
                    {
                        _cyrillicFallback.name = "DoodleRU_PlaypenExtraBold_SDF";
                        _cyrillicFallback.hideFlags = HideFlags.HideAndDontSave;
                        UnityEngine.Object.DontDestroyOnLoad(_cyrillicFallback);

                        if (_cyrillicFallback.material != null)
                        {
                            _cyrillicFallback.material.hideFlags = HideFlags.HideAndDontSave;
                            UnityEngine.Object.DontDestroyOnLoad(_cyrillicFallback.material);
                        }
                        if (_cyrillicFallback.atlasTextures != null)
                        {
                            for (int i = 0; i < _cyrillicFallback.atlasTextures.Length; i++)
                            {
                                Texture2D tex = _cyrillicFallback.atlasTextures[i];
                                if (tex != null)
                                {
                                    tex.hideFlags = HideFlags.HideAndDontSave;
                                    UnityEngine.Object.DontDestroyOnLoad(tex);
                                }
                            }
                        }

                        string missingChars;
                        _cyrillicFallback.TryAddCharacters(BuildPrewarmCharset(), out missingChars, false);
                        _fontInitialized = true;
                    }
                }

                if (_cyrillicFallback == null) return;

                List<TMP_FontAsset> globalFallbacks = TMP_Settings.fallbackFontAssets;
                if (globalFallbacks != null)
                {
                    globalFallbacks.Remove(_cyrillicFallback);
                    globalFallbacks.Insert(0, _cyrillicFallback);
                }

                TMP_FontAsset[] loadedFonts = Resources.FindObjectsOfTypeAll<TMP_FontAsset>();
                for (int i = 0; i < loadedFonts.Length; i++)
                {
                    TMP_FontAsset fa = loadedFonts[i];
                    if (fa == null || fa == _cyrillicFallback || fa.name.StartsWith("DoodleRU_")) continue;

                    StripPartialCyrillicFromAsset(fa);

                    if (fa.fallbackFontAssetTable == null)
                        fa.fallbackFontAssetTable = new List<TMP_FontAsset>();
                    fa.fallbackFontAssetTable.Remove(_cyrillicFallback);
                    fa.fallbackFontAssetTable.Insert(0, _cyrillicFallback);
                }
            }
            catch (Exception ex)
            {
                Log.LogError("EnsureCyrillicFont failed: " + ex);
            }
        }

        private static void StripPartialCyrillicFromAsset(TMP_FontAsset fa)
        {
            if (fa == null || fa == _cyrillicFallback) return;
            if (fa.characterLookupTable == null || fa.characterTable == null) return;

            for (int i = fa.characterTable.Count - 1; i >= 0; i--)
            {
                TMP_Character ch = fa.characterTable[i];
                if (ch != null && ch.unicode >= 0x0400 && ch.unicode <= 0x04FF)
                {
                    fa.characterLookupTable.Remove(ch.unicode);
                    fa.characterTable.RemoveAt(i);
                }
            }
        }

        private static void OnSceneUnloaded(Scene scene)
        {
            OriginalTexts.Clear();
            OriginalStyles.Clear();
            OriginalDropdownOptions.Clear();
            CustomButtonTextIds.Clear();
            InputFieldTextIds.Clear();
            NonInputFieldTextIds.Clear();
            LastRawSetterInput.Clear();
            LastSetterOutput.Clear();
            LastSetterLang.Clear();
        }

        private static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            // Do NOT clear OriginalTexts here because Awake/OnEnable hooks already ran and captured originals before sceneLoaded!
            SettingsUI.ResetForScene();
            SetupWeightsUI.ResetForScene();
            AutopilotHUD.ResetForScene();
            HistoryAutopilot.ResetForScene();
            EraManager.ResetForScene();
            MapLabels.ResetForScene();
            PoliticalTerrain.ResetForScene();
            CameraSmoother.ResetForScene();
            CleanScreenMode.ResetForScene();
            WorldChronicle.ResetForScene();
            WorldUI.ResetForScene();
            AutoSaveManager.ResetForScene();
            FastLookupCache.ResetForScene();
            Application.runInBackground = true;
            Application.backgroundLoadingPriority = ThreadPriority.High;
            DisplayPerf.ApplyRefreshRate(null);

            EnsureCyrillicFont();
            SetGameWindowTitle();
            TranslateSceneObjects(scene);
        }

        internal static void TranslateSceneObjects(Scene scene)
        {
            LastRawSetterInput.Clear();
            LastSetterOutput.Clear();
            LastSetterLang.Clear();
            TMP_Text[] tmpTexts = Resources.FindObjectsOfTypeAll<TMP_Text>();
            for (int i = 0; i < tmpTexts.Length; i++)
            {
                TMP_Text t = tmpTexts[i];
                if (t == null || t.gameObject == null) continue;
                if (t.gameObject.scene != scene) continue;
                if (MapLabels.IsLabelObject(t.gameObject)) continue;
                ProcessTmpText(t);
            }

            TMP_Dropdown[] dropdowns = Resources.FindObjectsOfTypeAll<TMP_Dropdown>();
            for (int i = 0; i < dropdowns.Length; i++)
            {
                TMP_Dropdown dd = dropdowns[i];
                if (dd == null || dd.gameObject == null || dd.gameObject.scene != scene) continue;
                ApplyDropdownLanguage(dd);
            }

            Text[] uiTexts = Resources.FindObjectsOfTypeAll<Text>();
            for (int i = 0; i < uiTexts.Length; i++)
            {
                Text ut = uiTexts[i];
                if (ut == null || ut.gameObject == null || ut.gameObject.scene != scene) continue;
                int id = ut.GetInstanceID();
                string orig;
                if (!OriginalTexts.TryGetValue(id, out orig))
                {
                    orig = ut.text;
                    OriginalTexts[id] = orig;
                }
                if (!string.IsNullOrEmpty(orig))
                {
                    orig = Untranslate(orig);
                    OriginalTexts[id] = orig;
                    string target = IsRussian ? Translate(orig) : Rebrand(orig);
                    if (ut.text != target)
                    {
                        SuppressOriginalCapture = true;
                        try { ut.text = target; }
                        finally { SuppressOriginalCapture = false; }
                    }
                }
            }

            SettingsUI.RefreshTexts();
            SetupWeightsUI.RefreshTexts();
            AutopilotHUD.RefreshTexts();
        }

        internal static void ApplyDropdownLanguage(TMP_Dropdown dd)
        {
            if (dd == null || dd.options == null || dd.options.Count == 0) return;
            int id = dd.GetInstanceID();
            List<string> origOpts;
            if (!OriginalDropdownOptions.TryGetValue(id, out origOpts) || origOpts.Count != dd.options.Count)
            {
                origOpts = new List<string>(dd.options.Count);
                for (int i = 0; i < dd.options.Count; i++)
                {
                    origOpts.Add(dd.options[i].text);
                }
                OriginalDropdownOptions[id] = origOpts;
            }

            for (int i = 0; i < dd.options.Count; i++)
            {
                string orig = Untranslate(origOpts[i]);
                origOpts[i] = orig;
                dd.options[i].text = IsRussian ? Translate(orig) : Rebrand(orig);
            }
            dd.RefreshShownValue();
        }

        internal static void ToggleLanguage()
        {
            IsRussian = !IsRussian;
            PlayerPrefs.SetInt(PrefLanguageKey, IsRussian ? 1 : 0);
            PlayerPrefs.Save();

            Scene active = SceneManager.GetActiveScene();
            TranslateSceneObjects(active);
        }

        internal static void ToggleMapNames()
        {
            MapNamesEnabled = !MapNamesEnabled;
            PlayerPrefs.SetInt(PrefMapNamesKey, MapNamesEnabled ? 1 : 0);
            PlayerPrefs.Save();

            SettingsUI.RefreshTexts();
            MapLabels.MarkDirty(true);
        }

        internal static void TogglePoliticalTerrain()
        {
            PoliticalTerrainEnabled = !PoliticalTerrainEnabled;
            PlayerPrefs.SetInt(PrefPolTerrainKey, PoliticalTerrainEnabled ? 1 : 0);
            PlayerPrefs.Save();

            SettingsUI.RefreshTexts();
            PoliticalTerrain.MarkRefresh();
        }

        internal static void ToggleAutoSave()
        {
            AutoSaveEnabled = !AutoSaveEnabled;
            PlayerPrefs.SetInt(PrefAutoSaveKey, AutoSaveEnabled ? 1 : 0);
            PlayerPrefs.Save();

            SettingsUI.RefreshTexts();
        }

        internal static void ToggleAutoPause()
        {
            AutoPauseEnabled = !AutoPauseEnabled;
            PlayerPrefs.SetInt(PrefAutoPauseKey, AutoPauseEnabled ? 1 : 0);
            PlayerPrefs.Save();

            SettingsUI.RefreshTexts();
        }

        internal static void ProcessTmpText(TMP_Text t)
        {
            if (t == null) return;
            if (MapLabels.IsLabelObject(t.gameObject)) return;

            if (_cyrillicFallback != null && t.font != null && t.font != _cyrillicFallback && !t.font.name.StartsWith("DoodleRU_"))
            {
                if (t.font.fallbackFontAssetTable == null)
                    t.font.fallbackFontAssetTable = new List<TMP_FontAsset>();
                if (!t.font.fallbackFontAssetTable.Contains(_cyrillicFallback))
                {
                    StripPartialCyrillicFromAsset(t.font);
                    t.font.fallbackFontAssetTable.Insert(0, _cyrillicFallback);
                }
            }

            if (IsInputFieldText(t)) return;
            int id = t.GetInstanceID();
            if (CustomButtonTextIds.Contains(id)) return;

            string orig;
            if (!OriginalTexts.TryGetValue(id, out orig))
            {
                orig = Untranslate(t.text);
                OriginalTexts[id] = orig;
                OriginalStyles[id] = new SavedTextStyle
                {
                    EnableAutoSizing = t.enableAutoSizing,
                    FontSize = t.fontSize
                };
            }
            else
            {
                orig = Untranslate(orig);
                OriginalTexts[id] = orig;
            }

            if (!string.IsNullOrEmpty(orig))
            {
                string target = IsRussian ? Translate(orig) : Rebrand(orig);
                if (IsRussian && target != orig)
                {
                    ApplyAutoSizeIfNeeded(t, orig, target);
                }
                else if (!IsRussian)
                {
                    RestoreOriginalStyle(t, id);
                }

                if (t.text != target)
                {
                    SuppressOriginalCapture = true;
                    try { t.text = target; }
                    finally { SuppressOriginalCapture = false; }
                }
            }
        }

        internal static void RestoreOriginalStyle(TMP_Text t, int id)
        {
            SavedTextStyle st;
            if (OriginalStyles.TryGetValue(id, out st))
            {
                if (t.enableAutoSizing != st.EnableAutoSizing) t.enableAutoSizing = st.EnableAutoSizing;
                if (Math.Abs(t.fontSize - st.FontSize) > 0.01f) t.fontSize = st.FontSize;
            }
        }

        internal static void ApplyAutoSizeIfNeeded(TMP_Text t, string original, string translated)
        {
            if (t == null || string.IsNullOrEmpty(original) || string.IsNullOrEmpty(translated)) return;
            if (t.enableAutoSizing || t.fontSize <= 10f) return;

            if (!t.enableWordWrapping && translated.Length > original.Length + 2)
            {
                t.enableAutoSizing = true;
                t.fontSizeMax = t.fontSize;
                t.fontSizeMin = Math.Max(8f, t.fontSize * 0.55f);
            }
            else if (t.enableWordWrapping && translated.Length < 60 && MaxWordLength(translated) >= 10 && MaxWordLength(translated) > MaxWordLength(original) + 1)
            {
                t.enableAutoSizing = true;
                t.fontSizeMax = t.fontSize;
                t.fontSizeMin = Math.Max(10f, t.fontSize * 0.62f);
            }
        }

        private static int MaxWordLength(string s)
        {
            int max = 0, cur = 0;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (char.IsWhiteSpace(c) || c == '\n' || c == '\r' || c == '-')
                {
                    if (cur > max) max = cur;
                    cur = 0;
                }
                else cur++;
            }
            return cur > max ? cur : max;
        }

        internal static bool IsInputFieldText(TMP_Text t)
        {
            if (t == null) return false;
            int id = t.GetInstanceID();
            if (NonInputFieldTextIds.Contains(id)) return false;
            if (InputFieldTextIds.Contains(id)) return true;

            TMP_InputField inp = t.GetComponentInParent<TMP_InputField>();
            bool isInp = inp != null && inp.textComponent == t;
            if (isInp) InputFieldTextIds.Add(id);
            else NonInputFieldTextIds.Add(id);
            return isInp;
        }

        internal static string Translate(string input)
        {
            if (string.IsNullOrEmpty(input)) return input;

            string exact;
            if (ExactMap.TryGetValue(input, out exact)) return Rebrand(exact);

            if (input.StartsWith("Turn: ", StringComparison.Ordinal))
                return "Ход: " + input.Substring(6);

            if (input.StartsWith("Leader: ", StringComparison.Ordinal))
                return "Правитель: " + TranslateToken(input.Substring(8));

            if (input.StartsWith("Origin: ", StringComparison.Ordinal))
                return "Происхождение: " + TranslateToken(input.Substring(8));

            if (input.StartsWith("Faith: ", StringComparison.Ordinal))
                return "Религия: " + TranslateToken(input.Substring(7));

            if (input.StartsWith("Group: ", StringComparison.Ordinal))
                return "Группа: " + TranslateToken(input.Substring(7));

            if (input.StartsWith("Members: ", StringComparison.Ordinal))
                return "Участники: " + input.Substring(9);

            if (input.StartsWith("Area: ", StringComparison.Ordinal))
                return "Площадь: " + input.Substring(6);

            if (input.StartsWith("Land Area: ", StringComparison.Ordinal))
                return "Площадь суши: " + input.Substring(11);

            if (input.StartsWith("Age: ", StringComparison.Ordinal))
                return "Возраст: " + input.Substring(5);

            if (input.StartsWith("Nations: ", StringComparison.Ordinal))
                return "Страны: " + input.Substring(9);

            if (input.StartsWith("Traits: ", StringComparison.Ordinal))
                return "Черты: " + TranslateTraitsList(input.Substring(8));

            if (input.EndsWith(" turns", StringComparison.Ordinal))
            {
                int colon = input.IndexOf(": ", StringComparison.Ordinal);
                if (colon > 0)
                {
                    string agePart = input.Substring(0, colon);
                    string numPart = input.Substring(colon + 2, input.Length - (colon + 2) - 6).Trim();
                    string ruAge = TranslateToken(agePart);
                    return ruAge + ": " + numPart + " " + PluralTurns(numPart);
                }
            }

            if (input.EndsWith(" Hz", StringComparison.Ordinal))
            {
                return input.Substring(0, input.Length - 3) + " Гц";
            }

            string trimmed = input.Trim();
            if (trimmed.Length > 0 && TrimmedMap.TryGetValue(trimmed, out exact))
            {
                return exact;
            }

            return input;
        }

        private static string TranslateToken(string token)
        {
            if (string.IsNullOrEmpty(token)) return token;
            string res;
            if (ExactMap.TryGetValue(token, out res)) return res;
            return token;
        }

        internal static string Untranslate(string input)
        {
            if (string.IsNullOrEmpty(input)) return input;

            string orig;
            if (ReverseMap.TryGetValue(input, out orig)) return Rebrand(orig);

            if (input.StartsWith("Ход: ", StringComparison.Ordinal))
                return "Turn: " + input.Substring(5);

            if (input.StartsWith("Правитель: ", StringComparison.Ordinal))
                return "Leader: " + UntranslateToken(input.Substring(11));

            if (input.StartsWith("Происхождение: ", StringComparison.Ordinal))
                return "Origin: " + UntranslateToken(input.Substring(15));

            if (input.StartsWith("Религия: ", StringComparison.Ordinal))
                return "Faith: " + UntranslateToken(input.Substring(9));

            if (input.StartsWith("Группа: ", StringComparison.Ordinal))
                return "Group: " + UntranslateToken(input.Substring(8));

            if (input.StartsWith("Участники: ", StringComparison.Ordinal))
                return "Members: " + input.Substring(11);

            if (input.StartsWith("Площадь: ", StringComparison.Ordinal))
                return "Area: " + input.Substring(9);

            if (input.StartsWith("Площадь суши: ", StringComparison.Ordinal))
                return "Land Area: " + input.Substring(14);

            if (input.StartsWith("Возраст: ", StringComparison.Ordinal))
                return "Age: " + input.Substring(9);

            if (input.StartsWith("Страны: ", StringComparison.Ordinal))
                return "Nations: " + input.Substring(8);

            if (input.StartsWith("Черты: ", StringComparison.Ordinal))
                return "Traits: " + UntranslateTraitsList(input.Substring(7));

            if (input.EndsWith(" ход", StringComparison.Ordinal) || input.EndsWith(" хода", StringComparison.Ordinal) || input.EndsWith(" ходов", StringComparison.Ordinal))
            {
                int colon = input.IndexOf(": ", StringComparison.Ordinal);
                if (colon > 0)
                {
                    string ageRu = input.Substring(0, colon);
                    string rest = input.Substring(colon + 2);
                    int sp = rest.IndexOf(' ');
                    if (sp > 0)
                    {
                        string numPart = rest.Substring(0, sp);
                        string enAge = UntranslateToken(ageRu);
                        return enAge + ": " + numPart + " turns";
                    }
                }
            }

            if (input.EndsWith(" Гц", StringComparison.Ordinal))
            {
                return input.Substring(0, input.Length - 3) + " Hz";
            }

            string trimmed = input.Trim();
            if (trimmed.Length > 0 && ReverseTrimmedMap.TryGetValue(trimmed, out orig))
            {
                return Rebrand(orig);
            }

            return input;
        }

        private static string UntranslateToken(string token)
        {
            if (string.IsNullOrEmpty(token)) return token;
            string res;
            if (ReverseMap.TryGetValue(token, out res)) return res;
            return token;
        }

        private static string UntranslateTraitsList(string listStr)
        {
            string[] parts = listStr.Split(new string[] { ", " }, StringSplitOptions.None);
            for (int i = 0; i < parts.Length; i++)
            {
                parts[i] = UntranslateToken(parts[i]);
            }
            return string.Join(", ", parts);
        }

        private static string TranslateTraitsList(string listStr)
        {
            string[] parts = listStr.Split(new string[] { ", " }, StringSplitOptions.None);
            for (int i = 0; i < parts.Length; i++)
            {
                parts[i] = TranslateToken(parts[i]);
            }
            return string.Join(", ", parts);
        }

        internal static string PluralTurns(string numStr)
        {
            int n;
            float f;
            if (int.TryParse(numStr, out n)) return PluralTurnsInt(n);
            if (float.TryParse(numStr, out f)) return PluralTurnsInt((int)Math.Round(f));
            return "ходов";
        }

        internal static string PluralTurnsInt(int n)
        {
            int m100 = Math.Abs(n) % 100;
            int m10 = m100 % 10;
            if (m100 >= 11 && m100 <= 19) return "ходов";
            if (m10 == 1) return "ход";
            if (m10 >= 2 && m10 <= 4) return "хода";
            return "ходов";
        }

        public static string GetLogicText(TMP_Text t)
        {
            if (t == null) return null;
            string cur = t.text;
            string orig;
            if (cur != null && ReverseLogicMap.TryGetValue(cur, out orig))
            {
                return orig;
            }
            return cur;
        }
    }

    internal enum EraPresetId
    {
        Standard = 0,
        Early = 1,
        Middle = 2,
        Late = 3
    }

    internal struct CardWeightPreset
    {
        public float le, me, se, s, ss, u, nn, nt, nl, bc, found, adopt, diverge, conflict, division, unity, d, st;
    }

    internal static class EraManager
    {
        internal static bool AutoEraEnabled = false;
        internal static int EraStepTurns = 60;
        internal static EraPresetId ActivePreset = EraPresetId.Standard;
        private static int _lastCheckedTurn = -1;

        private static readonly CardWeightPreset StandardPreset = new CardWeightPreset
        {
            le = 8, me = 10, se = 12, s = 3, ss = 5, u = 3, nn = 2, nt = 2, nl = 1,
            bc = 1, found = 2, adopt = 3, diverge = 1, conflict = 1, division = 1, unity = 1, d = 1, st = 1
        };

        // Early: dense mosaic of many tribes & small kingdoms spreading organically without instant giant empires
        private static readonly CardWeightPreset EarlyPreset = new CardWeightPreset
        {
            le = 1, me = 5, se = 14, s = 0, ss = 1, u = 0, nn = 13, nt = 8, nl = 3,
            bc = 2, found = 5, adopt = 3, diverge = 3, conflict = 0, division = 0, unity = 0, d = 0, st = 6
        };

        // Middle: maturing kingdoms filling continents, border wars, fortresses, religious spread
        private static readonly CardWeightPreset MiddlePreset = new CardWeightPreset
        {
            le = 14, me = 14, se = 8, s = 2, ss = 3, u = 2, nn = 3, nt = 1, nl = 4,
            bc = 5, found = 2, adopt = 5, diverge = 2, conflict = 4, division = 1, unity = 1, d = 1, st = 3
        };

        // Late: great powers expanding boldly, major wars with forts & dynasties, minimal chaos wipes
        private static readonly CardWeightPreset LatePreset = new CardWeightPreset
        {
            le = 18, me = 14, se = 6, s = 2, ss = 2, u = 3, nn = 1, nt = 0, nl = 5,
            bc = 7, found = 0, adopt = 3, diverge = 1, conflict = 5, division = 1, unity = 2, d = 1, st = 0
        };

        internal static void LoadPrefs()
        {
            AutoEraEnabled = PlayerPrefs.GetInt(Plugin.PrefAutoEraKey, 1) != 0;
            EraStepTurns = PlayerPrefs.GetInt(Plugin.PrefEraStepKey, 60);
            if (EraStepTurns != 40 && EraStepTurns != 60 && EraStepTurns != 80) EraStepTurns = 60;
            int p = PlayerPrefs.GetInt(Plugin.PrefPresetKey, 0);
            ActivePreset = (p >= 0 && p <= 3) ? (EraPresetId)p : EraPresetId.Standard;
        }

        internal static void ResetForScene()
        {
            _lastCheckedTurn = -1;
        }

        internal static CardWeightPreset GetPreset(EraPresetId id)
        {
            switch (id)
            {
                case EraPresetId.Early: return EarlyPreset;
                case EraPresetId.Middle: return MiddlePreset;
                case EraPresetId.Late: return LatePreset;
                default: return StandardPreset;
            }
        }

        internal static void ApplyPresetToSliders(cardWeights cw, EraPresetId id, bool savePref)
        {
            if (cw == null) return;
            ActivePreset = id;
            if (savePref)
            {
                PlayerPrefs.SetInt(Plugin.PrefPresetKey, (int)id);
                PlayerPrefs.Save();
            }

            CardWeightPreset p = GetPreset(id);
            SetSlider(cw.leSlider, p.le);
            SetSlider(cw.meSlider, p.me);
            SetSlider(cw.seSlider, p.se);
            SetSlider(cw.sSlider, p.s);
            SetSlider(cw.ssSlider, p.ss);
            SetSlider(cw.uSlider, p.u);
            SetSlider(cw.nnSlider, p.nn);
            SetSlider(cw.ntSlider, p.nt);
            SetSlider(cw.nlSlider, p.nl);
            SetSlider(cw.bcSlider, p.bc);
            SetSlider(cw.foundSlider, p.found);
            SetSlider(cw.adoptSlider, p.adopt);
            SetSlider(cw.divergeSlider, p.diverge);
            SetSlider(cw.conflictSlider, p.conflict);
            SetSlider(cw.divisionSlider, p.division);
            SetSlider(cw.unitySlider, p.unity);
            SetSlider(cw.dSlider, p.d);
            SetSlider(cw.stSlider, p.st);

            SetupWeightsUI.RefreshTexts();
            AutopilotHUD.RefreshTexts();
        }

        private static void SetSlider(Slider s, float val)
        {
            if (s == null) return;
            float clamped = Mathf.Clamp(val, s.minValue, s.maxValue);
            s.value = clamped;
            if (s.onValueChanged != null) s.onValueChanged.Invoke(clamped);
        }

        internal static void ApplyPresetLive(drawCard dc, cardWeights cw, EraPresetId id)
        {
            ApplyPresetToSliders(cw, id, true);
            if (dc == null || dc.allCards == null) return;

            CardWeightPreset p = GetPreset(id);
            float mult = (dc.inAge && dc.ageIntensity > 0f) ? dc.ageIntensity : 1f;
            bool inConflict = dc.inAge && dc.ageName == "Age of Conflict";
            bool inDivision = dc.inAge && dc.ageName == "Age of Division";
            bool inUnity = dc.inAge && dc.ageName == "Age of Unity";

            for (int i = 0; i < dc.allCards.Count; i++)
            {
                Card c = dc.allCards[i];
                if (c == null) continue;
                switch (c.cardName)
                {
                    case "Large Expand": c.weight = p.le * (inConflict ? mult : 1f); break;
                    case "Medium Expand": c.weight = p.me * (inConflict ? mult : 1f); break;
                    case "Small Expand": c.weight = p.se * (inConflict ? mult : 1f); break;
                    case "Split": c.weight = p.s * (inDivision ? mult : 1f); break;
                    case "Small Split": c.weight = p.ss * (inDivision ? mult : 1f); break;
                    case "Union": c.weight = p.u * (inUnity ? mult : 1f); break;
                    case "New Nation": c.weight = p.nn; break;
                    case "New Tribe": c.weight = p.nt; break;
                    case "New Leader": c.weight = p.nl; break;
                    case "Build Castle": c.weight = p.bc; break;
                    case "Found Religion": c.weight = p.found; break;
                    case "Adopt Religion": c.weight = p.adopt; break;
                    case "Diverge Origin": c.weight = p.diverge; break;
                    case "Age of Conflict": c.weight = dc.inAge ? 0f : p.conflict; break;
                    case "Age of Division": c.weight = dc.inAge ? 0f : p.division; break;
                    case "Age of Unity": c.weight = dc.inAge ? 0f : p.unity; break;
                    case "Disaster": c.weight = p.d; break;
                    case "Settle Tribe": c.weight = p.st; break;
                }
            }
            Plugin.Log.LogInfo("EraManager switched live deck to preset: " + id + " at turn " + dc.turnCount);
            WorldChronicle.AddEraEvent(dc.turnCount, id);
        }

        internal static void Tick(drawCard dc)
        {
            if (dc == null) return;
            AutopilotHUD.UpdateVisibility(dc);
            if (dc.turnCount == _lastCheckedTurn) return;
            _lastCheckedTurn = dc.turnCount;

            if (AutoEraEnabled)
            {
                EraPresetId target = dc.turnCount < EraStepTurns
                    ? EraPresetId.Early
                    : (dc.turnCount < EraStepTurns * 2 ? EraPresetId.Middle : EraPresetId.Late);

                if (target != ActivePreset)
                {
                    ApplyPresetLive(dc, dc.weights, target);
                }
            }
            SettleMaturingTribes(dc);
            AutoSaveManager.CheckAutoSave(dc.tileMan, dc);
            AutopilotHUD.RefreshTexts();
        }

        private static void SettleMaturingTribes(drawCard dc)
        {
            if (dc == null || dc.tileMan == null || dc.tileMan.nations == null) return;
            bool isLate = (ActivePreset == EraPresetId.Late) ||
                          (AutoEraEnabled && dc.turnCount >= EraStepTurns * 2) ||
                          dc.turnCount >= 95;
            bool isMid = !isLate && ((ActivePreset == EraPresetId.Middle) ||
                                     (AutoEraEnabled && dc.turnCount >= EraStepTurns) ||
                                     dc.turnCount >= 50);

            if (isLate)
            {
                dc.migrateChance = 0f;
            }
            else if (dc.migrateChance > 2.5f)
            {
                dc.migrateChance = isMid ? 1.5f : 2.5f;
            }

            int maxTribeTiles = isMid ? 30 : 52;
            TilemapManager tm = dc.tileMan;
            for (int i = 0; i < tm.nations.Count; i++)
            {
                Nations n = tm.nations[i];
                if (n == null || n.ID <= 0 || n.isDead || !n.isTribe) continue;
                if (isLate)
                {
                    n.isTribe = false;
                    continue;
                }
                HashSet<Vector3Int> nt;
                if (tm.nationTiles != null && tm.nationTiles.TryGetValue(n.ID, out nt) && nt != null && nt.Count >= maxTribeTiles)
                {
                    n.isTribe = false;
                }
            }
        }

        internal static void ToggleAutoEra(cardWeights cw)
        {
            AutoEraEnabled = !AutoEraEnabled;
            PlayerPrefs.SetInt(Plugin.PrefAutoEraKey, AutoEraEnabled ? 1 : 0);
            PlayerPrefs.Save();

            if (AutoEraEnabled && cw != null && (cw.card == null || cw.card.turnCount < EraStepTurns))
            {
                ApplyPresetToSliders(cw, EraPresetId.Early, true);
            }
            SetupWeightsUI.RefreshTexts();
            AutopilotHUD.RefreshTexts();
        }

        internal static void CycleEraStep()
        {
            if (EraStepTurns == 40) EraStepTurns = 60;
            else if (EraStepTurns == 60) EraStepTurns = 80;
            else EraStepTurns = 40;

            PlayerPrefs.SetInt(Plugin.PrefEraStepKey, EraStepTurns);
            PlayerPrefs.Save();
            SetupWeightsUI.RefreshTexts();
            AutopilotHUD.RefreshTexts();
        }

        internal static string GetHudEraText(drawCard dc)
        {
            int turn = dc != null ? dc.turnCount : 0;
            if (AutoEraEnabled)
            {
                if (turn < EraStepTurns)
                {
                    int left = EraStepTurns - turn;
                    return Plugin.IsRussian ? ("Ранняя · " + left + "х") : ("Early · " + left + "t");
                }
                if (turn < EraStepTurns * 2)
                {
                    int left = EraStepTurns * 2 - turn;
                    return Plugin.IsRussian ? ("Средняя · " + left + "х") : ("Mid · " + left + "t");
                }
                return Plugin.IsRussian ? "Поздняя эпоха" : "Late Era";
            }

            switch (ActivePreset)
            {
                case EraPresetId.Early: return Plugin.IsRussian ? "Пресет: Ранняя" : "Era: Early";
                case EraPresetId.Middle: return Plugin.IsRussian ? "Пресет: Средняя" : "Era: Middle";
                case EraPresetId.Late: return Plugin.IsRussian ? "Пресет: Поздняя" : "Era: Late";
                default: return Plugin.IsRussian ? "Пресет: Стандарт" : "Era: Standard";
            }
        }
    }

    internal static class SetupWeightsUI
    {
        private static cardWeights _cw;
        private static TMP_Text _hdrEra, _hdrAuto;
        private static TMP_Text _btnEarly, _btnMiddle, _btnLate, _btnStandard;
        private static TMP_Text _btnAutoEra, _btnEraStep, _btnAutopilot, _btnAutoSpeed;
        private static Image _imgEarly, _imgMiddle, _imgLate, _imgStandard, _imgAutoEra, _imgEraStep, _imgAutopilot, _imgAutoSpeed;
        private static bool _injected;

        private static readonly Color ColPresetActive = new Color(0.75f, 0.56f, 0.96f, 1f);
        private static readonly Color ColPresetIdle = new Color(0.84f, 0.90f, 0.82f, 0.78f);
        private static readonly Color ColToggleOn = new Color(0.60f, 0.92f, 0.66f, 1f);
        private static readonly Color ColToggleOff = new Color(0.86f, 0.86f, 0.84f, 0.82f);
        private static readonly Color ColYellowNote = new Color(1f, 0.93f, 0.60f, 0.95f);

        internal static void ResetForScene()
        {
            _cw = null;
            _hdrEra = _hdrAuto = null;
            _btnEarly = _btnMiddle = _btnLate = _btnStandard = _btnAutoEra = _btnEraStep = _btnAutopilot = _btnAutoSpeed = null;
            _imgEarly = _imgMiddle = _imgLate = _imgStandard = _imgAutoEra = _imgEraStep = _imgAutopilot = _imgAutoSpeed = null;
            _injected = false;
        }

        internal static void Inject(cardWeights cw)
        {
            if (_injected || cw == null) return;
            _cw = cw;
            try
            {
                Transform weightsRoot = cw.transform;
                Transform confirmTf = weightsRoot.Find("Confirm");
                if (confirmTf == null) return;

                Transform cardsTabTf = weightsRoot.Find("Cards");
                GameObject confirmObj = confirmTf.gameObject;
                GameObject headerTemplate = cardsTabTf != null ? cardsTabTf.gameObject : confirmObj;

                // Section 1: Era & Presets (right column under Tribal Start)
                _hdrEra = MakeHeader(headerTemplate, weightsRoot, "DoodleRU_HdrEra", new Vector2(-134f, 232f), new Vector2(204f, 26f));

                _btnEarly = MakeRightButton(confirmObj, weightsRoot, "DoodleRU_PresetEarly", new Vector2(-186f, 198f), new Vector2(100f, 25f), out _imgEarly, delegate
                {
                    EraManager.ApplyPresetLive(_cw != null ? _cw.card : null, _cw, EraPresetId.Early);
                });
                _btnMiddle = MakeRightButton(confirmObj, weightsRoot, "DoodleRU_PresetMiddle", new Vector2(-82f, 198f), new Vector2(100f, 25f), out _imgMiddle, delegate
                {
                    EraManager.ApplyPresetLive(_cw != null ? _cw.card : null, _cw, EraPresetId.Middle);
                });
                _btnLate = MakeRightButton(confirmObj, weightsRoot, "DoodleRU_PresetLate", new Vector2(-186f, 168f), new Vector2(100f, 25f), out _imgLate, delegate
                {
                    EraManager.ApplyPresetLive(_cw != null ? _cw.card : null, _cw, EraPresetId.Late);
                });
                _btnStandard = MakeRightButton(confirmObj, weightsRoot, "DoodleRU_PresetStd", new Vector2(-82f, 168f), new Vector2(100f, 25f), out _imgStandard, delegate
                {
                    EraManager.ApplyPresetLive(_cw != null ? _cw.card : null, _cw, EraPresetId.Standard);
                });

                _btnAutoEra = MakeRightButton(confirmObj, weightsRoot, "DoodleRU_AutoEraToggle", new Vector2(-168f, 134f), new Vector2(136f, 25f), out _imgAutoEra, delegate
                {
                    EraManager.ToggleAutoEra(_cw);
                });
                _btnEraStep = MakeRightButton(confirmObj, weightsRoot, "DoodleRU_EraStepBtn", new Vector2(-64f, 134f), new Vector2(64f, 25f), out _imgEraStep, delegate
                {
                    EraManager.CycleEraStep();
                });

                // Section 2: Autopilot (bottom-right of settings/setup screen only)
                _hdrAuto = MakeHeader(headerTemplate, weightsRoot, "DoodleRU_HdrAutopilot", new Vector2(-134f, 84f), new Vector2(204f, 26f));

                _btnAutopilot = MakeRightButton(confirmObj, weightsRoot, "DoodleRU_SetupAutopilot", new Vector2(-168f, 50f), new Vector2(136f, 25f), out _imgAutopilot, delegate
                {
                    HistoryAutopilot.ToggleEnabled();
                });
                _btnAutoSpeed = MakeRightButton(confirmObj, weightsRoot, "DoodleRU_SetupAutoSpeed", new Vector2(-64f, 50f), new Vector2(64f, 25f), out _imgAutoSpeed, delegate
                {
                    HistoryAutopilot.CycleSpeed();
                });

                _injected = true;
                if (EraManager.AutoEraEnabled && (cw.card == null || cw.card.turnCount == 0))
                {
                    EraManager.ApplyPresetLive(cw.card, _cw, EraPresetId.Early);
                }
                else if (EraManager.ActivePreset != EraPresetId.Standard && (cw.card == null || cw.card.turnCount == 0))
                {
                    EraManager.ApplyPresetLive(cw.card, _cw, EraManager.ActivePreset);
                }
                RefreshTexts();
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError("SetupWeightsUI.Inject failed: " + ex);
            }
        }

        private static TMP_Text MakeHeader(GameObject template, Transform parent, string name, Vector2 pos, Vector2 size)
        {
            GameObject obj = UnityEngine.Object.Instantiate(template, parent, false);
            obj.name = name;
            obj.SetActive(true);

            Button btn = obj.GetComponent<Button>();
            if (btn != null) UnityEngine.Object.Destroy(btn);

            RectTransform rt = obj.GetComponent<RectTransform>();
            if (rt != null)
            {
                rt.anchorMin = new Vector2(1f, 0.5f);
                rt.anchorMax = new Vector2(1f, 0.5f);
                rt.pivot = new Vector2(0.5f, 0.5f);
                rt.anchoredPosition = pos;
                rt.sizeDelta = size;
            }

            Image img = obj.GetComponent<Image>();
            if (img != null) img.raycastTarget = false;

            TMP_Text label = obj.GetComponentInChildren<TMP_Text>(true);
            if (label != null)
            {
                Plugin.CustomButtonTextIds.Add(label.GetInstanceID());
                label.raycastTarget = false;
                label.enableWordWrapping = false;
                label.enableAutoSizing = true;
                label.fontSizeMax = 16f;
                label.fontSizeMin = 9f;
            }
            return label;
        }

        private static TMP_Text MakeRightButton(GameObject template, Transform parent, string name, Vector2 pos, Vector2 size, out Image bgImg, UnityAction onClick)
        {
            GameObject obj = UnityEngine.Object.Instantiate(template, parent, false);
            obj.name = name;
            obj.SetActive(true);

            RectTransform rt = obj.GetComponent<RectTransform>();
            if (rt != null)
            {
                rt.anchorMin = new Vector2(1f, 0.5f);
                rt.anchorMax = new Vector2(1f, 0.5f);
                rt.pivot = new Vector2(0.5f, 0.5f);
                rt.anchoredPosition = pos;
                rt.sizeDelta = size;
            }

            bgImg = obj.GetComponent<Image>();

            Button btn = obj.GetComponent<Button>();
            if (btn != null)
            {
                btn.onClick = new Button.ButtonClickedEvent();
                btn.onClick.AddListener(onClick);
            }

            TMP_Text label = obj.GetComponentInChildren<TMP_Text>(true);
            if (label != null)
            {
                Plugin.CustomButtonTextIds.Add(label.GetInstanceID());
                label.enableWordWrapping = false;
                label.enableAutoSizing = true;
                label.fontSizeMax = 14f;
                label.fontSizeMin = 8f;
            }
            return label;
        }

        internal static void RefreshTexts()
        {
            if (!_injected) return;
            EraPresetId cur = EraManager.ActivePreset;

            if (_hdrEra != null) _hdrEra.text = Plugin.IsRussian ? "Эпоха и пресет" : "Era & Preset";
            if (_hdrAuto != null) _hdrAuto.text = Plugin.IsRussian ? "Автопилот (ИИ)" : "Autopilot (AI)";

            if (_btnEarly != null) _btnEarly.text = Plugin.IsRussian ? "Ранняя" : "Early";
            if (_btnMiddle != null) _btnMiddle.text = Plugin.IsRussian ? "Средняя" : "Middle";
            if (_btnLate != null) _btnLate.text = Plugin.IsRussian ? "Поздняя" : "Late";
            if (_btnStandard != null) _btnStandard.text = Plugin.IsRussian ? "Стандарт" : "Standard";

            if (_imgEarly != null) _imgEarly.color = cur == EraPresetId.Early ? ColPresetActive : ColPresetIdle;
            if (_imgMiddle != null) _imgMiddle.color = cur == EraPresetId.Middle ? ColPresetActive : ColPresetIdle;
            if (_imgLate != null) _imgLate.color = cur == EraPresetId.Late ? ColPresetActive : ColPresetIdle;
            if (_imgStandard != null) _imgStandard.color = cur == EraPresetId.Standard ? ColPresetActive : ColPresetIdle;

            if (_btnAutoEra != null)
            {
                _btnAutoEra.text = Plugin.IsRussian
                    ? (EraManager.AutoEraEnabled ? "Автосмена: Вкл" : "Автосмена: Выкл")
                    : (EraManager.AutoEraEnabled ? "Auto-Era: On" : "Auto-Era: Off");
            }
            if (_imgAutoEra != null) _imgAutoEra.color = EraManager.AutoEraEnabled ? ColToggleOn : ColToggleOff;

            if (_btnEraStep != null)
            {
                _btnEraStep.text = EraManager.EraStepTurns + (Plugin.IsRussian ? " х." : "t");
            }
            if (_imgEraStep != null) _imgEraStep.color = ColYellowNote;

            if (_btnAutopilot != null)
            {
                _btnAutopilot.text = Plugin.IsRussian
                    ? (HistoryAutopilot.Enabled ? "Авто: Вкл" : "Авто: Выкл")
                    : (HistoryAutopilot.Enabled ? "Auto: On" : "Auto: Off");
            }
            if (_imgAutopilot != null) _imgAutopilot.color = HistoryAutopilot.Enabled ? ColToggleOn : ColToggleOff;

            if (_btnAutoSpeed != null)
            {
                _btnAutoSpeed.text = HistoryAutopilot.Speed + "x";
            }
            if (_imgAutoSpeed != null) _imgAutoSpeed.color = ColYellowNote;
        }
    }

    internal static class AutopilotHUD
    {
        private static drawCard _dc;
        private static GameObject _eraObj;
        private static TMP_Text _eraStatusText;
        private static GameObject _pauseObj;
        private static TMP_Text _pauseText;
        private static Transform _hudParent;
        private static bool _injected;

        internal static void ResetForScene()
        {
            _dc = null;
            _eraObj = null;
            _eraStatusText = null;
            _pauseObj = null;
            _pauseText = null;
            _hudParent = null;
            _injected = false;
        }

        internal static void EnsureInjected(drawCard dc)
        {
            if (_injected || dc == null || dc.turnText == null || dc.weights == null) return;
            _dc = dc;
            try
            {
                _hudParent = dc.turnText.transform.parent;
                Transform confirmTf = dc.weights.transform.Find("Confirm");
                if (_hudParent == null || confirmTf == null) return;
                GameObject btnTemplate = confirmTf.gameObject;

                // Pure borderless marker text directly above "Ход: N" (cloned from turnText itself)
                RectTransform turnRt = dc.turnText.rectTransform;
                Vector2 origTurnPos = turnRt.anchoredPosition;
                turnRt.anchoredPosition = new Vector2(origTurnPos.x, origTurnPos.y - 6f);

                _eraObj = UnityEngine.Object.Instantiate(dc.turnText.gameObject, _hudParent, false);
                _eraObj.name = "DoodleRU_HudEraLabel";
                _eraObj.SetActive(true);

                RectTransform eraRt = _eraObj.GetComponent<RectTransform>();
                if (eraRt != null)
                {
                    eraRt.anchorMin = turnRt.anchorMin;
                    eraRt.anchorMax = turnRt.anchorMax;
                    eraRt.pivot = turnRt.pivot;
                    eraRt.sizeDelta = new Vector2(Mathf.Max(turnRt.sizeDelta.x, 160f), 18f);
                    eraRt.anchoredPosition = new Vector2(origTurnPos.x, origTurnPos.y + 12f);
                }

                _eraStatusText = _eraObj.GetComponent<TMP_Text>();
                if (_eraStatusText != null)
                {
                    Plugin.CustomButtonTextIds.Add(_eraStatusText.GetInstanceID());
                    _eraStatusText.enableWordWrapping = false;
                    _eraStatusText.enableAutoSizing = true;
                    _eraStatusText.fontSizeMax = 13f;
                    _eraStatusText.fontSizeMin = 9f;
                    _eraStatusText.raycastTarget = true;
                }

                Button eraBtn = _eraObj.GetComponent<Button>();
                if (eraBtn == null) eraBtn = _eraObj.AddComponent<Button>();
                eraBtn.transition = Selectable.Transition.None;
                eraBtn.onClick = new Button.ButtonClickedEvent();
                eraBtn.onClick.AddListener(delegate
                {
                    if (_dc != null && _dc.weights != null)
                    {
                        EraManager.ToggleAutoEra(_dc.weights);
                    }
                });

                CreatePauseBadge(btnTemplate, _hudParent);

                _injected = true;
                RefreshTexts();
                UpdateVisibility(dc);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError("AutopilotHUD.EnsureInjected failed: " + ex);
            }
        }

        private static void CreatePauseBadge(GameObject template, Transform parent)
        {
            GameObject obj = UnityEngine.Object.Instantiate(template, parent, false);
            obj.name = "DoodleRU_PauseBadge";
            obj.SetActive(false);
            _pauseObj = obj;

            RectTransform rt = obj.GetComponent<RectTransform>();
            if (rt != null)
            {
                rt.anchorMin = new Vector2(0.5f, 0.5f);
                rt.anchorMax = new Vector2(0.5f, 0.5f);
                rt.pivot = new Vector2(0.5f, 0.5f);
                rt.anchoredPosition = new Vector2(0f, 34f);
                rt.sizeDelta = new Vector2(184f, 48f);
            }

            Image bg = obj.GetComponent<Image>();
            if (bg != null) bg.color = new Color(0.12f, 0.13f, 0.18f, 0.90f);

            Button btn = obj.GetComponent<Button>();
            if (btn != null)
            {
                btn.onClick = new Button.ButtonClickedEvent();
                btn.onClick.AddListener(delegate
                {
                    if (HistoryAutopilot.Enabled)
                    {
                        HistoryAutopilot.Paused = !HistoryAutopilot.Paused;
                        UpdateVisibility(_dc);
                    }
                });
            }

            TMP_Text label = obj.GetComponentInChildren<TMP_Text>(true);
            if (label != null)
            {
                Plugin.CustomButtonTextIds.Add(label.GetInstanceID());
                label.enableWordWrapping = false;
                label.enableAutoSizing = false;
                label.fontSize = 21f;
                label.color = new Color(0.98f, 0.97f, 0.92f, 1f);
                RectTransform lrt = label.rectTransform;
                if (lrt != null)
                {
                    lrt.offsetMin = new Vector2(34f, 0f);
                    lrt.offsetMax = new Vector2(-8f, 0f);
                }
                _pauseText = label;
            }

            // Two crisp vertical pause bars on the left of the badge (no missing font glyph risk)
            CreatePauseBar(obj.transform, "PauseBarL", -48f);
            CreatePauseBar(obj.transform, "PauseBarR", -34f);
        }

        private static void CreatePauseBar(Transform parent, string name, float xOffset)
        {
            GameObject bar = new GameObject(name);
            bar.transform.SetParent(parent, false);
            RectTransform rt = bar.AddComponent<RectTransform>();
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = new Vector2(xOffset, 0f);
            rt.sizeDelta = new Vector2(7f, 20f);
            Image img = bar.AddComponent<Image>();
            img.color = new Color(0.98f, 0.97f, 0.92f, 1f);
            img.raycastTarget = false;
        }

        internal static void UpdateVisibility(drawCard dc)
        {
            if (!_injected || dc == null) return;
            bool hide = false;
            if (dc.weights != null && dc.weights.gameObject.activeInHierarchy) hide = true;
            else if (dc.brush != null && dc.brush.inspectorObject != null && dc.brush.inspectorObject.activeInHierarchy) hide = true;
            else if (dc.tileMan != null && dc.tileMan.loadScreen != null && dc.tileMan.loadScreen.activeInHierarchy) hide = true;
            else if (dc.deadList != null && dc.deadList.activeInHierarchy) hide = true;
            else if (dc.deadFaithList != null && dc.deadFaithList.activeInHierarchy) hide = true;
            else if (dc.esc != null)
            {
                if ((dc.esc.weightMenu != null && dc.esc.weightMenu.activeInHierarchy) ||
                    (dc.esc.settingsMenu != null && dc.esc.settingsMenu.activeInHierarchy) ||
                    (dc.esc.exitMenu != null && dc.esc.exitMenu.activeInHierarchy) ||
                    (dc.esc.saveMenu != null && dc.esc.saveMenu.activeInHierarchy) ||
                    (dc.esc.loadMenu != null && dc.esc.loadMenu.activeInHierarchy) ||
                    (dc.esc.sceneMenu != null && dc.esc.sceneMenu.activeInHierarchy))
                {
                    hide = true;
                }
            }

            if (_eraObj != null)
            {
                bool wantEra = !hide;
                if (_eraObj.activeSelf != wantEra) _eraObj.SetActive(wantEra);
            }

            if (_pauseObj != null)
            {
                bool wantPause = !hide && HistoryAutopilot.Enabled && HistoryAutopilot.Paused;
                if (wantPause && _pauseText != null)
                {
                    string wantStr = Plugin.IsRussian ? "ПАУЗА" : "PAUSE";
                    if (_pauseText.text != wantStr) _pauseText.text = wantStr;
                }
                if (_pauseObj.activeSelf != wantPause) _pauseObj.SetActive(wantPause);
            }
        }

        internal static void RefreshTexts()
        {
            if (!_injected) return;
            if (_eraStatusText != null) _eraStatusText.text = EraManager.GetHudEraText(_dc);
            if (_pauseText != null) _pauseText.text = Plugin.IsRussian ? "ПАУЗА" : "PAUSE";
        }
    }

    internal static class HistoryAutopilot
    {
        internal static bool Enabled = false;
        internal static bool Paused = false;
        internal static bool InAiDraw = false;
        internal static int Speed = 1; // 1, 2, 5

        private struct DiplomacyState
        {
            public int WarTurnsLeft;
            public float Hostility;
            public int BorderIncidents;
        }

        private static float _nextActionTime;
        private static readonly List<Vector3Int> _frontier = new List<Vector3Int>(512);
        private static readonly HashSet<Vector3Int> _frontierSet = new HashSet<Vector3Int>();
        private static int _activePaintNation = -1;
        private static bool _hasLastPainted;
        private static Vector3Int _lastPaintedCell;

        private static bool _awaitingDraw;
        private static int _drawStartTurn = -1;
        private static float _drawDeadline;

        private static int _lastSimTurn = -1;
        private static int _lastTurnTileChecks = -1;
        private static int _lastEnclaveTurn = -1;
        private static int _lastRebellionTurn = -20;
        private static int _lastEmergenceTurn = -20;
        private static int _lastAllianceTurn = -15;
        private static int _boostedForTurn = -1;
        private static int _estimatedLandTiles = 0;
        private static float _cachedUnclaimedRatio = 1f;

        private static readonly Dictionary<long, DiplomacyState> _diplomacy = new Dictionary<long, DiplomacyState>();
        private static readonly HashSet<int> _fallenLogged = new HashSet<int>();
        private static readonly Dictionary<int, int> _peakTiles = new Dictionary<int, int>();
        private static readonly Dictionary<int, int> _crisisTurn = new Dictionary<int, int>();
        private static readonly Dictionary<int, float> _weaknessCache = new Dictionary<int, float>();
        private static readonly HashSet<int> _atWarNations = new HashSet<int>();
        private static readonly Dictionary<int, int> _frontierEnemyCounts = new Dictionary<int, int>();
        private static readonly Dictionary<Vector3Int, bool> _landCache = new Dictionary<Vector3Int, bool>(16384);
        private static readonly List<long> _diplomacyKeysTmp = new List<long>(64);
        private static readonly List<Nations> _aliveTmp = new List<Nations>(64);
        private static readonly List<float> _weightsTmp = new List<float>(64);
        private static readonly List<Vector3Int> _seedAnchorsTmp = new List<Vector3Int>(128);
        private static readonly List<Vector3Int> _enclaveFlipTmp = new List<Vector3Int>(24);
        private static readonly List<int> _enclaveOwnerTmp = new List<int>(24);
        private static readonly List<Vector3Int> _enclaveCompTmp = new List<Vector3Int>(8);
        private static readonly Dictionary<int, int> _enclaveBorderCounts = new Dictionary<int, int>(8);
        private static readonly Dictionary<int, Vector3Int> _capitals = new Dictionary<int, Vector3Int>(64);
        private static readonly Dictionary<int, int> _capitalMissTurn = new Dictionary<int, int>(64);
        private static readonly List<Vector3Int> _rebelClusterTmp = new List<Vector3Int>(140);
        private static readonly HashSet<Vector3Int> _rebelVisitedTmp = new HashSet<Vector3Int>();

        private static readonly Vector3Int[] _dirs = new Vector3Int[]
        {
            new Vector3Int(1, 0, 0), new Vector3Int(-1, 0, 0),
            new Vector3Int(0, 1, 0), new Vector3Int(0, -1, 0)
        };

        internal static void LoadPrefs()
        {
            int sp = PlayerPrefs.GetInt(Plugin.PrefAutoSpeedKey, 1);
            Speed = (sp == 1 || sp == 2 || sp == 5) ? sp : 1;
        }

        internal static void ResetForScene()
        {
            Paused = false;
            InAiDraw = false;
            _nextActionTime = 0f;
            ResetForLoad();
        }

        private static bool _inManualMigration;
        private static int _migNationId;
        private static int _migStartTiles;
        private static string _migCard;

        internal static void ResetForLoad()
        {
            _frontier.Clear();
            _frontierSet.Clear();
            _activePaintNation = -1;
            _hasLastPainted = false;
            _awaitingDraw = false;
            _drawStartTurn = -1;
            _drawDeadline = 0f;
            _lastSimTurn = -1;
            _lastTurnTileChecks = -1;
            _lastEnclaveTurn = -1;
            _lastRebellionTurn = -20;
            _lastEmergenceTurn = -20;
            _lastAllianceTurn = -15;
            _boostedForTurn = -1;
            _estimatedLandTiles = 0;
            _cachedUnclaimedRatio = 1f;
            _inManualMigration = false;
            _migNationId = 0;
            _migStartTiles = 0;
            _migCard = null;
            _diplomacy.Clear();
            _fallenLogged.Clear();
            _peakTiles.Clear();
            _crisisTurn.Clear();
            _weaknessCache.Clear();
            _atWarNations.Clear();
            _frontierEnemyCounts.Clear();
            _capitals.Clear();
            _capitalMissTurn.Clear();
            _landCache.Clear();
        }

        internal static IEnumerator IdleRoutine()
        {
            while (true)
            {
                yield return null;
            }
        }

        internal static void EnsureNonNullCoroutine(mouseBrush mb)
        {
            if (mb == null) return;
            if (mb.currCoroutine == null)
            {
                mb.currCoroutine = mb.StartCoroutine(IdleRoutine());
            }
        }

        internal static void SwitchToIdleCoroutine(mouseBrush mb)
        {
            if (mb == null) return;
            if (mb.currCoroutine != null)
            {
                mb.StopCoroutine(mb.currCoroutine);
            }
            mb.currCoroutine = mb.StartCoroutine(IdleRoutine());
        }

        internal static void ToggleEnabled()
        {
            Enabled = !Enabled;
            Paused = false;
            _awaitingDraw = false;
            _frontier.Clear();
            _frontierSet.Clear();
            _activePaintNation = -1;
            _hasLastPainted = false;
            _nextActionTime = Time.unscaledTime + 0.25f;

            // Ensure brush coroutine and tribal state are safe if user switches back to manual play
            TilemapManager tm = UnityEngine.Object.FindObjectOfType<TilemapManager>();
            if (tm != null && tm.brush != null)
            {
                if (!Enabled) tm.brush.tribal = false;
                EnsureNonNullCoroutine(tm.brush);
            }

            SetupWeightsUI.RefreshTexts();
            AutopilotHUD.RefreshTexts();
            if (tm != null && tm.card != null) AutopilotHUD.UpdateVisibility(tm.card);
        }

        internal static void CycleSpeed()
        {
            if (Speed == 1) Speed = 2;
            else if (Speed == 2) Speed = 5;
            else Speed = 1;

            PlayerPrefs.SetInt(Plugin.PrefAutoSpeedKey, Speed);
            PlayerPrefs.Save();
            SetupWeightsUI.RefreshTexts();
        }

        private static float PhaseDelay()
        {
            if (Speed >= 5) return 0.04f;
            if (Speed == 2) return 0.16f;
            return 0.42f;
        }

        private static int TilesPerTick(float colorPower)
        {
            // Keep per-frame Tilemap.SetColor batches bounded so Unity doesn't stall rebuilding tilemap chunks
            if (Speed >= 5) return Mathf.Clamp(Mathf.CeilToInt(colorPower / 8f), 16, 56);
            if (Speed == 2) return Mathf.Clamp(Mathf.CeilToInt(colorPower / 13f), 8, 24);
            return Mathf.Clamp(Mathf.CeilToInt(colorPower / 20f), 5, 14);
        }

        private static long PairKey(int a, int b)
        {
            int lo = a < b ? a : b;
            int hi = a < b ? b : a;
            return ((long)lo << 32) | (uint)hi;
        }

        internal static bool IsCapitalCell(TilemapManager tm, int nationId, Vector3Int cell)
        {
            Vector3Int cap;
            return TryGetCapitalCell(tm, nationId, out cap) && cap == cell;
        }

        internal static bool TryGetCapitalCell(TilemapManager tm, int nationId, out Vector3Int capCell)
        {
            capCell = default(Vector3Int);
            if (tm == null || tm.tileDataDict == null || nationId <= 0) return false;

            Vector3Int cached;
            if (_capitals.TryGetValue(nationId, out cached))
            {
                TileData ctd;
                if (tm.tileDataDict.TryGetValue(cached, out ctd) && ctd != null && ctd.kingdomIndex == nationId && ctd.CityIndex)
                {
                    capCell = cached;
                    return true;
                }
                _capitals.Remove(nationId);
            }

            int turn = tm.card != null ? tm.card.turnCount : 0;
            int lastMiss;
            if (_capitalMissTurn.TryGetValue(nationId, out lastMiss) && Math.Abs(turn - lastMiss) < 8)
            {
                return false;
            }

            if (tm.markers != null && tm.tilemap != null)
            {
                Transform mr = tm.markers.transform;
                int mc = mr.childCount;
                for (int i = 0; i < mc; i++)
                {
                    Transform ch = mr.GetChild(i);
                    if (ch == null) continue;
                    Vector3Int pos = tm.tilemap.WorldToCell(ch.position);
                    TileData mtd;
                    if (tm.tileDataDict.TryGetValue(pos, out mtd) && mtd != null && mtd.kingdomIndex == nationId && mtd.CityIndex)
                    {
                        _capitals[nationId] = pos;
                        _capitalMissTurn.Remove(nationId);
                        capCell = pos;
                        return true;
                    }
                }
            }

            _capitalMissTurn[nationId] = turn;
            return false;
        }

        private static bool AreAllied(TilemapManager tm, int idA, int idB)
        {
            if (tm == null || tm.brush == null || idA <= 0 || idB <= 0 || idA == idB) return false;
            Nations a = tm.brush.GetNationByID(idA);
            Nations b = tm.brush.GetNationByID(idB);
            return a != null && b != null && !a.isDead && !b.isDead && a.group > 0 && a.group == b.group;
        }

        internal static void OnTileWillChange(TilemapManager tm, Vector3Int cell, int newKingdom)
        {
            if (tm == null || tm.tileDataDict == null) return;
            TileData td;
            int oldOwner = 0;
            bool wasCity = false;
            if (tm.tileDataDict.TryGetValue(cell, out td) && td != null)
            {
                oldOwner = td.kingdomIndex;
                wasCity = td.CityIndex;
            }
            if (oldOwner != newKingdom)
            {
                MapLabels.MarkNationDirty(oldOwner, newKingdom);
            }
            if (newKingdom <= 0) return;

            if (oldOwner > 0 && oldOwner != newKingdom)
            {
                // Avoid escalating friendly border overlap between alliance members
                if (AreAllied(tm, oldOwner, newKingdom)) return;

                // Border crossed / territory captured -> persistent war memory!
                int turn = tm.card != null ? tm.card.turnCount : 0;
                long key = PairKey(oldOwner, newKingdom);
                DiplomacyState st;
                _diplomacy.TryGetValue(key, out st);

                // Avoid false war-escalation during Split card (when child rebels from parent, only set short truce/tension)
                if (tm.card != null && tm.card.isSplitting)
                {
                    st.Hostility = Mathf.Min(8f, st.Hostility + 0.25f);
                    if (st.WarTurnsLeft < 4) st.WarTurnsLeft = 4;
                    _crisisTurn[oldOwner] = turn;
                }
                else
                {
                    bool wasAtWar = st.WarTurnsLeft > 0;
                    st.BorderIncidents++;
                    st.Hostility = Mathf.Min(12f, st.Hostility + 1.6f);
                    st.WarTurnsLeft = Math.Max(st.WarTurnsLeft, 14);
                    if (wasCity && tm.tilemap != null)
                    {
                        Vector3Int capPos;
                        bool isCap = TryGetCapitalCell(tm, oldOwner, out capPos) && capPos == cell;
                        if (isCap)
                        {
                            _capitals.Remove(oldOwner);
                            _capitalMissTurn.Remove(oldOwner);
                            _crisisTurn[oldOwner] = turn;
                        }
                        Vector3 cwp = tm.tilemap.GetCellCenterWorld(cell);
                        WorldChronicle.AddCityCaptureEvent(tm, turn, newKingdom, oldOwner, cwp.x, cwp.y, isCap);
                    }
                    if (!wasAtWar && tm.tilemap != null)
                    {
                        HashSet<Vector3Int> ta, tb;
                        int ca = (tm.nationTiles != null && tm.nationTiles.TryGetValue(newKingdom, out ta) && ta != null) ? ta.Count : 0;
                        int cb = (tm.nationTiles != null && tm.nationTiles.TryGetValue(oldOwner, out tb) && tb != null) ? tb.Count : 0;
                        if (ca >= 16 && cb >= 16)
                        {
                            Vector3 wp = tm.tilemap.GetCellCenterWorld(cell);
                            WorldChronicle.AddWarStartEvent(tm, turn, newKingdom, oldOwner, wp.x, wp.y);
                        }
                        if (PoliticalTerrain.DiplomacyFocusId > 0)
                        {
                            if (newKingdom == PoliticalTerrain.DiplomacyFocusId)
                                PoliticalTerrain.RefreshNationTilesOnPolitical(tm, oldOwner);
                            else if (oldOwner == PoliticalTerrain.DiplomacyFocusId)
                                PoliticalTerrain.RefreshNationTilesOnPolitical(tm, newKingdom);
                        }

                        // Mutual defense pact: alliance members rally when a member is attacked
                        Nations victim = tm.brush != null ? tm.brush.GetNationByID(oldOwner) : null;
                        if (victim != null && victim.group > 0 && tm.nations != null)
                        {
                            for (int i = 0; i < tm.nations.Count; i++)
                            {
                                Nations ally = tm.nations[i];
                                if (ally == null || ally.isDead || ally.ID <= 0 || ally.ID == oldOwner || ally.ID == newKingdom) continue;
                                if (ally.group != victim.group) continue;
                                if (AreAllied(tm, ally.ID, newKingdom)) continue;
                                long aKey = PairKey(ally.ID, newKingdom);
                                DiplomacyState ast;
                                _diplomacy.TryGetValue(aKey, out ast);
                                ast.Hostility = Mathf.Min(12f, ast.Hostility + 2.4f);
                                if (ast.Hostility >= 2.2f && ast.WarTurnsLeft < 10)
                                {
                                    ast.WarTurnsLeft = 10;
                                    _atWarNations.Add(ally.ID);
                                    _atWarNations.Add(newKingdom);
                                }
                                _diplomacy[aKey] = ast;
                            }
                        }
                    }
                }
                _diplomacy[key] = st;
            }
        }

        internal static void OnTurnCheck(TilemapManager tm, drawCard dc)
        {
            if (tm == null || dc == null) return;
            if (dc.turnCount == _lastSimTurn) return;
            _lastSimTurn = dc.turnCount;

            // Update peak territory & weakness scores
            _weaknessCache.Clear();
            if (tm.nations != null && tm.nationTiles != null)
            {
                for (int i = 0; i < tm.nations.Count; i++)
                {
                    Nations n = tm.nations[i];
                    if (n == null || n.ID <= 0) continue;
                    HashSet<Vector3Int> tiles;
                    int count = (tm.nationTiles.TryGetValue(n.ID, out tiles) && tiles != null) ? tiles.Count : 0;

                    int peak;
                    _peakTiles.TryGetValue(n.ID, out peak);
                    if (n.isDead || count == 0)
                    {
                        if (peak >= 24 && !_fallenLogged.Contains(n.ID))
                        {
                            _fallenLogged.Add(n.ID);
                            WorldChronicle.AddFallEvent(dc.turnCount, n);
                        }
                        continue;
                    }

                    if (count > peak)
                    {
                        _peakTiles[n.ID] = count;
                        peak = count;
                    }

                    float weak = 0f;
                    if (peak >= 20 && count < peak * 0.78f)
                    {
                        weak += Mathf.Clamp((peak - count) / (float)Math.Max(1, peak), 0.1f, 0.8f) * 2.4f;
                    }
                    int crisisAt;
                    if (_crisisTurn.TryGetValue(n.ID, out crisisAt) && (dc.turnCount - crisisAt) <= 14)
                    {
                        weak += 0.9f;
                    }
                    if (weak > 0f) _weaknessCache[n.ID] = weak;
                }
            }

            // Decay active war timers and rebuild quick active-war set without heap allocations
            _atWarNations.Clear();
            _diplomacyKeysTmp.Clear();
            foreach (long k in _diplomacy.Keys) _diplomacyKeysTmp.Add(k);
            for (int i = 0; i < _diplomacyKeysTmp.Count; i++)
            {
                long k = _diplomacyKeysTmp[i];
                DiplomacyState st = _diplomacy[k];
                if (st.WarTurnsLeft > 0)
                {
                    st.WarTurnsLeft--;
                    int a = (int)(k >> 32);
                    int b = (int)(k & 0xffffffffL);
                    if (st.WarTurnsLeft > 0)
                    {
                        _atWarNations.Add(a);
                        _atWarNations.Add(b);
                    }
                    else
                    {
                        WorldChronicle.AddPeaceEvent(tm, dc.turnCount, a, b);
                        if (PoliticalTerrain.DiplomacyFocusId > 0)
                        {
                            if (a == PoliticalTerrain.DiplomacyFocusId) PoliticalTerrain.RefreshNationTilesOnPolitical(tm, b);
                            else if (b == PoliticalTerrain.DiplomacyFocusId) PoliticalTerrain.RefreshNationTilesOnPolitical(tm, a);
                        }
                    }
                }
                else if (st.Hostility > 0f)
                {
                    st.Hostility = Mathf.Max(0f, st.Hostility - 0.15f);
                }

                if (st.WarTurnsLeft <= 0 && st.Hostility <= 0.05f)
                {
                    _diplomacy.Remove(k);
                }
                else
                {
                    _diplomacy[k] = st;
                }
            }

            // Sample map once per turn (or every 3 turns) for unclaimed fraction & micro-enclave cleanup
            if (_lastTurnTileChecks < 0 || Math.Abs(dc.turnCount - _lastTurnTileChecks) >= 3)
            {
                _lastTurnTileChecks = dc.turnCount;
                SampleUnclaimedRatio(tm);
            }
            if (_lastEnclaveTurn < 0 || Math.Abs(dc.turnCount - _lastEnclaveTurn) >= 6)
            {
                _lastEnclaveTurn = dc.turnCount;
                CleanupMicroEnclaves(tm);
            }
        }

        private static void CleanupMicroEnclaves(TilemapManager tm)
        {
            if (tm == null || tm.tileDataDict == null || tm.tilemap == null || tm.nations == null) return;
            int total = tm.tileDataDict.Count;
            if (total == 0) return;

            _enclaveFlipTmp.Clear();
            _enclaveOwnerTmp.Clear();

            int step = total > 900 ? Math.Max(1, total / 900) : 1;
            int idx = step > 1 ? UnityEngine.Random.Range(0, step) : 0;

            foreach (KeyValuePair<Vector3Int, TileData> kv in tm.tileDataDict)
            {
                if (step > 1 && ((idx++ % step) != 0)) continue;
                TileData td = kv.Value;
                if (td == null || td.kingdomIndex <= 0 || td.isProtected || td.CityIndex || td.terrainIndex == 3) continue;

                int srcOwner = td.kingdomIndex;
                Vector3Int pos = kv.Key;
                _enclaveCompTmp.Clear();
                _enclaveBorderCounts.Clear();
                _enclaveCompTmp.Add(pos);

                int head = 0;
                int extEdges = 0;
                bool abortPocket = false;
                while (head < _enclaveCompTmp.Count && !abortPocket)
                {
                    Vector3Int cur = _enclaveCompTmp[head++];
                    for (int d = 0; d < 4; d++)
                    {
                        Vector3Int nb = cur + _dirs[d];
                        TileData ntd;
                        if (!tm.tileDataDict.TryGetValue(nb, out ntd) || ntd == null || ntd.terrainIndex == 3 || ntd.kingdomIndex <= 0)
                        {
                            // Touches sea or unclaimed wilderness -> do not erase real coasts, islands, or frontier outposts
                            abortPocket = true;
                            break;
                        }
                        if (ntd.kingdomIndex == srcOwner)
                        {
                            if (ntd.isProtected || ntd.CityIndex) { abortPocket = true; break; }
                            bool seen = false;
                            for (int c = 0; c < _enclaveCompTmp.Count; c++)
                            {
                                if (_enclaveCompTmp[c] == nb) { seen = true; break; }
                            }
                            if (!seen)
                            {
                                if (_enclaveCompTmp.Count >= 3) { abortPocket = true; break; }
                                _enclaveCompTmp.Add(nb);
                            }
                        }
                        else
                        {
                            extEdges++;
                            int hits;
                            _enclaveBorderCounts.TryGetValue(ntd.kingdomIndex, out hits);
                            _enclaveBorderCounts[ntd.kingdomIndex] = hits + 1;
                        }
                    }
                }

                if (abortPocket || extEdges < 3) continue;

                int domId = -1;
                int domHits = 0;
                foreach (KeyValuePair<int, int> bk in _enclaveBorderCounts)
                {
                    if (bk.Value > domHits) { domHits = bk.Value; domId = bk.Key; }
                }
                if (domId > 0 && domHits >= extEdges - 1)
                {
                    for (int c = 0; c < _enclaveCompTmp.Count; c++)
                    {
                        _enclaveFlipTmp.Add(_enclaveCompTmp[c]);
                        _enclaveOwnerTmp.Add(domId);
                    }
                    if (_enclaveFlipTmp.Count >= 10) break;
                }
            }

            if (_enclaveFlipTmp.Count == 0) return;

            for (int i = 0; i < _enclaveFlipTmp.Count; i++)
            {
                int ownerId = _enclaveOwnerTmp[i];
                Nations n = tm.brush != null ? tm.brush.GetNationByID(ownerId) : null;
                if (n != null && !n.isDead)
                {
                    tm.SetTile(_enclaveFlipTmp[i], n.ID, n.origin, n.faith, n.group);
                }
            }
        }

        private static bool TryTriggerEmpireSeparatism(TilemapManager tm, mouseBrush mb, drawCard dc)
        {
            if (tm == null || mb == null || dc == null || tm.nations == null || tm.nationTiles == null) return false;
            if (dc.turnCount < 75 || (dc.turnCount - _lastRebellionTurn) < 16) return false;

            int livingCount = 0;
            int totalClaimed = 0;
            Nations biggest = null;
            int biggestCount = 0;

            for (int i = 0; i < tm.nations.Count; i++)
            {
                Nations n = tm.nations[i];
                if (n == null || n.ID <= 0 || n.isDead) continue;
                HashSet<Vector3Int> ts;
                if (!tm.nationTiles.TryGetValue(n.ID, out ts) || ts == null || ts.Count == 0) continue;
                livingCount++;
                totalClaimed += ts.Count;
                if (ts.Count > biggestCount)
                {
                    biggestCount = ts.Count;
                    biggest = n;
                }
            }

            if (biggest == null || livingCount >= 44 || totalClaimed < 360) return false;

            int lastCrisis;
            bool recentCrisis = _crisisTurn.TryGetValue(biggest.ID, out lastCrisis) && (dc.turnCount - lastCrisis) <= 10;
            int threshold = EraManager.ActivePreset == EraPresetId.Late ? Math.Max(340, (int)(totalClaimed * 0.21f)) : Math.Max(440, (int)(totalClaimed * 0.24f));
            if (recentCrisis) threshold = Math.Max(260, (int)(threshold * 0.80f));
            if (biggestCount < threshold) return false;

            if (!recentCrisis && _crisisTurn.TryGetValue(biggest.ID, out lastCrisis) && (dc.turnCount - lastCrisis) < 18) return false;

            float share = biggestCount / (float)Math.Max(1, totalClaimed);
            float chance = Mathf.Clamp((share - 0.19f) * 0.28f + (dc.cardName == "Age of Division" ? 0.08f : 0f) + (recentCrisis ? 0.06f : 0f), 0.015f, 0.22f);
            if (UnityEngine.Random.value > chance) return false;

            HashSet<Vector3Int> bTiles = tm.nationTiles[biggest.ID];
            double sx = 0, sy = 0;
            int sCount = 0;
            int stride = Math.Max(1, bTiles.Count / 220);
            int idx = 0;
            foreach (Vector3Int p in bTiles)
            {
                if ((idx++ % stride) == 0) { sx += p.x; sy += p.y; sCount++; }
            }
            if (sCount == 0) return false;
            double cx = sx / sCount;
            double cy = sy / sCount;

            Vector3Int seed = default(Vector3Int);
            float bestSeedScore = float.MinValue;
            idx = 0;
            foreach (Vector3Int p in bTiles)
            {
                if ((idx++ % stride) != 0) continue;
                TileData td;
                if (!tm.tileDataDict.TryGetValue(p, out td) || td == null || td.isProtected) continue;
                double dx = p.x - cx;
                double dy = p.y - cy;
                float dist = (float)Math.Sqrt(dx * dx + dy * dy);
                float score = dist + UnityEngine.Random.Range(0f, 8f);
                if (td.originIndex > 0 && td.originIndex != biggest.origin) score += 18f;
                if (td.faithIndex > 0 && td.faithIndex != biggest.faith) score += 12f;
                if (score > bestSeedScore) { bestSeedScore = score; seed = p; }
            }
            if (bestSeedScore <= float.MinValue) return false;

            int desiredSize = Mathf.Clamp(Mathf.RoundToInt(biggestCount * UnityEngine.Random.Range(0.18f, 0.26f)), 32, 125);
            _rebelClusterTmp.Clear();
            _rebelVisitedTmp.Clear();
            _rebelClusterTmp.Add(seed);
            _rebelVisitedTmp.Add(seed);

            int head = 0;
            while (head < _rebelClusterTmp.Count && _rebelClusterTmp.Count < desiredSize)
            {
                Vector3Int cur = _rebelClusterTmp[head++];
                for (int d = 0; d < 4; d++)
                {
                    Vector3Int nb = cur + _dirs[d];
                    if (_rebelVisitedTmp.Contains(nb)) continue;
                    TileData ntd;
                    if (!tm.tileDataDict.TryGetValue(nb, out ntd) || ntd == null || ntd.kingdomIndex != biggest.ID || ntd.isProtected) continue;
                    _rebelVisitedTmp.Add(nb);
                    _rebelClusterTmp.Add(nb);
                    if (_rebelClusterTmp.Count >= desiredSize) break;
                }
            }
            if (_rebelClusterTmp.Count < 18) return false;

            int maxId = 0;
            HashSet<string> usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> aliveNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < tm.nations.Count; i++)
            {
                if (tm.nations[i] != null)
                {
                    if (tm.nations[i].ID > maxId) maxId = tm.nations[i].ID;
                    if (!string.IsNullOrEmpty(tm.nations[i].name))
                    {
                        usedNames.Add(tm.nations[i].name);
                        if (!tm.nations[i].isDead) aliveNames.Add(tm.nations[i].name);
                    }
                }
            }
            int newId = maxId + 1;

            TileData seedTd = tm.tileDataDict[seed];
            int rOrigin = seedTd.originIndex > 0 ? seedTd.originIndex : biggest.origin;
            int rFaith = seedTd.faithIndex > 0 ? seedTd.faithIndex : biggest.faith;

            string rebelName = null;
            // Cultural liberation: revive conquered origin's historic name if no living nation uses it
            if (rOrigin > 0 && rOrigin != biggest.origin && mb != null)
            {
                Origins cult = mb.GetOriginByID(rOrigin);
                if (cult != null && !string.IsNullOrEmpty(cult.name) && !aliveNames.Contains(cult.name))
                {
                    rebelName = cult.name;
                }
            }
            if (string.IsNullOrEmpty(rebelName) && dc.randNames != null && dc.randNames.Count > 0)
            {
                for (int tries = 0; tries < 14; tries++)
                {
                    string cand = dc.randNames[UnityEngine.Random.Range(0, dc.randNames.Count)];
                    if (!string.IsNullOrEmpty(cand) && !usedNames.Contains(cand)) { rebelName = cand; break; }
                }
            }
            if (string.IsNullOrEmpty(rebelName)) rebelName = "Novaya-" + newId;

            string leader = (dc.leaderName != null && dc.leaderName.Count > 0) ? dc.leaderName[UnityEngine.Random.Range(0, dc.leaderName.Count)] : "Rebel Leader";
            leadTrait lt = dc.pickTrait();
            terrainTrait tt = dc.pickTerrain();

            Nations rebel = new Nations();
            rebel.ID = newId;
            rebel.name = rebelName;
            rebel.color = PoliticalTerrain.PickDistinctNationColor(tm);
            rebel.leaderName = leader;
            rebel.leaderTrait = lt != null ? lt.traitName : "Conqueror";
            rebel.terrainTrait = tt != null ? tt.traitName : "None";
            rebel.origin = rOrigin;
            rebel.faith = rFaith;
            rebel.age = 0;
            rebel.group = 0;
            rebel.isDead = false;
            rebel.isTribe = false;

            tm.nations.Add(rebel);
            if (!tm.nationTiles.ContainsKey(newId)) tm.nationTiles[newId] = new HashSet<Vector3Int>();
            if (!tm.nationTileCounts.ContainsKey(newId)) tm.nationTileCounts[newId] = 0;

            for (int i = 0; i < _rebelClusterTmp.Count; i++)
            {
                tm.SetTile(_rebelClusterTmp[i], newId, rOrigin, rFaith, 0);
            }

            long key = PairKey(biggest.ID, newId);
            DiplomacyState st;
            _diplomacy.TryGetValue(key, out st);
            st.Hostility = 6.5f;
            st.WarTurnsLeft = 10;
            _diplomacy[key] = st;
            _crisisTurn[biggest.ID] = dc.turnCount;
            _lastRebellionTurn = dc.turnCount;

            dc.DisplayNations();
            MapLabels.MarkDirty(true);
            if (tm.tilemap != null)
            {
                Vector3 rwp = tm.tilemap.GetCellCenterWorld(seed);
                WorldChronicle.AddRebellionEvent(dc.turnCount, rebel, biggest, rwp.x, rwp.y);
            }
            return true;
        }

        private static void SampleUnclaimedRatio(TilemapManager tm)
        {
            if (tm.tileDataDict == null || tm.tileDataDict.Count == 0 || tm.tilemap == null)
            {
                _cachedUnclaimedRatio = 1f;
                return;
            }
            int step = Math.Max(1, tm.tileDataDict.Count / 500);
            int idx = 0;
            int total = 0;
            int free = 0;
            foreach (KeyValuePair<Vector3Int, TileData> kv in tm.tileDataDict)
            {
                if ((idx++ % step) != 0) continue;
                if (!tm.tilemap.HasTile(kv.Key)) continue;
                if (kv.Value != null && kv.Value.terrainIndex == 3) continue;
                total++;
                if (kv.Value == null || kv.Value.kingdomIndex <= 0) free++;
            }
            _estimatedLandTiles = total * step;
            _cachedUnclaimedRatio = total > 0 ? (free / (float)total) : 1f;
        }

        internal static bool AreNationsAtWar(int idA, int idB) { return AreAtWar(idA, idB); }
        internal static bool IsNationAtWar(int id) { return id > 0 && _atWarNations.Contains(id); }
        internal static float GetNationHostility(int idA, int idB) { return GetHostility(idA, idB); }

        private static bool AreAtWar(int idA, int idB)
        {
            if (idA <= 0 || idB <= 0 || idA == idB) return false;
            DiplomacyState st;
            return _diplomacy.TryGetValue(PairKey(idA, idB), out st) && st.WarTurnsLeft > 0;
        }

        private static float GetHostility(int idA, int idB)
        {
            if (idA <= 0 || idB <= 0 || idA == idB) return 0f;
            DiplomacyState st;
            return _diplomacy.TryGetValue(PairKey(idA, idB), out st) ? st.Hostility : 0f;
        }

        private static float GetWeakness(TilemapManager tm, int nationId)
        {
            if (nationId <= 0) return 0f;
            float w;
            _weaknessCache.TryGetValue(nationId, out w);
            if (_atWarNations.Contains(nationId)) w += 0.5f;
            return w;
        }

        internal static void Tick(TilemapManager tm)
        {
            if (tm == null || tm.card == null || tm.brush == null) return;
            drawCard dc = tm.card;
            mouseBrush mb = tm.brush;

            // Keep diplomacy & map observations fresh even during manual play
            OnTurnCheck(tm, dc);

            if (!Enabled)
            {
                UpdateManualMigration(tm, mb, dc);
                return;
            }

            // Pause while loading or any menu/dialog is open
            if (tm.loadScreen != null && tm.loadScreen.activeInHierarchy) return;
            if (tm.esc != null && tm.esc.hitEscape) return;
            if (IsAnyModalOpen(tm, dc)) return;

            // Spacebar toggles Autopilot pause (only when not typing in any naming popup)
            if (!IsTypingText(tm, dc) && Input.GetKeyDown(KeyCode.Space))
            {
                Paused = !Paused;
                _nextActionTime = Time.unscaledTime + 0.12f;
                AutopilotHUD.UpdateVisibility(dc);
                return;
            }
            if (Paused) return;

            EnsureNonNullCoroutine(mb);

            // Handle in-flight async Draw() safely before advancing state machine
            if (_awaitingDraw)
            {
                bool drawSettled = !dc.nextTurn || !mb.nationSelected || dc.isUniting ||
                    (dc.turnCount > _drawStartTurn && (dc.cardName == "Nothing" || dc.cardName == "New Leader" || dc.cardName == "Settle Tribe" || dc.cardName == "Diverge Origin" || dc.cardName.StartsWith("Age of ", StringComparison.Ordinal)));
                if (drawSettled || Time.unscaledTime >= _drawDeadline)
                {
                    _awaitingDraw = false;
                }
                else
                {
                    return;
                }
            }

            if (Time.unscaledTime < _nextActionTime) return;

            try
            {
                // 1. Initial nation creation at start of new game
                if (!dc.isCreated)
                {
                    if (dc.NewNationInput != null && dc.NewNationInput.activeInHierarchy)
                    {
                        dc.ranNatCol();
                        dc.randName();
                        dc.NewNation();
                        EnsureNonNullCoroutine(mb);
                        _frontier.Clear();
                        _frontierSet.Clear();
                        _activePaintNation = -1;
                        _nextActionTime = Time.unscaledTime + PhaseDelay();
                        return;
                    }
                    if (mb.colorPower > 0f && HasLivingNation(tm))
                    {
                        StepPaint(tm, mb, dc, false);
                        return;
                    }
                }

                // 2. Fort naming popup opened after BuildFortress
                if (tm.nameCity != null && tm.nameCity.activeInHierarchy)
                {
                    tm.randomTown();
                    tm.NameCity();
                    SwitchToIdleCoroutine(mb);
                    dc.nextTurn = true;
                    mb.nationSelected = false;
                    mb.selectedNation = 0;
                    _nextActionTime = Time.unscaledTime + PhaseDelay();
                    return;
                }

                // 3. New nation / tribe / split naming popup
                if (dc.NewNationInput != null && dc.NewNationInput.activeInHierarchy)
                {
                    dc.ranNatCol();
                    dc.randName();
                    dc.NewNation();
                    EnsureNonNullCoroutine(mb);
                    _frontier.Clear();
                    _frontierSet.Clear();
                    _activePaintNation = -1;
                    _nextActionTime = Time.unscaledTime + PhaseDelay();
                    return;
                }

                // 4. New faith naming popup
                if (dc.NewFaithInput != null && dc.NewFaithInput.activeInHierarchy)
                {
                    dc.ranFaithCol();
                    dc.randFaith();
                    dc.NewFaith();
                    _nextActionTime = Time.unscaledTime + PhaseDelay();
                    return;
                }

                // 5. Active painting / splitting / disaster
                if (!dc.nextTurn && mb.colorPower > 0f)
                {
                    if (mb.inDisaster)
                    {
                        StepDisaster(tm, mb, dc);
                        return;
                    }
                    if (dc.isSplitting)
                    {
                        StepSplit(tm, mb, dc);
                        return;
                    }
                    StepPaint(tm, mb, dc, true);
                    return;
                }

                // 6. Build Fort waiting for click
                if (!dc.nextTurn && dc.cardName == "Build Castle" && mb.nationSelected)
                {
                    ResolveBuildFort(tm, mb, dc);
                    return;
                }

                // 7. Union / Adopt Faith / Spread Faith waiting for target click (note: game keeps dc.nextTurn == true!)
                if (dc.isUniting)
                {
                    ResolveUnitingOrFaith(tm, mb, dc);
                    return;
                }

                // 8. Select Nation phase
                if (dc.nextTurn && !mb.nationSelected && !dc.isUniting)
                {
                    if (TryTriggerEmpireSeparatism(tm, mb, dc))
                    {
                        _nextActionTime = Time.unscaledTime + PhaseDelay();
                        return;
                    }
                    TrySeedEmergingTribeOrState(tm, dc);
                    TryManageAlliances(tm, dc);
                    Nations pick = PickStrategicNation(tm);
                    if (pick == null)
                    {
                        dc.addNation();
                        _nextActionTime = Time.unscaledTime + PhaseDelay();
                        return;
                    }
                    mb.pickedNation = pick.ID;
                    mb.selectNation();
                    EnsureNonNullCoroutine(mb);
                    _frontier.Clear();
                    _frontierSet.Clear();
                    _activePaintNation = -1;
                    _nextActionTime = Time.unscaledTime + PhaseDelay();
                    return;
                }

                // 9. Draw Card phase
                if (dc.nextTurn && mb.nationSelected)
                {
                    EnsureNonNullCoroutine(mb);
                    _awaitingDraw = true;
                    _drawStartTurn = dc.turnCount;
                    _drawDeadline = Time.unscaledTime + 1.5f;
                    InAiDraw = true;
                    try
                    {
                        dc.Draw();
                    }
                    finally
                    {
                        InAiDraw = false;
                    }
                    _nextActionTime = Time.unscaledTime + PhaseDelay();
                    return;
                }

                // 10. Safety fallback if stuck with !nextTurn & 0 colorPower
                if (!dc.nextTurn && mb.colorPower <= 0f && !dc.isUniting)
                {
                    FinishBrushTurn(tm, mb, dc);
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("HistoryAutopilot tick recovered: " + ex.Message);
                _awaitingDraw = false;
                _nextActionTime = Time.unscaledTime + 0.5f;
            }
        }

        private static bool IsTypingText(TilemapManager tm, drawCard dc)
        {
            if (dc.NewNationInput != null && dc.NewNationInput.activeInHierarchy) return true;
            if (dc.NewFaithInput != null && dc.NewFaithInput.activeInHierarchy) return true;
            if (tm.nameCity != null && tm.nameCity.activeInHierarchy) return true;
            if (tm.esc != null)
            {
                if (tm.esc.isSaving || tm.esc.isTyping || tm.esc.isRenaming || tm.esc.isLeadering ||
                    tm.esc.isCreating || tm.esc.isCitying || tm.esc.isFaithing || tm.esc.isReFaithing || tm.esc.isReOrigining)
                {
                    return true;
                }
            }
            return false;
        }

        private static bool IsAnyModalOpen(TilemapManager tm, drawCard dc)
        {
            if (tm.esc != null)
            {
                if (tm.esc.exitMenu != null && tm.esc.exitMenu.activeInHierarchy) return true;
                if (tm.esc.saveMenu != null && tm.esc.saveMenu.activeInHierarchy) return true;
                if (tm.esc.loadMenu != null && tm.esc.loadMenu.activeInHierarchy) return true;
                if (tm.esc.weightMenu != null && tm.esc.weightMenu.activeInHierarchy) return true;
                if (tm.esc.settingsMenu != null && tm.esc.settingsMenu.activeInHierarchy) return true;
                if (tm.esc.sceneMenu != null && tm.esc.sceneMenu.activeInHierarchy) return true;
                if (tm.esc.aysDesk != null && tm.esc.aysDesk.activeInHierarchy) return true;
                if (tm.esc.aysMain != null && tm.esc.aysMain.activeInHierarchy) return true;
            }
            if (dc.deadList != null && dc.deadList.activeInHierarchy) return true;
            if (dc.deadFaithList != null && dc.deadFaithList.activeInHierarchy) return true;
            if (dc.ays != null && dc.ays.activeInHierarchy) return true;
            return false;
        }

        private static bool HasLivingNation(TilemapManager tm)
        {
            if (tm.nations == null) return false;
            for (int i = 0; i < tm.nations.Count; i++)
            {
                if (tm.nations[i] != null && tm.nations[i].ID > 0 && !tm.nations[i].isDead) return true;
            }
            return false;
        }

        private static Nations PickStrategicNation(TilemapManager tm)
        {
            if (tm.nations == null || tm.nationTiles == null) return null;
            _aliveTmp.Clear();
            _weightsTmp.Clear();
            float totalW = 0f;

            for (int i = 0; i < tm.nations.Count; i++)
            {
                Nations n = tm.nations[i];
                if (n == null || n.ID <= 0 || n.isDead) continue;
                HashSet<Vector3Int> tiles;
                if (!tm.nationTiles.TryGetValue(n.ID, out tiles) || tiles == null || tiles.Count == 0) continue;

                float w = 1.0f;
                // Countries actively locked in war act sooner so wars play out decisively
                if (_atWarNations.Contains(n.ID)) w += 1.2f;
                // Aggressive/expansionist rulers take initiative more frequently
                if (n.leaderTrait == "Conqueror" || n.leaderTrait == "Expansionist" || n.leaderTrait == "The Great") w += 0.45f;
                // Newly settled/small frontiers expand organically into empty lands
                if (_cachedUnclaimedRatio > 0.25f && tiles.Count >= 10 && tiles.Count < 260) w += 1.0f;
                if (_cachedUnclaimedRatio > 0.45f && tiles.Count < 120) w += 1.25f;
                // Keep early giants from hogging turns while many smaller states are still emerging
                if ((EraManager.ActivePreset == EraPresetId.Early || _cachedUnclaimedRatio > 0.50f) && tiles.Count > 450) w *= 0.35f;
                // Healthy neighbors mobilize when weakened states exist nearby
                if (_weaknessCache.Count > 0 && !_weaknessCache.ContainsKey(n.ID)) w += 0.45f;

                _aliveTmp.Add(n);
                _weightsTmp.Add(w);
                totalW += w;
            }
            if (_aliveTmp.Count == 0) return null;

            float roll = UnityEngine.Random.Range(0f, totalW);
            float acc = 0f;
            for (int i = 0; i < _aliveTmp.Count; i++)
            {
                acc += _weightsTmp[i];
                if (roll < acc) return _aliveTmp[i];
            }
            return _aliveTmp[_aliveTmp.Count - 1];
        }

        private static void FinishBrushTurn(TilemapManager tm, mouseBrush mb, drawCard dc)
        {
            mb.colorPower = 0f;
            mb.tribal = false;
            SwitchToIdleCoroutine(mb);
            mb.inDisaster = false;
            dc.isSplitting = false;
            dc.checkDeadNations();
            dc.checkDeadFaiths();
            dc.nextTurn = true;
            mb.nationSelected = false;
            mb.selectedNation = 0;
            MapLabels.MarkDirty(false);
            _frontier.Clear();
            _frontierSet.Clear();
            _activePaintNation = -1;
            _hasLastPainted = false;
            _nextActionTime = Time.unscaledTime + PhaseDelay();
        }

        private delegate float DrawPriceDelegate(mouseBrush mb, TileData td, Nations nation);
        private static readonly MethodInfo DrawPriceMethod = AccessTools.Method(typeof(mouseBrush), "DrawPrice", new Type[] { typeof(TileData), typeof(Nations) });
        private static readonly DrawPriceDelegate _fastDrawPrice = CreateDrawPriceDelegate();

        private static DrawPriceDelegate CreateDrawPriceDelegate()
        {
            if (DrawPriceMethod == null) return null;
            try
            {
                return (DrawPriceDelegate)Delegate.CreateDelegate(typeof(DrawPriceDelegate), DrawPriceMethod);
            }
            catch
            {
                return null;
            }
        }

        private static float GetDrawPrice(mouseBrush mb, TileData td, Nations nation)
        {
            if (mb == null || td == null || nation == null) return 1f;
            if (_fastDrawPrice != null)
            {
                float p = _fastDrawPrice(mb, td, nation);
                return p > 0.5f ? p : 0.5f;
            }
            if (DrawPriceMethod != null)
            {
                try
                {
                    object res = DrawPriceMethod.Invoke(mb, new object[] { td, nation });
                    if (res is float) return Mathf.Max(0.5f, (float)res);
                }
                catch { }
            }
            return 1f;
        }

        private static float MigrationBonus(string cardName, float normalPower)
        {
            if (cardName == "Small Expand") return Mathf.Max(2f, normalPower * 0.15f);
            if (cardName == "Medium Expand") return Mathf.Max(3f, normalPower * 0.25f);
            return Mathf.Max(5f, normalPower * 0.35f);
        }

        private static readonly List<Vector3Int> _migCellsTmp = new List<Vector3Int>(128);

        private static List<Vector3Int> PickEdgeMigrationTiles(HashSet<Vector3Int> myTiles, int toErase)
        {
            _migCellsTmp.Clear();
            if (myTiles == null || myTiles.Count == 0 || toErase <= 0) return _migCellsTmp;

            double sumX = 0, sumY = 0;
            foreach (Vector3Int c in myTiles)
            {
                _migCellsTmp.Add(c);
                sumX += c.x;
                sumY += c.y;
                if (_migCellsTmp.Count >= 256) break;
            }
            int n = _migCellsTmp.Count;
            double cx = sumX / n;
            double cy = sumY / n;

            Vector3Int farCell = _migCellsTmp[0];
            double maxD = -1.0;
            for (int i = 0; i < n; i++)
            {
                double dx = _migCellsTmp[i].x - cx;
                double dy = _migCellsTmp[i].y - cy;
                double d = dx * dx + dy * dy;
                if (d > maxD) { maxD = d; farCell = _migCellsTmp[i]; }
            }

            _migCellsTmp.Sort(delegate(Vector3Int a, Vector3Int b)
            {
                int da = (a.x - farCell.x) * (a.x - farCell.x) + (a.y - farCell.y) * (a.y - farCell.y);
                int db = (b.x - farCell.x) * (b.x - farCell.x) + (b.y - farCell.y) * (b.y - farCell.y);
                return da.CompareTo(db);
            });

            if (_migCellsTmp.Count > toErase)
            {
                _migCellsTmp.RemoveRange(toErase, _migCellsTmp.Count - toErase);
            }
            return _migCellsTmp;
        }

        private static void UpdateManualMigration(TilemapManager tm, mouseBrush mb, drawCard dc)
        {
            if (tm == null || mb == null || dc == null) return;
            if (mb.tribal && !_inManualMigration && mb.nationSelected)
            {
                HashSet<Vector3Int> ts;
                int cnt = (tm.nationTiles != null && tm.nationTiles.TryGetValue(mb.selectedNation, out ts) && ts != null) ? ts.Count : 0;
                if (cnt > 4)
                {
                    _inManualMigration = true;
                    _migNationId = mb.selectedNation;
                    _migStartTiles = cnt;
                    _migCard = dc.cardName;

                    float cap = Mathf.Clamp(Mathf.Min(cnt * 0.36f, 24f), 2f, 24f);
                    if (mb.colorPower > cap)
                    {
                        mb.colorPower = cap;
                        mb.maxPower = cap;
                    }
                }
            }
            else if (_inManualMigration)
            {
                if (!mb.nationSelected || mb.selectedNation != _migNationId || dc.nextTurn)
                {
                    _inManualMigration = false;
                    return;
                }
                if (!mb.tribal)
                {
                    HashSet<Vector3Int> ts;
                    int cur = (tm.nationTiles != null && tm.nationTiles.TryGetValue(_migNationId, out ts) && ts != null) ? ts.Count : 0;
                    int erased = Mathf.Clamp(_migStartTiles - cur, 0, 32);
                    mb.colorPower = erased + MigrationBonus(_migCard, mb.normalPower);
                    if (mb.colorPower > mb.maxPower) mb.maxPower = mb.colorPower;
                    _inManualMigration = false;
                }
            }
        }

        private static void StepPaint(TilemapManager tm, mouseBrush mb, drawCard dc, bool normalTurn)
        {
            int targetId = mb.selectedNation;
            Nations nation = mb.GetNationByID(targetId);
            if (nation == null || nation.ID <= 0)
            {
                FinishBrushTurn(tm, mb, dc);
                return;
            }

            // Stop vanilla mouse-following colorBrush coroutine cleanly while AI paints
            SwitchToIdleCoroutine(mb);

            // Scale expand reach proportionally on large sparsely populated maps once per draw, but cap Early Era growth
            if (normalTurn && !mb.tribal && _boostedForTurn != dc.turnCount)
            {
                _boostedForTurn = dc.turnCount;
                string cn = dc != null && dc.cardName != null ? dc.cardName : "";
                bool isExpand = cn == "Large Expand" || cn == "Medium Expand" || cn == "Small Expand" ||
                                cn == "GREAT EXPAND" || cn == "LARGE EXPAND" || cn == "MEDIUM EXPAND" || cn == "SMALL EXPAND";
                if (isExpand)
                {
                    bool inEarly = EraManager.ActivePreset == EraPresetId.Early || dc.turnCount < 50;
                    if (inEarly)
                    {
                        // Early era should build many small/medium kingdoms rather than 2000-tile blobs in 1 turn
                        float earlyCap = dc.turnCount < 25 ? 260f : 420f;
                        if (mb.colorPower > earlyCap) mb.colorPower = earlyCap;
                    }
                    else if (_cachedUnclaimedRatio > 0.22f)
                    {
                        int landEst = _estimatedLandTiles > 0 ? _estimatedLandTiles : tm.tileDataDict.Count;
                        if (landEst > 12000)
                        {
                            float sizeScale = Mathf.Clamp(landEst / 22000f, 1.0f, 2.4f);
                            float emptyT = Mathf.Clamp01((_cachedUnclaimedRatio - 0.18f) / 0.55f);
                            float mult = Mathf.Lerp(1.0f, sizeScale, emptyT);
                            mb.colorPower *= mult;
                        }
                    }
                }
            }

            HashSet<Vector3Int> myTiles;
            tm.nationTiles.TryGetValue(targetId, out myTiles);

            // Handle tribal migration phase cleanly before redrawing forward (compact rear trim + fair tile replacement)
            if (normalTurn && mb.tribal && myTiles != null && myTiles.Count > 4)
            {
                int keep = Math.Max(4, Mathf.CeilToInt(myTiles.Count * 0.62f));
                int rawErase = Math.Max(2, Mathf.RoundToInt(mb.colorPower * 0.55f));
                int toErase = Math.Min(myTiles.Count - keep, Math.Min(24, rawErase));

                List<Vector3Int> eraseList = PickEdgeMigrationTiles(myTiles, toErase);
                for (int i = 0; i < eraseList.Count; i++)
                {
                    tm.SetTile(eraseList[i], 0, 0, 0, 0);
                }
                mb.tribal = false;
                mb.colorPower = eraseList.Count + MigrationBonus(dc != null ? dc.cardName : "", mb.normalPower);
                _frontier.Clear();
                _frontierSet.Clear();
                _activePaintNation = -1;
                _hasLastPainted = false;
                tm.nationTiles.TryGetValue(targetId, out myTiles);
            }
            else if (mb.tribal)
            {
                mb.tribal = false;
            }

            // Seed if brand-new nation/tribe or wiped migration
            if (myTiles == null || myTiles.Count == 0)
            {
                Vector3Int seed;
                if (!TryFindSeedTile(tm, true, out seed) && !TryFindSeedTile(tm, false, out seed))
                {
                    FinishBrushTurn(tm, mb, dc);
                    return;
                }
                tm.SetTile(seed, nation.ID, nation.origin, nation.faith, nation.group);
                mb.colorPower -= 1f;
                _activePaintNation = targetId;
                _lastPaintedCell = seed;
                _hasLastPainted = true;
                AddNeighborsToFrontier(tm, seed);
            }
            else if (_activePaintNation != targetId || _frontier.Count == 0)
            {
                RebuildFrontierFromNation(tm, myTiles, targetId);
                if (_frontier.Count == 0)
                {
                    TryEnqueueMaritimeCrossing(tm, myTiles, targetId);
                }
                _activePaintNation = targetId;
            }

            int myCount = myTiles != null ? myTiles.Count : 1;
            int budget = TilesPerTick(mb.colorPower);
            int painted = 0;
            while (mb.colorPower > 0f && painted < budget && _frontier.Count > 0)
            {
                int pickIdx = PickBestFrontierIndex(tm, mb, dc, nation, targetId, myCount, false);
                if (pickIdx < 0) break;

                Vector3Int cell = _frontier[pickIdx];
                RemoveFrontierAt(pickIdx);

                TileData td;
                if (!tm.tilemap.HasTile(cell)) continue;
                if (!tm.tileDataDict.TryGetValue(cell, out td)) continue;
                if (td.kingdomIndex == targetId || td.isProtected) continue;

                float cost = GetDrawPrice(mb, td, nation);
                if (td.kingdomIndex <= 0 && _cachedUnclaimedRatio > 0.18f)
                {
                    // Colonizing uninhabited plains/forests scales cleanly on large empty maps without weakening city/border war defenses
                    float cap = _cachedUnclaimedRatio > 0.45f ? 1.05f : 1.35f;
                    if (cost > cap) cost = cap;
                }
                else if (td.CityIndex && td.kingdomIndex > 0)
                {
                    cost *= IsCapitalCell(tm, td.kingdomIndex, cell) ? 1.85f : 1.45f; // capitals & cities hold out longer in sieges
                }
                mb.colorPower -= cost;
                tm.SetTile(cell, nation.ID, nation.origin, nation.faith, nation.group);
                _lastPaintedCell = cell;
                _hasLastPainted = true;
                AddNeighborsToFrontier(tm, cell);
                painted++;
            }

            if (mb.colorPower <= 0f || _frontier.Count == 0 || painted == 0)
            {
                if (!normalTurn) dc.isCreated = true;
                FinishBrushTurn(tm, mb, dc);
            }
        }

        private static void StepSplit(TilemapManager tm, mouseBrush mb, drawCard dc)
        {
            int parentId = mb.selectedNation;
            int childId = mb.splitNation;
            Nations child = mb.GetNationByID(childId);
            if (child == null || child.ID <= 0)
            {
                FinishBrushTurn(tm, mb, dc);
                return;
            }

            SwitchToIdleCoroutine(mb);
            _crisisTurn[parentId] = dc.turnCount;

            HashSet<Vector3Int> parentTiles;
            if (!tm.nationTiles.TryGetValue(parentId, out parentTiles) || parentTiles == null || parentTiles.Count == 0)
            {
                FinishBrushTurn(tm, mb, dc);
                return;
            }

            HashSet<Vector3Int> childTiles;
            tm.nationTiles.TryGetValue(childId, out childTiles);
            if (childTiles == null || childTiles.Count == 0)
            {
                Vector3Int seed = default(Vector3Int);
                bool found = false;
                foreach (Vector3Int c in parentTiles)
                {
                    if (!found) { seed = c; found = true; }
                    for (int d = 0; d < 4; d++)
                    {
                        TileData ntd;
                        if (!tm.tileDataDict.TryGetValue(c + _dirs[d], out ntd) || ntd.kingdomIndex != parentId)
                        {
                            seed = c;
                            found = true;
                            break;
                        }
                    }
                    if (found && UnityEngine.Random.value < 0.08f) break;
                }
                if (!found)
                {
                    FinishBrushTurn(tm, mb, dc);
                    return;
                }
                tm.SetTile(seed, child.ID, child.origin, child.faith, child.group);
                mb.colorPower -= 1f;
                _activePaintNation = childId;
                _frontier.Clear();
                _frontierSet.Clear();
                AddNeighborsToFrontier(tm, seed);
            }
            else if (_activePaintNation != childId || _frontier.Count == 0)
            {
                RebuildFrontierFromNation(tm, childTiles, childId);
                _activePaintNation = childId;
            }

            int budget = TilesPerTick(mb.colorPower);
            int painted = 0;
            while (mb.colorPower > 0f && painted < budget && _frontier.Count > 0)
            {
                int pickIdx = PickBestFrontierIndex(tm, mb, dc, child, childId, childTiles != null ? childTiles.Count : 1, true, parentId);
                if (pickIdx < 0) break;

                Vector3Int cell = _frontier[pickIdx];
                RemoveFrontierAt(pickIdx);

                TileData td;
                if (!tm.tileDataDict.TryGetValue(cell, out td)) continue;
                if (td.kingdomIndex != parentId) continue;

                mb.colorPower -= 1f;
                tm.SetTile(cell, child.ID, child.origin, child.faith, child.group);
                AddNeighborsToFrontier(tm, cell);
                painted++;
            }

            if (mb.colorPower <= 0f || _frontier.Count == 0 || painted == 0)
            {
                FinishBrushTurn(tm, mb, dc);
            }
        }

        private static void StepDisaster(TilemapManager tm, mouseBrush mb, drawCard dc)
        {
            SwitchToIdleCoroutine(mb);
            if (_frontier.Count == 0)
            {
                Nations victim = PickStrategicNation(tm);
                if (victim == null)
                {
                    FinishBrushTurn(tm, mb, dc);
                    return;
                }
                _crisisTurn[victim.ID] = dc.turnCount;
                HashSet<Vector3Int> vtiles = tm.nationTiles[victim.ID];
                Vector3Int seed = default(Vector3Int);
                int stopAt = UnityEngine.Random.Range(0, vtiles.Count);
                int idx = 0;
                foreach (Vector3Int c in vtiles)
                {
                    if (idx++ == stopAt) { seed = c; break; }
                }
                _frontier.Add(seed);
                _frontierSet.Add(seed);
            }

            int budget = TilesPerTick(mb.colorPower);
            int erased = 0;
            while (mb.colorPower > 0f && erased < budget && _frontier.Count > 0)
            {
                int pickIdx = UnityEngine.Random.Range(0, Math.Min(_frontier.Count, 12));
                Vector3Int cell = _frontier[pickIdx];
                RemoveFrontierAt(pickIdx);

                TileData td;
                if (!tm.tileDataDict.TryGetValue(cell, out td) || td.kingdomIndex <= 0) continue;

                tm.SetTile(cell, 0, 0, 0, 0);
                mb.colorPower -= 1f;
                AddNeighborsToFrontier(tm, cell);
                erased++;
            }

            if (mb.colorPower <= 0f || _frontier.Count == 0 || erased == 0)
            {
                FinishBrushTurn(tm, mb, dc);
            }
        }

        private static void ResolveBuildFort(TilemapManager tm, mouseBrush mb, drawCard dc)
        {
            int myId = mb.selectedNation;
            HashSet<Vector3Int> tiles;
            if (tm.nationTiles.TryGetValue(myId, out tiles) && tiles != null && tiles.Count > 0)
            {
                // Smart fort placement: prioritize border tiles adjacent to active war enemies or rival nations
                Vector3Int bestPos = default(Vector3Int);
                float bestScore = float.MinValue;
                int step = Math.Max(1, tiles.Count / 160);
                int idx = 0;
                foreach (Vector3Int c in tiles)
                {
                    if ((idx++ % step) != 0) continue;
                    TileData myTd;
                    if (!tm.tileDataDict.TryGetValue(c, out myTd) || myTd.isProtected) continue;

                    float score = UnityEngine.Random.Range(0f, 0.25f);
                    for (int d = 0; d < 4; d++)
                    {
                        TileData nb;
                        if (tm.tileDataDict.TryGetValue(c + _dirs[d], out nb) && nb.kingdomIndex > 0 && nb.kingdomIndex != myId)
                        {
                            score += AreAtWar(myId, nb.kingdomIndex) ? 5.0f : 1.5f;
                        }
                    }
                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestPos = c;
                    }
                }

                SwitchToIdleCoroutine(mb);
                tm.BuildFortress(bestPos);
                if (tm.nameCity != null && tm.nameCity.activeInHierarchy)
                {
                    tm.randomTown();
                    tm.NameCity();
                }
            }
            SwitchToIdleCoroutine(mb);
            dc.nextTurn = true;
            mb.nationSelected = false;
            mb.selectedNation = 0;
            _nextActionTime = Time.unscaledTime + PhaseDelay();
        }

        private static void CleanupUniteState(TilemapManager tm, mouseBrush mb, drawCard dc)
        {
            if (mb.uniteButton != null) mb.uniteButton.SetActive(false);
            if (mb.faithButton != null) mb.faithButton.SetActive(false);
            if (mb.spreadButton != null) mb.spreadButton.SetActive(false);
            if (mb.selectButton != null) mb.selectButton.SetActive(true);
            if (mb.inspectorObject != null) mb.inspectorObject.SetActive(false);

            SwitchToIdleCoroutine(mb);
            dc.isUniting = false;
            dc.checkDeadNations();
            dc.checkDeadFaiths();
            dc.nextTurn = true;
            mb.nationSelected = false;
            mb.selectedNation = 0;

            if (tm.modeText != null && tm.modeText.text != "Political Mode" && tm.modeText.text != "Политический режим")
            {
                tm.switchPolitical();
            }
            MapLabels.MarkDirty(true);
            _nextActionTime = Time.unscaledTime + PhaseDelay();
        }

        private static void ResolveUnitingOrFaith(TilemapManager tm, mouseBrush mb, drawCard dc)
        {
            Nations cur = mb.GetNationByID(mb.selectedNation);
            if (cur == null)
            {
                CleanupUniteState(tm, mb, dc);
                return;
            }

            if (dc.cardName == "Union")
            {
                Nations target = PickDiplomaticTarget(tm, cur, -1, true);
                if (target != null)
                {
                    _diplomacy.Remove(PairKey(cur.ID, target.ID));
                    mb.pickedNation = target.ID;
                    mb.pickedFaith = target.faith;
                    mb.unitingOrigin = cur.origin;
                    mb.unitingFaith = cur.faith;
                    mb.unitingGroup = cur.group;
                    mb.uniteNations();
                }
            }
            else if (dc.cardName == "Adopt Religion")
            {
                if (cur.leaderTrait == "Zealous")
                {
                    Nations target = PickDiplomaticTarget(tm, cur, cur.faith, false);
                    if (target != null)
                    {
                        mb.selectedFaith = cur.faith;
                        mb.pickedNation = target.ID;
                        mb.pickedFaith = target.faith;
                        mb.spreadFaith();
                    }
                }
                else if (tm.faiths != null)
                {
                    List<Faiths> candidates = new List<Faiths>();
                    for (int i = 0; i < tm.faiths.Count; i++)
                    {
                        Faiths f = tm.faiths[i];
                        if (f != null && f.ID > 0 && !f.isDead && f.ID != cur.faith)
                            candidates.Add(f);
                    }
                    if (candidates.Count > 0)
                    {
                        Faiths chosen = candidates[UnityEngine.Random.Range(0, candidates.Count)];
                        mb.selectedFaith = cur.faith;
                        mb.pickedNation = cur.ID;
                        mb.pickedFaith = chosen.ID;
                        mb.adoptFaith();
                    }
                }
            }

            CleanupUniteState(tm, mb, dc);
        }

        private static Nations PickDiplomaticTarget(TilemapManager tm, Nations cur, int excludeFaith, bool forUnion)
        {
            HashSet<Vector3Int> myTiles;
            HashSet<int> neighborIds = new HashSet<int>();
            if (tm.nationTiles.TryGetValue(cur.ID, out myTiles) && myTiles != null)
            {
                int step = Math.Max(1, myTiles.Count / 250);
                int idx = 0;
                foreach (Vector3Int c in myTiles)
                {
                    if ((idx++ % step) != 0) continue;
                    for (int d = 0; d < 4; d++)
                    {
                        TileData td;
                        if (tm.tileDataDict.TryGetValue(c + _dirs[d], out td) && td.kingdomIndex > 0 && td.kingdomIndex != cur.ID)
                        {
                            neighborIds.Add(td.kingdomIndex);
                        }
                    }
                }
            }

            Nations best = null;
            float bestScore = float.MinValue;
            if (tm.nations != null)
            {
                for (int i = 0; i < tm.nations.Count; i++)
                {
                    Nations n = tm.nations[i];
                    if (n == null || n.ID <= 0 || n.isDead || n.ID == cur.ID) continue;
                    if (excludeFaith >= 0 && n.faith == excludeFaith) continue;
                    HashSet<Vector3Int> t;
                    if (!tm.nationTiles.TryGetValue(n.ID, out t) || t == null || t.Count == 0) continue;

                    float score = UnityEngine.Random.Range(0f, 0.4f);
                    if (neighborIds.Contains(n.ID)) score += 3.0f;

                    bool atWar = AreAtWar(cur.ID, n.ID);
                    if (forUnion)
                    {
                        // Unions naturally align friendly/same-faith/same-origin neighbors rather than sworn war enemies
                        if (atWar) score -= 4.0f;
                        if (n.faith > 0 && n.faith == cur.faith) score += 2.0f;
                        if (n.origin > 0 && n.origin == cur.origin) score += 1.5f;
                    }
                    else
                    {
                        // Spread faith targets hostile or bordering heretic states
                        if (atWar) score += 1.5f;
                        if (n.faith != cur.faith) score += 1.5f;
                    }

                    if (score > bestScore)
                    {
                        bestScore = score;
                        best = n;
                    }
                }
            }
            return best;
        }

        private static bool IsLandTile(TilemapManager tm, Vector3Int pos)
        {
            if (tm == null || tm.tilemap == null || tm.tileDataDict == null) return false;
            bool cached;
            if (_landCache.TryGetValue(pos, out cached)) return cached;
            bool res = tm.tileDataDict.ContainsKey(pos) && tm.tilemap.HasTile(pos);
            _landCache[pos] = res;
            return res;
        }

        private static int CountWaterEdges(TilemapManager tm, Vector3Int pos)
        {
            if (tm == null || tm.tilemap == null) return 0;
            int w = 0;
            for (int d = 0; d < 4; d++)
            {
                if (!IsLandTile(tm, pos + _dirs[d])) w++;
            }
            return w;
        }

        private static bool TryFindSeedTile(TilemapManager tm, bool preferUnclaimed, out Vector3Int seed)
        {
            seed = default(Vector3Int);
            if (tm.tileDataDict == null || tm.tileDataDict.Count == 0 || tm.tilemap == null) return false;

            // Collect sample territory anchors from living nations without allocating new Lists
            _seedAnchorsTmp.Clear();
            int livingNations = 0;
            if (tm.nations != null && tm.nationTiles != null)
            {
                for (int i = 0; i < tm.nations.Count; i++)
                {
                    Nations n = tm.nations[i];
                    if (n == null || n.ID <= 0 || n.isDead) continue;
                    HashSet<Vector3Int> nt;
                    if (!tm.nationTiles.TryGetValue(n.ID, out nt) || nt == null || nt.Count == 0) continue;
                    livingNations++;
                    int nStep = Math.Max(1, nt.Count / 6);
                    int ni = 0;
                    foreach (Vector3Int p in nt)
                    {
                        if ((ni++ % nStep) == 0)
                        {
                            _seedAnchorsTmp.Add(p);
                            if (_seedAnchorsTmp.Count >= 160) break;
                        }
                    }
                    if (_seedAnchorsTmp.Count >= 160) break;
                }
            }

            float mapScale = Math.Max(80f, Math.Max(tm.mapWidth, tm.mapHeight));
            float tooCloseDist = Mathf.Max(8f, mapScale * 0.036f);
            float comfortDist = Mathf.Max(18f, mapScale * 0.10f);
            float wideOpenDist = Mathf.Max(38f, mapScale * 0.21f);
            bool favorSpread = livingNations < 38 || _cachedUnclaimedRatio > 0.35f;

            int total = tm.tileDataDict.Count;
            int step = Math.Max(1, total / 900);
            int idx = 0;

            Vector3Int bestPos = default(Vector3Int);
            float bestScore = float.MinValue;
            Vector3Int fallbackPos = default(Vector3Int);
            bool hasFallback = false;

            foreach (KeyValuePair<Vector3Int, TileData> kv in tm.tileDataDict)
            {
                if ((idx++ % step) != 0) continue;
                Vector3Int pos = kv.Key;
                TileData td = kv.Value;

                if (td == null || td.isProtected || td.terrainIndex == 3) continue;
                if (preferUnclaimed && td.kingdomIndex != 0) continue;
                if (!IsLandTile(tm, pos)) continue;

                if (!hasFallback)
                {
                    fallbackPos = pos;
                    hasFallback = true;
                }

                int waterEdges = CountWaterEdges(tm, pos);
                int landNeighbors = 4 - waterEdges;
                if (landNeighbors == 0) continue;

                float score = UnityEngine.Random.Range(0f, 1.8f);
                if (waterEdges == 1 || waterEdges == 2) score += 2.6f;
                else if (waterEdges == 3) score += 0.4f;

                if (td.terrainIndex == 0) score += 2.1f;
                else if (td.terrainIndex == 6 || td.terrainIndex == 1) score += 1.1f;
                else score -= 1.0f;

                if (_seedAnchorsTmp.Count > 0)
                {
                    float minDistSq = float.MaxValue;
                    for (int a = 0; a < _seedAnchorsTmp.Count; a++)
                    {
                        float dx = pos.x - _seedAnchorsTmp[a].x;
                        float dy = pos.y - _seedAnchorsTmp[a].y;
                        float dSq = dx * dx + dy * dy;
                        if (dSq < minDistSq) minDistSq = dSq;
                    }
                    float minDist = Mathf.Sqrt(minDistSq);

                    if (minDist < tooCloseDist)
                    {
                        score -= 6.5f;
                    }
                    else if (minDist >= wideOpenDist)
                    {
                        score += favorSpread ? 4.2f : 1.5f;
                    }
                    else if (minDist >= comfortDist)
                    {
                        score += 3.2f;
                    }
                    else
                    {
                        score += 1.0f;
                    }
                }

                if (score > bestScore)
                {
                    bestScore = score;
                    bestPos = pos;
                }
            }

            if (bestScore > float.MinValue)
            {
                seed = bestPos;
                return true;
            }
            if (hasFallback)
            {
                seed = fallbackPos;
                return true;
            }
            return false;
        }

        private static void TrySeedEmergingTribeOrState(TilemapManager tm, drawCard dc)
        {
            if (tm == null || dc == null || !dc.isCreated || tm.nations == null || tm.nationTiles == null || tm.tileDataDict == null) return;
            if (_cachedUnclaimedRatio < 0.40f) return;

            int livingCount = 0;
            int maxNationId = 0;
            HashSet<string> usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < tm.nations.Count; i++)
            {
                Nations n = tm.nations[i];
                if (n == null) continue;
                if (n.ID > maxNationId) maxNationId = n.ID;
                if (!string.IsNullOrEmpty(n.name)) usedNames.Add(n.name);
                HashSet<Vector3Int> nt;
                if (!n.isDead && tm.nationTiles.TryGetValue(n.ID, out nt) && nt != null && nt.Count > 0)
                {
                    livingCount++;
                }
            }
            if (livingCount == 0) return;

            int landEst = _estimatedLandTiles > 0 ? _estimatedLandTiles : tm.tileDataDict.Count;
            int targetNations = Mathf.Clamp(Mathf.RoundToInt(landEst / 1150f), 18, 42);
            int minWorldFloor = Mathf.Max(14, Mathf.RoundToInt(targetNations * 0.72f));

            int spawnsThisTurn = 0;
            if (dc.turnCount <= 55 && livingCount < targetNations && _cachedUnclaimedRatio > 0.42f)
            {
                if (dc.turnCount <= 18 && livingCount < Math.Min(targetNations, 28))
                {
                    // Populate the early world quickly with a rich mosaic of tribes & kingdoms across all regions
                    spawnsThisTurn = livingCount < 18 ? 2 : 1;
                }
                else
                {
                    int cooldown = livingCount < Math.Min(targetNations, 30) ? 1 : 2;
                    float chance = livingCount < Math.Min(targetNations, 30) ? 0.80f : 0.45f;
                    if ((dc.turnCount - _lastEmergenceTurn) >= cooldown && UnityEngine.Random.value < chance)
                    {
                        spawnsThisTurn = 1;
                    }
                }
            }
            else if (_cachedUnclaimedRatio > 0.42f && livingCount < minWorldFloor)
            {
                if ((dc.turnCount - _lastEmergenceTurn) >= 3 && UnityEngine.Random.value < 0.35f)
                {
                    spawnsThisTurn = 1;
                }
            }
            if (spawnsThisTurn <= 0) return;

            for (int sp = 0; sp < spawnsThisTurn; sp++)
            {
                Vector3Int seed;
                if (!TryFindSeedTile(tm, true, out seed)) break;
                TileData seedTd;
                if (!tm.tileDataDict.TryGetValue(seed, out seedTd) || seedTd == null || seedTd.kingdomIndex != 0 || seedTd.isProtected || seedTd.terrainIndex == 3) continue;

                int desiredSize = dc.turnCount <= 35
                    ? Mathf.Clamp(Mathf.RoundToInt(landEst / 2400f), 12, 24)
                    : Mathf.Clamp(Mathf.RoundToInt(landEst / 1700f), 16, 36);
                _rebelClusterTmp.Clear();
                _rebelVisitedTmp.Clear();
                _rebelClusterTmp.Add(seed);
                _rebelVisitedTmp.Add(seed);

                int head = 0;
                while (head < _rebelClusterTmp.Count && _rebelClusterTmp.Count < desiredSize)
                {
                    Vector3Int cur = _rebelClusterTmp[head++];
                    for (int d = 0; d < 4; d++)
                    {
                        Vector3Int nb = cur + _dirs[d];
                        if (_rebelVisitedTmp.Contains(nb)) continue;
                        TileData ntd;
                        if (!tm.tileDataDict.TryGetValue(nb, out ntd) || ntd == null || ntd.kingdomIndex != 0 || ntd.isProtected || ntd.terrainIndex == 3 || !IsLandTile(tm, nb)) continue;
                        _rebelVisitedTmp.Add(nb);
                        _rebelClusterTmp.Add(nb);
                        if (_rebelClusterTmp.Count >= desiredSize) break;
                    }
                }
                if (_rebelClusterTmp.Count < 8) continue;

                int newId = ++maxNationId;
                string realmName = null;
                if (dc.randNames != null && dc.randNames.Count > 0)
                {
                    for (int tries = 0; tries < 16; tries++)
                    {
                        string cand = dc.randNames[UnityEngine.Random.Range(0, dc.randNames.Count)];
                        if (!string.IsNullOrEmpty(cand) && !usedNames.Contains(cand)) { realmName = cand; break; }
                    }
                }
                if (string.IsNullOrEmpty(realmName)) realmName = "Tribe-" + newId;
                usedNames.Add(realmName);

                Color col = PoliticalTerrain.PickDistinctNationColor(tm);
                int origId = 1;
                if (tm.origins != null)
                {
                    for (int i = 0; i < tm.origins.Count; i++)
                    {
                        if (tm.origins[i] != null && tm.origins[i].ID >= origId) origId = tm.origins[i].ID + 1;
                    }
                    Origins orig = new Origins();
                    orig.ID = origId;
                    orig.name = realmName;
                    orig.color = col;
                    orig.age = 0;
                    orig.description = "";
                    tm.origins.Add(orig);
                    if (tm.originTiles != null && !tm.originTiles.ContainsKey(origId)) tm.originTiles[origId] = new HashSet<Vector3Int>();
                    if (tm.originTileCounts != null && !tm.originTileCounts.ContainsKey(origId)) tm.originTileCounts[origId] = 0;
                }

                string leader = (dc.leaderName != null && dc.leaderName.Count > 0) ? dc.leaderName[UnityEngine.Random.Range(0, dc.leaderName.Count)] : "Chief";
                leadTrait lt = dc.pickTrait();
                terrainTrait tt = dc.pickTerrain();
                bool spawnAsTribe = dc.turnCount < 55 && EraManager.ActivePreset != EraPresetId.Late && UnityEngine.Random.value < 0.65f;

                Nations realm = new Nations();
                realm.ID = newId;
                realm.name = realmName;
                realm.color = col;
                realm.leaderName = leader;
                realm.leaderTrait = lt != null ? lt.traitName : "Expansionist";
                realm.terrainTrait = tt != null ? tt.traitName : "Flatlander";
                realm.origin = origId;
                realm.faith = 0;
                realm.age = 0;
                realm.group = 0;
                realm.isDead = false;
                realm.isTribe = spawnAsTribe;
                realm.description = "";

                tm.nations.Add(realm);
                if (!tm.nationTiles.ContainsKey(newId)) tm.nationTiles[newId] = new HashSet<Vector3Int>();
                if (!tm.nationTileCounts.ContainsKey(newId)) tm.nationTileCounts[newId] = 0;

                for (int i = 0; i < _rebelClusterTmp.Count; i++)
                {
                    tm.SetTile(_rebelClusterTmp[i], newId, origId, 0, 0);
                }
            }

            _lastEmergenceTurn = dc.turnCount;
            dc.DisplayNations();
            dc.DisplayTribes();
            MapLabels.MarkDirty(true);
        }

        private static readonly string[] AllianceNamesRu = new string[]
        {
            "Северная Лига", "Железный Пакт", "Золотой Союз", "Восточный Блок",
            "Священный Союз", "Западная Коалиция", "Союз Короны", "Степной Пакт",
            "Стальной Альянс", "Великая Антанта", "Южный Пакт", "Лига Свободы"
        };
        private static readonly string[] AllianceNamesEn = new string[]
        {
            "Northern League", "Iron Pact", "Golden Union", "Eastern Bloc",
            "Holy Alliance", "Western Coalition", "Crown Union", "Steppe Pact",
            "Steel Alliance", "Grand Entente", "Southern Pact", "Liberty League"
        };

        private static void AssignNationToGroup(TilemapManager tm, Nations n, Group grp)
        {
            if (tm == null || n == null || grp == null) return;
            int groupId = grp.ID;
            n.group = groupId;
            HashSet<Vector3Int> tiles;
            if (tm.nationTiles != null && tm.nationTiles.TryGetValue(n.ID, out tiles) && tiles != null)
            {
                if (tm.groupTiles != null && !tm.groupTiles.ContainsKey(groupId)) tm.groupTiles[groupId] = new HashSet<Vector3Int>();
                if (tm.groupTileCounts != null && !tm.groupTileCounts.ContainsKey(groupId)) tm.groupTileCounts[groupId] = 0;

                foreach (Vector3Int pos in tiles)
                {
                    TileData td;
                    if (!tm.tileDataDict.TryGetValue(pos, out td) || td == null) continue;
                    int oldG = td.groupIndex;
                    if (oldG == groupId) continue;
                    td.groupIndex = groupId;

                    if (oldG > 0)
                    {
                        HashSet<Vector3Int> oldSet;
                        if (tm.groupTiles != null && tm.groupTiles.TryGetValue(oldG, out oldSet) && oldSet != null) oldSet.Remove(pos);
                        int oc;
                        if (tm.groupTileCounts != null && tm.groupTileCounts.TryGetValue(oldG, out oc) && oc > 0) tm.groupTileCounts[oldG] = oc - 1;
                    }
                    if (tm.groupTiles != null) tm.groupTiles[groupId].Add(pos);
                    if (tm.groupTileCounts != null)
                    {
                        int nc;
                        tm.groupTileCounts.TryGetValue(groupId, out nc);
                        tm.groupTileCounts[groupId] = nc + 1;
                    }
                    if (tm.groupMap != null && tm.groupMap.gameObject.activeInHierarchy)
                    {
                        tm.groupMap.SetColor(pos, grp.color);
                    }
                }
            }
            PoliticalTerrain.MarkRefresh();
            if (tm.brush != null && DisplayGroupsMethod != null)
            {
                try { DisplayGroupsMethod.Invoke(tm.brush, null); } catch { }
            }
            MapLabels.MarkDirty(true);
        }

        private static readonly MethodInfo DisplayGroupsMethod = AccessTools.Method(typeof(mouseBrush), "DisplayGroups");

        private static void TryManageAlliances(TilemapManager tm, drawCard dc)
        {
            if (tm == null || dc == null || !dc.isCreated || tm.nations == null || tm.nationTiles == null || tm.groups == null) return;
            if (dc.turnCount < 38 && EraManager.ActivePreset == EraPresetId.Early) return;
            if ((dc.turnCount - _lastAllianceTurn) < 7) return;
            if (UnityEngine.Random.value > 0.45f) return;

            _aliveTmp.Clear();
            int biggestId = 0;
            int biggestCount = 0;
            for (int i = 0; i < tm.nations.Count; i++)
            {
                Nations n = tm.nations[i];
                if (n == null || n.ID <= 0 || n.isDead || n.isTribe) continue;
                HashSet<Vector3Int> nt;
                if (!tm.nationTiles.TryGetValue(n.ID, out nt) || nt == null || nt.Count < 35) continue;
                _aliveTmp.Add(n);
                if (nt.Count > biggestCount) { biggestCount = nt.Count; biggestId = n.ID; }
            }
            if (_aliveTmp.Count < 6) return;

            // Count living members per group
            Dictionary<int, int> groupSizes = new Dictionary<int, int>();
            int activeGroups = 0;
            for (int i = 0; i < _aliveTmp.Count; i++)
            {
                int g = _aliveTmp[i].group;
                if (g > 0)
                {
                    int c;
                    if (!groupSizes.TryGetValue(g, out c)) activeGroups++;
                    groupSizes[g] = c + 1;
                }
            }

            // Pick a non-allied candidate
            List<Nations> solo = new List<Nations>();
            for (int i = 0; i < _aliveTmp.Count; i++)
            {
                if (_aliveTmp[i].group <= 0) solo.Add(_aliveTmp[i]);
            }
            if (solo.Count == 0) return;

            Nations cand = solo[UnityEngine.Random.Range(0, solo.Count)];
            int candCount = tm.nationTiles[cand.ID].Count;

            Nations bestPartner = null;
            float bestScore = 1.4f;
            for (int i = 0; i < _aliveTmp.Count; i++)
            {
                Nations p = _aliveTmp[i];
                if (p.ID == cand.ID) continue;
                if (AreAtWar(cand.ID, p.ID) || GetHostility(cand.ID, p.ID) >= 1.5f) continue;

                if (p.group > 0)
                {
                    int gs;
                    if (groupSizes.TryGetValue(p.group, out gs) && gs >= 4) continue;
                    bool warWithMember = false;
                    for (int j = 0; j < _aliveTmp.Count; j++)
                    {
                        if (_aliveTmp[j].group == p.group && (AreAtWar(cand.ID, _aliveTmp[j].ID) || GetHostility(cand.ID, _aliveTmp[j].ID) >= 2.0f))
                        {
                            warWithMember = true;
                            break;
                        }
                    }
                    if (warWithMember) continue;
                }
                else if (activeGroups >= 5)
                {
                    continue;
                }

                float sc = UnityEngine.Random.Range(0f, 1.0f);
                if (cand.faith > 0 && cand.faith == p.faith) sc += 2.2f;
                if (cand.origin > 0 && cand.origin == p.origin) sc += 1.0f;
                if (p.group > 0) sc += 0.9f;

                int pCount = tm.nationTiles[p.ID].Count;
                if (biggestId > 0 && biggestId != cand.ID && biggestId != p.ID && biggestCount > candCount * 2 && biggestCount > pCount * 2)
                {
                    sc += 2.4f; // balance-of-power coalition against hegemon
                }
                if (AreAtWar(cand.ID, biggestId) && (AreAtWar(p.ID, biggestId) || GetHostility(p.ID, biggestId) >= 1.2f))
                {
                    sc += 3.2f; // shared wartime enemy
                }

                if (sc > bestScore)
                {
                    bestScore = sc;
                    bestPartner = p;
                }
            }
            if (bestPartner == null) return;

            _lastAllianceTurn = dc.turnCount;

            if (bestPartner.group > 0 && tm.brush != null)
            {
                Group existing = tm.brush.GetGroupByID(bestPartner.group);
                if (existing != null)
                {
                    AssignNationToGroup(tm, cand, existing);
                    WorldChronicle.AddAllianceJoinedEvent(dc.turnCount, existing, cand);
                    return;
                }
            }

            // Create a brand new Alliance (Group)
            int maxG = 0;
            HashSet<string> usedGNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < tm.groups.Count; i++)
            {
                if (tm.groups[i] != null)
                {
                    if (tm.groups[i].ID > maxG) maxG = tm.groups[i].ID;
                    if (!string.IsNullOrEmpty(tm.groups[i].name)) usedGNames.Add(tm.groups[i].name);
                }
            }
            int newGid = maxG + 1;

            string[] pool = Plugin.IsRussian ? AllianceNamesRu : AllianceNamesEn;
            string gName = null;
            int offset = UnityEngine.Random.Range(0, pool.Length);
            for (int k = 0; k < pool.Length; k++)
            {
                string nm = pool[(offset + k) % pool.Length];
                if (!usedGNames.Contains(nm)) { gName = nm; break; }
            }
            if (string.IsNullOrEmpty(gName)) gName = (Plugin.IsRussian ? "Союз #" : "Alliance #") + newGid;

            Group grp = new Group();
            grp.ID = newGid;
            grp.name = gName;
            grp.color = PoliticalTerrain.PickDistinctNationColor(tm);
            grp.age = 0;
            grp.state = 0;
            grp.description = "";
            tm.groups.Add(grp);

            AssignNationToGroup(tm, cand, grp);
            AssignNationToGroup(tm, bestPartner, grp);
            WorldChronicle.AddAllianceFormedEvent(dc.turnCount, grp, cand, bestPartner);
        }

        private static void RebuildFrontierFromNation(TilemapManager tm, HashSet<Vector3Int> myTiles, int targetId)
        {
            _frontier.Clear();
            _frontierSet.Clear();
            _frontierEnemyCounts.Clear();
            if (myTiles == null || myTiles.Count == 0 || tm.tileDataDict == null) return;

            int total = myTiles.Count;
            int step = total > 2200 ? Math.Max(1, total / 1800) : 1;
            int idx = step > 1 ? UnityEngine.Random.Range(0, step) : 0;

            foreach (Vector3Int c in myTiles)
            {
                if (step > 1 && ((idx++ % step) != 0)) continue;

                // Fast inner-tile rejection: skip tiles completely surrounded by own nation without any Tilemap interop
                TileData n0, n1, n2, n3;
                if (tm.tileDataDict.TryGetValue(c + _dirs[0], out n0) && n0.kingdomIndex == targetId &&
                    tm.tileDataDict.TryGetValue(c + _dirs[1], out n1) && n1.kingdomIndex == targetId &&
                    tm.tileDataDict.TryGetValue(c + _dirs[2], out n2) && n2.kingdomIndex == targetId &&
                    tm.tileDataDict.TryGetValue(c + _dirs[3], out n3) && n3.kingdomIndex == targetId)
                {
                    continue;
                }

                TryQueueNeighbors(tm, c, targetId);
                if (_frontier.Count >= 2400) break;
            }
        }

        private static readonly Vector3Int[] _dirs8 = new Vector3Int[]
        {
            new Vector3Int(1, 0, 0), new Vector3Int(-1, 0, 0),
            new Vector3Int(0, 1, 0), new Vector3Int(0, -1, 0),
            new Vector3Int(1, 1, 0), new Vector3Int(1, -1, 0),
            new Vector3Int(-1, 1, 0), new Vector3Int(-1, -1, 0)
        };

        private static void TryEnqueueMaritimeCrossing(TilemapManager tm, HashSet<Vector3Int> myTiles, int targetId)
        {
            if (tm == null || tm.tileDataDict == null || myTiles == null || myTiles.Count == 0) return;
            Vector3Int bestLanding = default(Vector3Int);
            float bestScore = float.MinValue;
            int checkedCoast = 0;
            int step = Math.Max(1, myTiles.Count / 180);
            int idx = 0;

            foreach (Vector3Int c in myTiles)
            {
                if ((idx++ % step) != 0) continue;
                if (CountWaterEdges(tm, c) == 0) continue;
                checkedCoast++;

                for (int d = 0; d < 8; d++)
                {
                    Vector3Int dir = _dirs8[d];
                    for (int jump = 4; jump <= 15; jump++)
                    {
                        Vector3Int landing = c + dir * jump;
                        if (!IsLandTile(tm, landing)) continue;
                        TileData ltd;
                        if (!tm.tileDataDict.TryGetValue(landing, out ltd) || ltd == null || ltd.kingdomIndex == targetId || ltd.isProtected) break;

                        float score = (ltd.kingdomIndex <= 0 ? 4.5f : 1.0f) - jump * 0.25f + UnityEngine.Random.Range(0f, 0.35f);
                        if (score > bestScore)
                        {
                            bestScore = score;
                            bestLanding = landing;
                        }
                        break;
                    }
                }
                if (checkedCoast >= 48) break;
            }

            if (bestScore > float.MinValue)
            {
                EnqueueFrontierTile(tm, bestLanding, targetId);
            }
        }

        private static void AddNeighborsToFrontier(TilemapManager tm, Vector3Int cell)
        {
            TryQueueNeighbors(tm, cell, -1);
        }

        private static void TryQueueNeighbors(TilemapManager tm, Vector3Int cell, int skipKingdomId)
        {
            if (tm == null || tm.tilemap == null || tm.tileDataDict == null) return;
            int startDir = UnityEngine.Random.Range(0, 4);
            for (int k = 0; k < 4; k++)
            {
                int d = (startDir + k) & 3;
                Vector3Int nb = cell + _dirs[d];
                if (IsLandTile(tm, nb))
                {
                    EnqueueFrontierTile(tm, nb, skipKingdomId);
                }
                else
                {
                    for (int jump = 2; jump <= 3; jump++)
                    {
                        Vector3Int landing = cell + _dirs[d] * jump;
                        if (IsLandTile(tm, landing))
                        {
                            EnqueueFrontierTile(tm, landing, skipKingdomId);
                            break;
                        }
                    }
                }
            }
        }

        private static void EnqueueFrontierTile(TilemapManager tm, Vector3Int pos, int skipKingdomId)
        {
            if (_frontierSet.Contains(pos)) return;
            TileData td;
            if (!tm.tileDataDict.TryGetValue(pos, out td)) return;
            if (skipKingdomId >= 0 && (td.kingdomIndex == skipKingdomId || td.isProtected)) return;

            if (_frontier.Count >= 2400)
            {
                // Keep active front responsive instead of freezing new frontier additions
                if (skipKingdomId >= 0) return;
                int repIdx = UnityEngine.Random.Range(0, _frontier.Count);
                _frontierSet.Remove(_frontier[repIdx]);
                _frontier[repIdx] = pos;
                _frontierSet.Add(pos);
                return;
            }

            _frontier.Add(pos);
            _frontierSet.Add(pos);
            if (td.kingdomIndex > 0)
            {
                int curC;
                _frontierEnemyCounts.TryGetValue(td.kingdomIndex, out curC);
                _frontierEnemyCounts[td.kingdomIndex] = curC + 1;
            }
        }

        private static void RemoveFrontierAt(int idx)
        {
            Vector3Int rem = _frontier[idx];
            _frontierSet.Remove(rem);
            int last = _frontier.Count - 1;
            _frontier[idx] = _frontier[last];
            _frontier.RemoveAt(last);
        }

        private static int PickBestFrontierIndex(TilemapManager tm, mouseBrush mb, drawCard dc, Nations nation, int targetId, int myTileCount, bool splitOnly, int parentId = 0)
        {
            int count = _frontier.Count;
            if (count == 0) return -1;

            int samples = Math.Min(count, 72);
            int startOff = UnityEngine.Random.Range(0, count);
            int bestIdx = -1;
            float bestScore = float.MinValue;

            bool earlyStage = EraManager.ActivePreset == EraPresetId.Early || _cachedUnclaimedRatio > 0.40f || (dc != null && dc.turnCount < 35);
            bool middleStage = EraManager.ActivePreset == EraPresetId.Middle;
            bool isAggressive = nation.leaderTrait == "Conqueror" || nation.leaderTrait == "Expansionist" || nation.leaderTrait == "The Great";
            bool isPeaceful = nation.leaderTrait == "Peaceful" || nation.leaderTrait == "Tolerant" || nation.leaderTrait == "Isolationist";

            for (int s = 0; s < samples; s++)
            {
                int idx = count <= 72 ? ((startOff + s) % count) : UnityEngine.Random.Range(0, count);
                Vector3Int cell = _frontier[idx];
                TileData td;
                if (!tm.tileDataDict.TryGetValue(cell, out td)) continue;
                if (splitOnly ? (td.kingdomIndex != parentId) : (td.kingdomIndex == targetId || td.isProtected)) continue;
                if (!IsLandTile(tm, cell)) continue;

                int friendlyNeighbors = 0;
                int waterEdges = 0;
                for (int d = 0; d < 4; d++)
                {
                    Vector3Int np = cell + _dirs[d];
                    TileData ntd;
                    if (!tm.tileDataDict.TryGetValue(np, out ntd) || !IsLandTile(tm, np))
                    {
                        waterEdges++;
                        continue;
                    }
                    if (ntd.kingdomIndex == targetId)
                        friendlyNeighbors++;
                }

                int friendlyDiag = 0;
                for (int d = 4; d < 8; d++)
                {
                    TileData dtd;
                    if (tm.tileDataDict.TryGetValue(cell + _dirs8[d], out dtd) && dtd != null && dtd.kingdomIndex == targetId)
                    {
                        friendlyDiag++;
                    }
                }
                int friendly8 = friendlyNeighbors + friendlyDiag;

                float price = splitOnly ? 1f : GetDrawPrice(mb, td, nation);
                float score = (1.6f / price) + friendlyNeighbors * 0.55f + UnityEngine.Random.Range(0f, 0.25f);

                // Shape cohesion: strongly flatten 1-2px horizontal/vertical spikes and advance as compact natural fronts
                if (friendlyNeighbors >= 3) score += 2.60f;
                else if (friendlyNeighbors == 2) score += 1.25f;
                else if (friendlyNeighbors == 1)
                {
                    if (friendly8 <= 1) score -= 2.85f;
                    else if (friendly8 == 2) score -= 1.35f;
                    else score += 0.35f;
                }

                // Regional cohesion without chasing single-pixel arrow tips
                if (!splitOnly && _hasLastPainted)
                {
                    int md = Math.Abs(cell.x - _lastPaintedCell.x) + Math.Abs(cell.y - _lastPaintedCell.y);
                    if (md <= 12) score += 0.35f;
                }

                if (!splitOnly)
                {
                    // Prefer expanding along the same riverbank/coast before crossing water
                    if (friendlyNeighbors == 0)
                    {
                        score -= earlyStage ? 1.15f : (middleStage ? 0.55f : 0.25f);
                    }

                    // Mountains naturally slow expansion unless Mountaineer
                    if (td.terrainIndex == 2 && nation.terrainTrait != "Mountaineer")
                    {
                        score -= 1.65f;
                    }
                    else if ((td.terrainIndex == 5 && nation.terrainTrait != "Desert Nomads") ||
                             (td.terrainIndex == 7 && nation.terrainTrait != "Tundra"))
                    {
                        score -= 0.55f;
                    }

                    int defenderId = td.kingdomIndex;
                    if (defenderId > 0 && friendlyNeighbors == 0)
                    {
                        score -= 0.50f; // rivers & channels naturally resist unbridged assaults
                    }
                    if (defenderId > 0 && td.CityIndex)
                    {
                        score -= 0.70f; // fortified cities resist casual border pokes
                    }
                    if (defenderId <= 0)
                    {
                        // Water-adjacent tiles (rivers, lakes, coastlines) attract early & medieval settlement for water & trade
                        if (waterEdges > 0)
                        {
                            if (earlyStage) score += 1.85f;
                            else if (middleStage) score += 0.90f;
                            else score += 0.25f;
                        }

                        // Unclaimed land: prioritize filling open continents before endless stalemates on tiny borders
                        if (_cachedUnclaimedRatio > 0.45f)
                        {
                            score += _atWarNations.Contains(targetId) ? 3.2f : 4.4f;
                        }
                        else if (_cachedUnclaimedRatio > 0.20f)
                        {
                            score += _atWarNations.Contains(targetId) ? 2.4f : 3.4f;
                        }
                        else if (earlyStage || myTileCount < 100)
                        {
                            score += _atWarNations.Contains(targetId) ? 1.8f : 3.4f;
                        }
                        else
                        {
                            score += 2.1f;
                        }
                    }
                    else
                    {
                        bool atWar = AreAtWar(targetId, defenderId);
                        float hostility = GetHostility(targetId, defenderId);
                        float defenderWeak = GetWeakness(tm, defenderId);

                        HashSet<Vector3Int> defTiles;
                        int defCount = (tm.nationTiles.TryGetValue(defenderId, out defTiles) && defTiles != null) ? defTiles.Count : 0;

                        if (atWar)
                        {
                            // Active war: strong offensive push, slightly tempered when vast open hinterlands remain
                            float warPush = _cachedUnclaimedRatio > 0.45f ? 3.8f : 5.2f;
                            score += warPush + Mathf.Min(hostility, 6f) * 0.35f;
                        }
                        if (AreAllied(tm, targetId, defenderId))
                        {
                            score -= 8.5f; // alliance members avoid fighting each other
                        }
                        if (defenderWeak > 0.1f)
                        {
                            // Opportunistic coalition attack: multiple nations & tribes pile onto weakened states
                            score += 2.8f + Mathf.Min(defenderWeak, 3f);
                        }
                        if (defCount > 0 && myTileCount > defCount * 2)
                        {
                            // Strong powers push smaller exposed neighbors
                            score += 0.9f;
                        }
                        if (nation.leaderTrait == "Zealous" && nation.faith > 0 && td.faithIndex != nation.faith)
                        {
                            score += 1.6f;
                        }
                        if (isAggressive)
                        {
                            score += 1.4f;
                        }
                        else if (isPeaceful && !atWar && defenderWeak <= 0.1f && earlyStage)
                        {
                            score -= 2.4f;
                        }

                        // Slight hesitation to break peaceful borders early unless aggressive or provoked
                        if (!atWar && defenderWeak <= 0.1f && earlyStage && !isAggressive)
                        {
                            score -= 1.2f;
                        }
                    }
                }

                if (score > bestScore)
                {
                    bestScore = score;
                    bestIdx = idx;
                }
            }
            return bestIdx;
        }
    }

    internal static class DisplayPerf
    {
        private static bool _syncingSlider;
        private static bool _loggedOnce;

        internal static int GetMonitorNativeHz()
        {
            double best = Screen.currentResolution.refreshRateRatio.value;
            try
            {
                Resolution[] res = Screen.resolutions;
                if (res != null)
                {
                    int cw = Screen.currentResolution.width;
                    int ch = Screen.currentResolution.height;
                    double matchBest = 0.0;
                    double anyBest = 0.0;
                    for (int i = 0; i < res.Length; i++)
                    {
                        double r = res[i].refreshRateRatio.value;
                        if (r > anyBest) anyBest = r;
                        if (res[i].width == cw && res[i].height == ch && r > matchBest)
                            matchBest = r;
                    }
                    if (matchBest > best) best = matchBest;
                    else if (best <= 61.0 && anyBest > best) best = anyBest;
                }
            }
            catch { }
            int rounded = (int)Math.Round(best);
            return rounded >= 30 ? rounded : 60;
        }

        private static List<int> GetAvailablePresets()
        {
            List<int> list = new List<int>();
            list.Add(0);
            int[] std = new int[] { 60, 75, 120, 144, 165, 240 };
            for (int i = 0; i < std.Length; i++) list.Add(std[i]);
            int mon = GetMonitorNativeHz();
            if (mon >= 30 && mon <= 480 && !list.Contains(mon))
            {
                list.Add(mon);
                int last = list.Count - 1;
                while (last > 1 && list[last] < list[last - 1])
                {
                    int tmp = list[last];
                    list[last] = list[last - 1];
                    list[last - 1] = tmp;
                    last--;
                }
            }
            list.Add(-1);
            return list;
        }

        internal static void CycleRefreshRate(gameSettings gs)
        {
            List<int> presets = GetAvailablePresets();
            int idx = presets.IndexOf(Plugin.RefreshTargetHz);
            int next = presets[(idx + 1) % presets.Count];
            Plugin.RefreshTargetHz = next;
            PlayerPrefs.SetInt(Plugin.PrefRefreshHzKey, next);
            PlayerPrefs.Save();
            ApplyRefreshRate(gs);
            SettingsUI.RefreshTexts();
        }

        private static void ApplyTargetPacing(int target, int effective)
        {
            if (target == 0)
            {
                // Auto uses hardware VSync for tear-free, jitter-free pacing at monitor Hz
                QualitySettings.vSyncCount = 1;
                Application.targetFrameRate = -1;
            }
            else if (target < 0)
            {
                QualitySettings.vSyncCount = 0;
                Application.targetFrameRate = -1;
            }
            else
            {
                QualitySettings.vSyncCount = 0;
                Application.targetFrameRate = effective;
            }
        }

        internal static void ApplyRefreshRate(gameSettings gs)
        {
            int monitorHz = GetMonitorNativeHz();
            int target = Plugin.RefreshTargetHz;
            int effective = (target == 0) ? monitorHz : target;

            if (effective > 0 && Screen.fullScreen)
            {
                try
                {
                    double curHz = Screen.currentResolution.refreshRateRatio.value;
                    if (Math.Abs(curHz - effective) > 1.5)
                    {
                        Resolution[] all = Screen.resolutions;
                        if (all != null)
                        {
                            int sw = Screen.width > 0 ? Screen.width : Screen.currentResolution.width;
                            int sh = Screen.height > 0 ? Screen.height : Screen.currentResolution.height;
                            int bestIdx = -1;
                            double bestDiff = 2.5;
                            for (int i = 0; i < all.Length; i++)
                            {
                                if (all[i].width == sw && all[i].height == sh)
                                {
                                    double diff = Math.Abs(all[i].refreshRateRatio.value - effective);
                                    if (diff < bestDiff)
                                    {
                                        bestDiff = diff;
                                        bestIdx = i;
                                    }
                                }
                            }
                            if (bestIdx >= 0)
                            {
                                Screen.SetResolution(all[bestIdx].width, all[bestIdx].height, Screen.fullScreenMode, all[bestIdx].refreshRateRatio);
                            }
                        }
                    }
                }
                catch { }
            }

            if (gs != null && gs.fpsSlider != null)
            {
                _syncingSlider = true;
                try
                {
                    if (gs.fpsSlider.maxValue < 300f) gs.fpsSlider.maxValue = 300f;
                    if (effective > 0 && gs.fpsSlider.maxValue < effective) gs.fpsSlider.maxValue = effective;
                    float sliderVal = effective > 0 ? (float)effective : gs.fpsSlider.maxValue;
                    gs.fpsSlider.value = sliderVal;
                    if (gs.fpsText != null)
                        gs.fpsText.text = effective > 0 ? effective.ToString() : "MAX";
                    PlayerPrefs.SetInt("fps", effective > 0 ? effective : (int)gs.fpsSlider.maxValue);
                }
                finally { _syncingSlider = false; }
            }

            ApplyTargetPacing(target, effective);

            if (!_loggedOnce)
            {
                _loggedOnce = true;
                Plugin.Log.LogInfo("DisplayPerf: monitor=" + monitorHz + "Hz, curRes=" + Screen.currentResolution.width + "x" + Screen.currentResolution.height + "@" + Math.Round(Screen.currentResolution.refreshRateRatio.value, 1) + "Hz, mode=" + Screen.fullScreenMode + ", vSync=" + QualitySettings.vSyncCount + ", targetFPS=" + Application.targetFrameRate);
            }
        }

        internal static void OnOriginalFpsChanged(gameSettings gs)
        {
            if (_syncingSlider || gs == null || gs.fpsSlider == null) return;
            QualitySettings.vSyncCount = 0;
            int val = (int)Math.Round(gs.fpsSlider.value);
            if (val <= 0 || val >= (int)gs.fpsSlider.maxValue)
            {
                Plugin.RefreshTargetHz = -1;
                Application.targetFrameRate = -1;
            }
            else
            {
                Plugin.RefreshTargetHz = val;
                Application.targetFrameRate = val;
            }
            PlayerPrefs.SetInt(Plugin.PrefRefreshHzKey, Plugin.RefreshTargetHz);
            SettingsUI.RefreshTexts();
        }

        internal static string FormatButtonLabel(bool isRussian)
        {
            int hz = Plugin.RefreshTargetHz;
            if (hz == 0)
            {
                int mon = GetMonitorNativeHz();
                return isRussian ? ("Частота: Авто (" + mon + " Гц)") : ("Refresh: Auto (" + mon + " Hz)");
            }
            if (hz < 0)
            {
                return isRussian ? "Частота: Без лимита" : "Refresh: Unlimited";
            }
            return isRussian ? ("Частота: " + hz + " Гц") : ("Refresh: " + hz + " Hz");
        }
    }

    internal static class CameraSmoother
    {
        private static int _camId = -1;
        private static float _targetOrtho = -1f;
        private static float _lastAppliedOrtho = -1f;
        private static bool _zoomFocusActive;
        private static Vector3 _zoomFocusScreen;
        private static bool _hasPanTarget;
        private static float _panTargetX;
        private static float _panTargetY;
        private static Vector3 _lastMousePos;
        private static readonly FieldInfo _makerIsTypingField = typeof(makerCam).GetField("isTyping", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        internal static void ResetForScene()
        {
            _camId = -1;
            _targetOrtho = -1f;
            _lastAppliedOrtho = -1f;
            _zoomFocusActive = false;
            _hasPanTarget = false;
            _lastMousePos = Vector3.zero;
        }

        internal static void FocusWorldPoint(float worldX, float worldY, float desiredOrtho)
        {
            _hasPanTarget = true;
            _panTargetX = worldX;
            _panTargetY = worldY;
            _zoomFocusActive = false;
            if (desiredOrtho > 0f)
            {
                if (desiredOrtho < 4f) desiredOrtho = 4f;
                else if (desiredOrtho > 250f) desiredOrtho = 250f;
                _targetOrtho = desiredOrtho;
            }
        }

        internal static bool TickGameCam(camMovement cm)
        {
            if (cm == null) return true;
            if (cm.esc != null && cm.esc.isTyping) return false;
            CleanScreenMode.CheckHotkey(false);
            bool allowZoom = cm.esc == null || !cm.esc.isScrolling;
            return TickCommon(cm.transform, cm.moveSpeed, cm.scrollSpeed, allowZoom);
        }

        internal static bool TickMakerCam(makerCam mc)
        {
            if (mc == null) return true;
            if (_makerIsTypingField != null)
            {
                object v = _makerIsTypingField.GetValue(mc);
                if (v is bool && (bool)v) return false;
            }
            CleanScreenMode.CheckHotkey(false);
            return TickCommon(mc.transform, mc.moveSpeed, mc.scrollSpeed, true);
        }

        private static bool IsPointerOverUi()
        {
            if (WorldUI.IsMouseOverUiRect()) return true;
            EventSystem es = EventSystem.current;
            return es != null && es.IsPointerOverGameObject();
        }

        private static bool TickCommon(Transform camTf, float moveSpeed, float scrollSpeed, bool allowZoom)
        {
            Camera cam = Camera.main;
            if (cam == null) return true;

            float smoothDt = Math.Min(Time.unscaledDeltaTime, 0.05f);

            int cid = cam.GetInstanceID();
            float curOrtho = cam.orthographicSize;
            if (cid != _camId || _targetOrtho <= 0f || Math.Abs(curOrtho - _lastAppliedOrtho) > 0.05f)
            {
                _camId = cid;
                _targetOrtho = curOrtho;
                _lastAppliedOrtho = curOrtho;
                _zoomFocusActive = false;
            }

            float h = Input.GetAxis("Horizontal");
            float v = Input.GetAxis("Vertical");
            if (Math.Abs(h) > 0.0001f || Math.Abs(v) > 0.0001f)
            {
                _hasPanTarget = false;
                float panScale = Math.Max(1.2f, curOrtho * 0.065f);
                camTf.position += new Vector3(h, v, 0f) * (moveSpeed * panScale * smoothDt);
            }

            if (allowZoom && !IsPointerOverUi())
            {
                float scroll = Input.GetAxis("Mouse ScrollWheel");
                if (Math.Abs(scroll) > 0.0001f)
                {
                    float frac = -scroll * (scrollSpeed * 0.16f);
                    if (frac < -0.22f) frac = -0.22f;
                    else if (frac > 0.25f) frac = 0.25f;
                    _targetOrtho += _targetOrtho * frac;
                    _zoomFocusActive = true;
                    _zoomFocusScreen = Input.mousePosition;
                    _hasPanTarget = false;
                }
            }

            if (allowZoom)
            {
                if (Input.GetKeyDown(KeyCode.Equals))
                {
                    _targetOrtho *= 0.85f;
                    _zoomFocusActive = false;
                }
                if (Input.GetKeyDown(KeyCode.Minus))
                {
                    _targetOrtho *= 1.18f;
                    _zoomFocusActive = false;
                }
                if (_targetOrtho < 2.0f) _targetOrtho = 2.0f;
                else if (_targetOrtho > 350f) _targetOrtho = 350f;
            }

            float lerpT = 1f - (float)Math.Exp(-14.0 * smoothDt);
            float nextOrtho = curOrtho + (_targetOrtho - curOrtho) * lerpT;
            if (Math.Abs(_targetOrtho - nextOrtho) < 0.002f)
            {
                nextOrtho = _targetOrtho;
            }

            if (_zoomFocusActive && Math.Abs(nextOrtho - curOrtho) > 0.0001f)
            {
                Vector3 before = cam.ScreenToWorldPoint(_zoomFocusScreen);
                cam.orthographicSize = nextOrtho;
                Vector3 after = cam.ScreenToWorldPoint(_zoomFocusScreen);
                Vector3 delta = before - after;
                delta.z = 0f;
                camTf.position += delta;
            }
            else
            {
                cam.orthographicSize = nextOrtho;
            }
            if (Math.Abs(nextOrtho - _targetOrtho) <= 0.002f)
                _zoomFocusActive = false;

            _lastAppliedOrtho = nextOrtho;

            if (Input.GetMouseButtonDown(2))
            {
                _hasPanTarget = false;
                _lastMousePos = Input.mousePosition;
            }
            else if (Input.GetMouseButton(2))
            {
                _hasPanTarget = false;
                Vector3 curMouse = Input.mousePosition;
                Vector3 wPrev = cam.ScreenToWorldPoint(_lastMousePos);
                Vector3 wCur = cam.ScreenToWorldPoint(curMouse);
                Vector3 diff = wPrev - wCur;
                diff.z = 0f;
                camTf.position += diff;
                _lastMousePos = curMouse;
            }
            else if (_hasPanTarget)
            {
                Vector3 p = camTf.position;
                float panT = 1f - (float)Math.Exp(-10.0 * smoothDt);
                float nx = p.x + (_panTargetX - p.x) * panT;
                float ny = p.y + (_panTargetY - p.y) * panT;
                if (Math.Abs(_panTargetX - nx) < 0.05f && Math.Abs(_panTargetY - ny) < 0.05f)
                {
                    nx = _panTargetX;
                    ny = _panTargetY;
                    _hasPanTarget = false;
                }
                camTf.position = new Vector3(nx, ny, p.z);
            }
            return false;
        }
    }

    internal static class CleanScreenMode
    {
        internal static bool Active;
        private static readonly List<Canvas> _hiddenCanvases = new List<Canvas>();

        internal static void ResetForScene()
        {
            Active = false;
            _hiddenCanvases.Clear();
        }

        internal static void CheckHotkey(bool isTypingText)
        {
            if (isTypingText) return;
            EventSystem es = EventSystem.current;
            if (es != null && es.currentSelectedGameObject != null)
            {
                if (es.currentSelectedGameObject.GetComponent<TMP_InputField>() != null ||
                    es.currentSelectedGameObject.GetComponent<InputField>() != null)
                {
                    return;
                }
            }
            if (Input.GetKeyDown(KeyCode.F1) || Input.GetKeyDown(KeyCode.H))
            {
                Toggle();
            }
        }

        internal static void Toggle()
        {
            if (!Active)
            {
                _hiddenCanvases.Clear();
                Canvas[] all = Resources.FindObjectsOfTypeAll<Canvas>();
                for (int i = 0; i < all.Length; i++)
                {
                    Canvas c = all[i];
                    if (c == null || c.gameObject == null) continue;
                    if (!c.enabled || !c.gameObject.activeInHierarchy) continue;
                    if (c.renderMode == RenderMode.WorldSpace) continue;
                    if (c.name == "DoodleRU_MapLabelsCanvas") continue;
                    c.enabled = false;
                    _hiddenCanvases.Add(c);
                }
                Active = true;
            }
            else
            {
                for (int i = 0; i < _hiddenCanvases.Count; i++)
                {
                    Canvas c = _hiddenCanvases[i];
                    if (c != null) c.enabled = true;
                }
                _hiddenCanvases.Clear();
                Active = false;
            }
        }
    }

    internal static class SettingsUI
    {
        private static TMP_Text _namesLabel;
        private static TMP_Text _polTerrainLabel;
        private static TMP_Text _langLabel;
        private static TMP_Text _refreshLabel;
        private static TMP_Text _autoSaveLabel;
        private static TMP_Text _autoPauseLabel;
        private static gameSettings _settingsRef;
        private static bool _injected;

        internal static void ResetForScene()
        {
            _namesLabel = null;
            _polTerrainLabel = null;
            _langLabel = null;
            _refreshLabel = null;
            _autoSaveLabel = null;
            _autoPauseLabel = null;
            _settingsRef = null;
            _injected = false;
        }

        internal static void InjectIntoSettings(gameSettings gs)
        {
            if (_injected || gs == null || gs.cursorText == null) return;
            try
            {
                _settingsRef = gs;
                if (gs.fpsSlider != null && gs.fpsSlider.maxValue < 300f)
                {
                    gs.fpsSlider.maxValue = 300f;
                }

                Transform cursorBtnTf = gs.cursorText.transform.parent;
                if (cursorBtnTf == null || cursorBtnTf.parent == null) return;

                GameObject cursorBtnObj = cursorBtnTf.gameObject;
                Transform panel = cursorBtnTf.parent;

                _namesLabel = CreateSettingsButton(cursorBtnObj, panel, "DoodleRU_MapNamesButton", new Vector2(92f, -70f), delegate
                {
                    Plugin.ToggleMapNames();
                });

                _polTerrainLabel = CreateSettingsButton(cursorBtnObj, panel, "DoodleRU_PoliticalTerrainButton", new Vector2(92f, -101f), delegate
                {
                    Plugin.TogglePoliticalTerrain();
                });

                _langLabel = CreateSettingsButton(cursorBtnObj, panel, "DoodleRU_LanguageButton", new Vector2(92f, -132f), delegate
                {
                    Plugin.ToggleLanguage();
                });

                _refreshLabel = CreateSettingsButton(cursorBtnObj, panel, "DoodleRU_RefreshRateButton", new Vector2(92f, -163f), delegate
                {
                    DisplayPerf.CycleRefreshRate(_settingsRef);
                });

                _autoSaveLabel = CreateSettingsButton(cursorBtnObj, panel, "DoodleRU_AutoSaveButton", new Vector2(92f, -194f), delegate
                {
                    Plugin.ToggleAutoSave();
                });

                _autoPauseLabel = CreateSettingsButton(cursorBtnObj, panel, "DoodleRU_AutoPauseButton", new Vector2(92f, -225f), delegate
                {
                    Plugin.ToggleAutoPause();
                });

                _injected = true;
                DisplayPerf.ApplyRefreshRate(gs);
                RefreshTexts();
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError("SettingsUI.InjectIntoSettings failed: " + ex);
            }
        }

        private static TMP_Text CreateSettingsButton(GameObject template, Transform parent, string name, Vector2 anchoredPos, UnityAction onClick)
        {
            GameObject obj = UnityEngine.Object.Instantiate(template, parent, false);
            obj.name = name;
            obj.SetActive(true);

            RectTransform rt = obj.GetComponent<RectTransform>();
            if (rt != null)
            {
                rt.anchoredPosition = anchoredPos;
                rt.sizeDelta = new Vector2(166f, 28f);
            }

            Button btn = obj.GetComponent<Button>();
            if (btn != null)
            {
                btn.onClick = new Button.ButtonClickedEvent();
                btn.onClick.AddListener(onClick);
            }

            TMP_Text label = obj.GetComponentInChildren<TMP_Text>(true);
            if (label != null)
            {
                Plugin.CustomButtonTextIds.Add(label.GetInstanceID());
                label.enableWordWrapping = false;
                label.enableAutoSizing = true;
                label.fontSizeMax = 17f;
                label.fontSizeMin = 9f;
            }
            return label;
        }

        internal static void RefreshTexts()
        {
            if (_namesLabel != null)
            {
                _namesLabel.text = Plugin.IsRussian
                    ? (Plugin.MapNamesEnabled ? "Названия: Вкл" : "Названия: Выкл")
                    : (Plugin.MapNamesEnabled ? "Map Names: On" : "Map Names: Off");
            }
            if (_polTerrainLabel != null)
            {
                _polTerrainLabel.text = Plugin.IsRussian
                    ? (Plugin.PoliticalTerrainEnabled ? "Полит. рельеф: Вкл" : "Полит. рельеф: Выкл")
                    : (Plugin.PoliticalTerrainEnabled ? "Terrain+Pol: On" : "Terrain+Pol: Off");
            }
            if (_langLabel != null)
            {
                _langLabel.text = Plugin.IsRussian ? "Язык: Русский" : "Language: English";
            }
            if (_refreshLabel != null)
            {
                _refreshLabel.text = DisplayPerf.FormatButtonLabel(Plugin.IsRussian);
            }
            if (_autoSaveLabel != null)
            {
                _autoSaveLabel.text = Plugin.IsRussian
                    ? (Plugin.AutoSaveEnabled ? "Автосейв: Вкл" : "Автосейв: Выкл")
                    : (Plugin.AutoSaveEnabled ? "Autosave: On" : "Autosave: Off");
            }
            if (_autoPauseLabel != null)
            {
                _autoPauseLabel.text = Plugin.IsRussian
                    ? (Plugin.AutoPauseEnabled ? "Автопауза свор.: Вкл" : "Автопауза свор.: Выкл")
                    : (Plugin.AutoPauseEnabled ? "Auto-Pause Min: On" : "Auto-Pause Min: Off");
            }
        }
    }

    internal static class AutoSaveManager
    {
        private static int _lastSaveTurn = -100;
        private static int _slotIdx;
        private static string _lastAgeCard = "";
        private static saveData _cachedSaveData;

        internal static void ResetForScene()
        {
            _lastSaveTurn = -100;
            _slotIdx = 0;
            _lastAgeCard = "";
            _cachedSaveData = null;
        }

        private static saveData FindSaveData()
        {
            if (_cachedSaveData != null) return _cachedSaveData;
            saveData[] all = Resources.FindObjectsOfTypeAll<saveData>();
            Scene active = SceneManager.GetActiveScene();
            for (int i = 0; i < all.Length; i++)
            {
                saveData sd = all[i];
                if (sd != null && sd.gameObject != null && sd.gameObject.scene == active && sd.saveName != null && sd.tilemapManager != null)
                {
                    _cachedSaveData = sd;
                    return sd;
                }
            }
            return null;
        }

        internal static void CheckAutoSave(TilemapManager tm, drawCard dc)
        {
            if (!Plugin.AutoSaveEnabled || tm == null || dc == null || !dc.isCreated || dc.turnCount <= 0) return;
            if (tm.loadScreen != null && tm.loadScreen.activeInHierarchy) return;
            if (tm.esc != null && tm.esc.hitEscape) return;

            string slot = null;
            if (dc.inAge && !string.IsNullOrEmpty(dc.cardName) && dc.cardName != _lastAgeCard &&
                (dc.cardName == "Age of Conflict" || dc.cardName == "Age of Division" || dc.cardName == "Age of Unity"))
            {
                _lastAgeCard = dc.cardName;
                if ((dc.turnCount - _lastSaveTurn) >= 12)
                {
                    slot = "AutoSave_Era";
                }
            }
            else if ((dc.turnCount % 100) == 0 && (dc.turnCount - _lastSaveTurn) >= 25)
            {
                _slotIdx = (_slotIdx % 3) + 1;
                slot = "AutoSave_" + _slotIdx;
            }

            if (string.IsNullOrEmpty(slot)) return;

            saveData sd = FindSaveData();
            if (sd == null || sd.saveName == null) return;

            try
            {
                _lastSaveTurn = dc.turnCount;
                sd.saveName.text = slot;
                sd.SerializationSave();
                WorldChronicle.AddEvent(dc.turnCount, "Автосейв: " + slot, "Autosave: " + slot, new Color(0.55f, 0.85f, 0.65f, 1f), 0f, 0f, false);
                Plugin.Log.LogInfo("AutoSaveManager triggered silent save: " + slot + " at turn " + dc.turnCount);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("AutoSaveManager failed cleanly: " + ex.Message);
            }
        }
    }

    internal static class MapLabels
    {
        private sealed class LabelState
        {
            public float CurX, CurY, CurAngle, CurW, CurH;
            public float TgtX, TgtY, TgtAngle, TgtW, TgtH;
            public float BaseW, BaseH;
            public int LastTileCount;
            public string LastRawName;
            public string UpperName;
            public bool Initialized;
            public bool SizeInit;
            public int LastSeenGen;
        }

        private struct LabelEntry
        {
            public string Key;
            public string Name;
            public HashSet<Vector3Int> Tiles;
            public bool Dirty;
        }

        private struct LabelBox
        {
            public float Cx;
            public float Cy;
            public float Hw;
            public float Hh;
        }

        private const float CanvasScale = 0.1f;
        private static Transform _container;
        private static Canvas _canvas;
        private static readonly List<TextMeshProUGUI> _pool = new List<TextMeshProUGUI>();
        private static readonly List<CanvasGroup> _poolCg = new List<CanvasGroup>();
        private static readonly HashSet<int> _labelObjIds = new HashSet<int>();
        private static readonly Dictionary<string, LabelState> _states = new Dictionary<string, LabelState>();
        private static readonly List<string> _boundKeys = new List<string>();
        private static readonly List<string> _pruneKeys = new List<string>();
        private static readonly HashSet<int> _dirtyNations = new HashSet<int>();
        private static readonly List<LabelEntry> _rebuildEntries = new List<LabelEntry>(64);
        private static readonly List<LabelBox> _placedBoxes = new List<LabelBox>(64);

        private static TMP_FontAsset _labelPrimaryFont;
        private static TMP_FontAsset _labelFallbackFont;
        private static Material _labelPrimaryMat;
        private static Material _labelFallbackMat;

        private static bool _dirty = true;
        private static bool _forceGeoRefresh = true;
        private static bool _dirtyNonPol = true;
        private static bool _animating;
        private static bool _lodDirty = true;
        private static float _lastLodOrtho = -1f;
        private static float _lastMarkersCheck;
        private static bool _lastMarkersHidden;
        private static int _lastMarkersChildCount = -1;
        private static float _cachedMapFarOrtho = -1f;
        private static float _nextMapBoundsProbe;
        private static int _rebuildGen;
        private static float _nextRefreshTime;
        private static float _nextCheckTime;
        private static string _lastMode = "";
        private static int _lastFingerprint = -1;
        private static int _lastLoggedCount = -1;

        internal static void ResetForScene()
        {
            _container = null;
            _canvas = null;
            _pool.Clear();
            _poolCg.Clear();
            _labelObjIds.Clear();
            _states.Clear();
            _boundKeys.Clear();
            _dirtyNations.Clear();
            _dirty = true;
            _forceGeoRefresh = true;
            _dirtyNonPol = true;
            _animating = false;
            _lodDirty = true;
            _lastLodOrtho = -1f;
            _lastMarkersCheck = 0f;
            _lastMarkersHidden = false;
            _lastMarkersChildCount = -1;
            _cachedMapFarOrtho = -1f;
            _nextMapBoundsProbe = 0f;
            _rebuildGen = 0;
            _nextRefreshTime = 0f;
            _nextCheckTime = 0f;
            _lastMode = "";
            _lastFingerprint = -1;
            _lastLoggedCount = -1;
        }

        internal static bool IsLabelObject(GameObject go)
        {
            return go != null && _labelObjIds.Contains(go.GetInstanceID());
        }

        internal static void MarkNationDirty(int oldOwner, int newOwner)
        {
            if (oldOwner > 0) _dirtyNations.Add(oldOwner);
            if (newOwner > 0) _dirtyNations.Add(newOwner);
        }

        internal static void MarkTileDirty()
        {
            _dirty = true;
            _dirtyNonPol = true;
        }

        internal static void SyncSortingOrder(int order)
        {
            if (_canvas != null && _canvas.sortingOrder != order)
            {
                _canvas.sortingOrder = order;
            }
        }

        internal static void MarkDirty(bool immediate)
        {
            _dirty = true;
            if (immediate)
            {
                _forceGeoRefresh = true;
                _dirtyNonPol = true;
                _nextRefreshTime = 0f;
            }
        }

        private static void EnsureLabelFonts(TilemapManager tm)
        {
            if (_labelPrimaryFont != null) return;

            TMP_FontAsset basePerm = null;
            TMP_FontAsset[] all = Resources.FindObjectsOfTypeAll<TMP_FontAsset>();
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] != null && all[i].name == "PermanentMarker-Regular SDF")
                {
                    basePerm = all[i];
                    break;
                }
            }
            if (basePerm == null && tm != null && tm.modeText != null) basePerm = tm.modeText.font;

            if (Plugin._cyrillicFallback != null)
            {
                _labelFallbackFont = UnityEngine.Object.Instantiate(Plugin._cyrillicFallback);
                _labelFallbackFont.name = "DoodleRU_MapLabel_Fallback";
                _labelFallbackFont.hideFlags = HideFlags.HideAndDontSave;
                UnityEngine.Object.DontDestroyOnLoad(_labelFallbackFont);

                _labelFallbackMat = CreateOutlinedMaterial(Plugin._cyrillicFallback.material);
                _labelFallbackFont.material = _labelFallbackMat;
            }

            if (basePerm != null)
            {
                _labelPrimaryFont = UnityEngine.Object.Instantiate(basePerm);
                _labelPrimaryFont.name = "DoodleRU_MapLabel_Primary";
                _labelPrimaryFont.hideFlags = HideFlags.HideAndDontSave;
                UnityEngine.Object.DontDestroyOnLoad(_labelPrimaryFont);

                _labelPrimaryMat = CreateOutlinedMaterial(basePerm.material);
                _labelPrimaryFont.material = _labelPrimaryMat;

                _labelPrimaryFont.fallbackFontAssetTable = new List<TMP_FontAsset>();
                if (_labelFallbackFont != null) _labelPrimaryFont.fallbackFontAssetTable.Add(_labelFallbackFont);
            }
            else
            {
                _labelPrimaryFont = _labelFallbackFont;
                _labelPrimaryMat = _labelFallbackMat;
            }
        }

        private static Material CreateOutlinedMaterial(Material src)
        {
            Material mat = new Material(src);
            mat.hideFlags = HideFlags.HideAndDontSave;
            UnityEngine.Object.DontDestroyOnLoad(mat);
            mat.EnableKeyword(ShaderUtilities.Keyword_Outline);
            mat.SetColor(ShaderUtilities.ID_FaceColor, new Color32(18, 18, 18, 225));
            mat.SetColor(ShaderUtilities.ID_OutlineColor, new Color32(255, 255, 255, 200));
            mat.SetFloat(ShaderUtilities.ID_OutlineWidth, 0.12f);
            mat.SetFloat(ShaderUtilities.ID_OutlineSoftness, 0.03f);
            return mat;
        }

        private static int ComputeFingerprint(TilemapManager tm)
        {
            unchecked
            {
                int h = 17;
                if (tm.nations != null)
                {
                    h = h * 31 + tm.nations.Count;
                    for (int i = 0; i < tm.nations.Count; i++)
                    {
                        Nations n = tm.nations[i];
                        if (n != null) h = h * 31 + (n.isDead ? 1 : 0) + (n.name != null ? n.name.GetHashCode() : 0);
                    }
                }
                if (tm.faiths != null)
                {
                    h = h * 31 + tm.faiths.Count;
                    for (int i = 0; i < tm.faiths.Count; i++)
                    {
                        Faiths f = tm.faiths[i];
                        if (f != null) h = h * 31 + (f.isDead ? 1 : 0) + (f.name != null ? f.name.GetHashCode() : 0);
                    }
                }
                if (tm.origins != null)
                {
                    h = h * 31 + tm.origins.Count;
                    for (int i = 0; i < tm.origins.Count; i++)
                    {
                        Origins o = tm.origins[i];
                        if (o != null && o.name != null) h = h * 31 + o.name.GetHashCode();
                    }
                }
                if (tm.groups != null)
                {
                    h = h * 31 + tm.groups.Count;
                    for (int i = 0; i < tm.groups.Count; i++)
                    {
                        Group g = tm.groups[i];
                        if (g != null && g.name != null) h = h * 31 + g.name.GetHashCode();
                    }
                }
                if (tm.nationTiles != null)
                {
                    h = h * 31 + tm.nationTiles.Count;
                    foreach (KeyValuePair<int, HashSet<Vector3Int>> kv in tm.nationTiles)
                    {
                        h = h * 31 + kv.Key + (kv.Value != null ? kv.Value.Count : 0);
                    }
                }
                if (tm.faithTiles != null) h = h * 31 + tm.faithTiles.Count;
                if (tm.originTiles != null) h = h * 31 + tm.originTiles.Count;
                if (tm.groupTiles != null) h = h * 31 + tm.groupTiles.Count;
                return h;
            }
        }

        internal static void Tick(TilemapManager tm)
        {
            if (tm == null || tm.tilemap == null) return;

            string curMode = GetActiveMode(tm);
            if (curMode != _lastMode)
            {
                _lastMode = curMode;
                _boundKeys.Clear();
                _dirtyNations.Clear();
                _forceGeoRefresh = true;
                _dirtyNonPol = true;
                _animating = false;
                _dirty = true;
                _lodDirty = true;
                _nextRefreshTime = 0f;
            }

            if (!_dirty && Time.unscaledTime >= _nextCheckTime)
            {
                _nextCheckTime = Time.unscaledTime + 0.34f;
                int fp = ComputeFingerprint(tm);
                if (fp != _lastFingerprint)
                {
                    _lastFingerprint = fp;
                    _dirty = true;
                    _dirtyNonPol = true;
                    _nextRefreshTime = 0f;
                }
            }

            if (_dirty && Time.unscaledTime >= _nextRefreshTime)
            {
                _dirty = false;
                _nextRefreshTime = Time.unscaledTime + 0.34f;
                RebuildLabels(tm, curMode);
                _lodDirty = true;
            }

            if (_animating)
            {
                AnimateLabels(tm.tilemap.transform.position.z - 0.5f);
                _lodDirty = true;
            }

            UpdateZoomLOD();
            UpdateMarkersLOD(tm);
        }

        private static float SmoothStep01(float t)
        {
            if (t <= 0f) return 0f;
            if (t >= 1f) return 1f;
            return t * t * (3f - 2f * t);
        }

        private static void UpdateZoomLOD()
        {
            if (!Plugin.MapNamesEnabled) return;
            Camera cam = Camera.main;
            if (cam == null) return;

            float ortho = cam.orthographicSize;
            if (!_lodDirty && Math.Abs(ortho - _lastLodOrtho) < 0.003f) return;

            _lodDirty = false;
            _lastLodOrtho = ortho;

            float viewH = Math.Max(0.5f, ortho * 2f);
            float viewW = viewH * Math.Max(0.5f, cam.aspect);

            _placedBoxes.Clear();
            int count = Math.Min(_boundKeys.Count, Math.Min(_pool.Count, _poolCg.Count));
            for (int i = 0; i < count; i++)
            {
                string key = _boundKeys[i];
                TextMeshProUGUI tmp = _pool[i];
                CanvasGroup cg = _poolCg[i];
                if (string.IsNullOrEmpty(key) || tmp == null || cg == null || !tmp.gameObject.activeSelf) continue;

                LabelState st;
                if (!_states.TryGetValue(key, out st) || !st.Initialized) continue;

                float screenFrac = Math.Max(st.CurW / viewW, (st.CurH * 1.4f) / viewH);
                // Dwarf nations fade out when zoomed far out and fade in as camera zooms closer
                float fadeSmall = SmoothStep01((screenFrac - 0.040f) / (0.088f - 0.040f));
                // Giant nations smoothly fade out when zoomed closely inside their borders
                float fadeLarge = 1f - SmoothStep01((screenFrac - 0.40f) / (0.72f - 0.40f));
                float alpha = fadeSmall * fadeLarge;

                if (alpha > 0.16f)
                {
                    double rad = Math.Abs(st.CurAngle) * Math.PI / 180.0;
                    float cos = (float)Math.Cos(rad);
                    float sin = (float)Math.Sin(rad);
                    float hw = Math.Max(0.25f, (cos * st.CurW + sin * st.CurH) * 0.42f);
                    float hh = Math.Max(0.20f, (sin * st.CurW + cos * st.CurH) * 0.42f);
                    float myArea = 4f * hw * hh;
                    bool occluded = false;

                    for (int j = 0; j < _placedBoxes.Count; j++)
                    {
                        LabelBox pb = _placedBoxes[j];
                        float ox = Math.Min(st.CurX + hw, pb.Cx + pb.Hw) - Math.Max(st.CurX - hw, pb.Cx - pb.Hw);
                        if (ox <= 0f) continue;
                        float oy = Math.Min(st.CurY + hh, pb.Cy + pb.Hh) - Math.Max(st.CurY - hh, pb.Cy - pb.Hh);
                        if (oy <= 0f) continue;

                        float pbArea = 4f * pb.Hw * pb.Hh;
                        if (ox * oy > Math.Min(myArea, pbArea) * 0.18f)
                        {
                            occluded = true;
                            break;
                        }
                    }

                    if (occluded)
                    {
                        alpha = 0f;
                    }
                    else if (alpha >= 0.32f)
                    {
                        LabelBox box;
                        box.Cx = st.CurX;
                        box.Cy = st.CurY;
                        box.Hw = hw;
                        box.Hh = hh;
                        _placedBoxes.Add(box);
                    }
                }

                if (Math.Abs(cg.alpha - alpha) > 0.008f)
                {
                    cg.alpha = alpha;
                }
            }
        }

        private static float GetMarkersFarOrtho(TilemapManager tm, Camera cam)
        {
            if (_cachedMapFarOrtho <= 0f && Time.unscaledTime >= _nextMapBoundsProbe)
            {
                _nextMapBoundsProbe = Time.unscaledTime + 1.0f;
                try
                {
                    Tilemap refMap = tm.terrainMap != null ? tm.terrainMap : tm.tilemap;
                    if (refMap != null)
                    {
                        refMap.CompressBounds();
                        BoundsInt b = refMap.cellBounds;
                        if (b.size.x >= 20 && b.size.y >= 20)
                        {
                            GridLayout grid = refMap.layoutGrid;
                            Vector3 cs = grid != null ? grid.cellSize : Vector3.one;
                            Vector3 sc = refMap.transform.lossyScale;
                            float worldW = b.size.x * Math.Abs(cs.x * sc.x);
                            float worldH = b.size.y * Math.Abs(cs.y * sc.y);
                            float aspect = Math.Max(0.5f, cam.aspect);
                            float mapSpanOrtho = Math.Max(worldH * 0.5f, (worldW * 0.5f) / aspect);
                            _cachedMapFarOrtho = Math.Max(55f, Math.Min(115f, mapSpanOrtho * 0.65f));
                        }
                    }
                }
                catch { }
            }
            return _cachedMapFarOrtho > 0f ? _cachedMapFarOrtho : 75f;
        }

        private static void UpdateMarkersLOD(TilemapManager tm)
        {
            if (tm == null || tm.markers == null || !tm.markers.activeInHierarchy) return;
            Camera cam = Camera.main;
            if (cam == null) return;

            float farOrtho = GetMarkersFarOrtho(tm, cam);
            bool wantHide = _lastMarkersHidden ? (cam.orthographicSize >= farOrtho * 0.94f) : (cam.orthographicSize >= farOrtho);
            int childCount = tm.markers.transform.childCount;
            if (wantHide == _lastMarkersHidden && childCount == _lastMarkersChildCount && Time.unscaledTime < _lastMarkersCheck)
            {
                return;
            }
            _lastMarkersHidden = wantHide;
            _lastMarkersChildCount = childCount;
            _lastMarkersCheck = Time.unscaledTime + 0.20f;

            bool targetActive = !wantHide;
            Transform root = tm.markers.transform;
            for (int i = 0; i < childCount; i++)
            {
                Transform ch = root.GetChild(i);
                if (ch != null && ch.gameObject.activeSelf != targetActive)
                {
                    ch.gameObject.SetActive(targetActive);
                }
            }
        }

        private static string GetActiveMode(TilemapManager tm)
        {
            if (tm.tilemap != null && tm.tilemap.gameObject.activeInHierarchy) return "P";
            if (tm.originMap != null && tm.originMap.gameObject.activeInHierarchy) return "O";
            if (tm.faithMap != null && tm.faithMap.gameObject.activeInHierarchy) return "F";
            if (tm.groupMap != null && tm.groupMap.gameObject.activeInHierarchy) return "G";
            return "";
        }

        private static void EnsureContainer(TilemapManager tm)
        {
            if (_container != null) return;
            GameObject go = new GameObject("DoodleRU_MapLabelsCanvas");
            _labelObjIds.Add(go.GetInstanceID());

            _canvas = go.AddComponent<Canvas>();
            _canvas.renderMode = RenderMode.WorldSpace;
            _canvas.worldCamera = Camera.main;
            _canvas.overrideSorting = true;

            TilemapRenderer tr = tm.tilemap.GetComponent<TilemapRenderer>();
            if (tr != null)
            {
                _canvas.sortingLayerID = tr.sortingLayerID;
                _canvas.sortingOrder = tr.sortingOrder + 10;
            }
            else _canvas.sortingOrder = 10;

            RectTransform crt = go.GetComponent<RectTransform>();
            crt.position = new Vector3(0f, 0f, tm.tilemap.transform.position.z - 0.5f);
            crt.sizeDelta = new Vector2(100f, 100f);
            crt.localScale = new Vector3(CanvasScale, CanvasScale, 1f);

            _container = go.transform;
        }

        private static TextMeshProUGUI GetPooledLabel(int idx, TilemapManager tm)
        {
            while (_pool.Count <= idx)
            {
                GameObject go = new GameObject("MapLabel_" + _pool.Count);
                go.transform.SetParent(_container, false);
                _labelObjIds.Add(go.GetInstanceID());

                TextMeshProUGUI tmp = go.AddComponent<TextMeshProUGUI>();
                if (_labelPrimaryFont != null)
                {
                    tmp.font = _labelPrimaryFont;
                    if (_labelPrimaryMat != null) tmp.fontSharedMaterial = _labelPrimaryMat;
                }
                tmp.alignment = TextAlignmentOptions.Center;
                tmp.enableWordWrapping = false;
                tmp.overflowMode = TextOverflowModes.Overflow;
                tmp.enableAutoSizing = true;
                tmp.fontSizeMin = 0.8f;
                tmp.fontSizeMax = 200f;
                tmp.raycastTarget = false;
                tmp.margin = Vector4.zero;
                tmp.color = new Color(0.08f, 0.08f, 0.08f, 0.92f);

                CanvasGroup cg = go.AddComponent<CanvasGroup>();
                cg.interactable = false;
                cg.blocksRaycasts = false;
                cg.alpha = 1f;

                _pool.Add(tmp);
                _poolCg.Add(cg);
            }
            return _pool[idx];
        }

        private static int CompareLabelEntryDesc(LabelEntry a, LabelEntry b)
        {
            int ca = a.Tiles != null ? a.Tiles.Count : 0;
            int cb = b.Tiles != null ? b.Tiles.Count : 0;
            return cb.CompareTo(ca);
        }

        private static bool IsNeutralLabel(int id, string name)
        {
            if (id <= 0 || string.IsNullOrEmpty(name)) return true;
            if (string.Equals(name, "Land", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(name, "None", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static void RebuildLabels(TilemapManager tm, string mode)
        {
            if (!Plugin.MapNamesEnabled || string.IsNullOrEmpty(mode))
            {
                for (int i = 0; i < _pool.Count; i++)
                {
                    if (_pool[i] != null && _pool[i].gameObject.activeSelf)
                        _pool[i].gameObject.SetActive(false);
                }
                _boundKeys.Clear();
                _animating = false;
                return;
            }

            EnsureLabelFonts(tm);
            EnsureContainer(tm);

            bool forceAll = _forceGeoRefresh;
            _forceGeoRefresh = false;

            _rebuildGen++;
            _boundKeys.Clear();
            _rebuildEntries.Clear();
            if (mode == "P" && tm.nations != null && tm.nationTiles != null)
            {
                for (int i = 0; i < tm.nations.Count; i++)
                {
                    Nations n = tm.nations[i];
                    if (n == null || n.isDead || IsNeutralLabel(n.ID, n.name)) continue;
                    HashSet<Vector3Int> tiles;
                    if (tm.nationTiles.TryGetValue(n.ID, out tiles) && tiles != null && tiles.Count > 0)
                    {
                        LabelEntry e;
                        e.Key = "P:" + n.ID;
                        e.Name = n.name;
                        e.Tiles = tiles;
                        e.Dirty = forceAll || _dirtyNations.Contains(n.ID);
                        _rebuildEntries.Add(e);
                    }
                }
            }
            else if (mode == "O" && tm.origins != null && tm.originTiles != null)
            {
                for (int i = 0; i < tm.origins.Count; i++)
                {
                    Origins o = tm.origins[i];
                    if (o == null || IsNeutralLabel(o.ID, o.name)) continue;
                    HashSet<Vector3Int> tiles;
                    if (tm.originTiles.TryGetValue(o.ID, out tiles) && tiles != null && tiles.Count > 0)
                    {
                        LabelEntry e;
                        e.Key = "O:" + o.ID;
                        e.Name = o.name;
                        e.Tiles = tiles;
                        e.Dirty = forceAll || _dirtyNonPol;
                        _rebuildEntries.Add(e);
                    }
                }
            }
            else if (mode == "F" && tm.faiths != null && tm.faithTiles != null)
            {
                for (int i = 0; i < tm.faiths.Count; i++)
                {
                    Faiths f = tm.faiths[i];
                    if (f == null || f.isDead || IsNeutralLabel(f.ID, f.name)) continue;
                    HashSet<Vector3Int> tiles;
                    if (tm.faithTiles.TryGetValue(f.ID, out tiles) && tiles != null && tiles.Count > 0)
                    {
                        LabelEntry e;
                        e.Key = "F:" + f.ID;
                        e.Name = f.name;
                        e.Tiles = tiles;
                        e.Dirty = forceAll || _dirtyNonPol;
                        _rebuildEntries.Add(e);
                    }
                }
            }
            else if (mode == "G" && tm.groups != null && tm.groupTiles != null)
            {
                for (int i = 0; i < tm.groups.Count; i++)
                {
                    Group g = tm.groups[i];
                    if (g == null || IsNeutralLabel(g.ID, g.name)) continue;
                    HashSet<Vector3Int> tiles;
                    if (tm.groupTiles.TryGetValue(g.ID, out tiles) && tiles != null && tiles.Count > 0)
                    {
                        LabelEntry e;
                        e.Key = "G:" + g.ID;
                        e.Name = g.name;
                        e.Tiles = tiles;
                        e.Dirty = forceAll || _dirtyNonPol;
                        _rebuildEntries.Add(e);
                    }
                }
            }

            if (_rebuildEntries.Count > 1)
            {
                _rebuildEntries.Sort(CompareLabelEntryDesc);
            }

            int used = 0;
            for (int i = 0; i < _rebuildEntries.Count; i++)
            {
                LabelEntry e = _rebuildEntries[i];
                PlaceLabel(used++, e.Key, e.Name, e.Tiles, tm, e.Dirty);
            }

            _dirtyNations.Clear();
            _dirtyNonPol = false;

            for (int i = used; i < _pool.Count; i++)
            {
                if (_pool[i] != null && _pool[i].gameObject.activeSelf)
                    _pool[i].gameObject.SetActive(false);
            }

            if (_states.Count > used + 24)
            {
                _pruneKeys.Clear();
                foreach (KeyValuePair<string, LabelState> kvp in _states)
                {
                    if (_rebuildGen - kvp.Value.LastSeenGen > 4)
                        _pruneKeys.Add(kvp.Key);
                }
                for (int i = 0; i < _pruneKeys.Count; i++)
                    _states.Remove(_pruneKeys[i]);
            }

            if (used > 0 && used != _lastLoggedCount)
            {
                _lastLoggedCount = used;
                Plugin.Log.LogInfo("MapLabels rendered " + used + " labels (mode=" + mode + ")");
            }
        }

        private static readonly List<Vector3> _samplePts = new List<Vector3>(640);
        private static readonly List<Vector3> _clusterPts = new List<Vector3>(640);

        private static void CollectDeterministicSamples(HashSet<Vector3Int> tiles, Tilemap map, out double sumX, out double sumY)
        {
            _samplePts.Clear();
            sumX = 0;
            sumY = 0;

            int total = tiles.Count;
            if (total == 0) return;

            int gridStep = 1;
            if (total > 450)
            {
                gridStep = (int)Math.Ceiling(Math.Sqrt(total / 340.0));
                if (gridStep < 2) gridStep = 2;
                if (gridStep > 16) gridStep = 16;
            }

            foreach (Vector3Int cell in tiles)
            {
                if (gridStep == 1 || (((Math.Abs(cell.x) % gridStep) == 0) && ((Math.Abs(cell.y) % gridStep) == 0)))
                {
                    Vector3 wp = map.GetCellCenterWorld(cell);
                    _samplePts.Add(wp);
                    sumX += wp.x;
                    sumY += wp.y;
                }
            }

            if (_samplePts.Count < 24 && gridStep > 1)
            {
                _samplePts.Clear();
                sumX = 0;
                sumY = 0;
                foreach (Vector3Int cell in tiles)
                {
                    Vector3 wp = map.GetCellCenterWorld(cell);
                    _samplePts.Add(wp);
                    sumX += wp.x;
                    sumY += wp.y;
                }
            }
        }

        private static void PlaceLabel(int poolIdx, string entityKey, string rawName, HashSet<Vector3Int> tiles, TilemapManager tm, bool forceGeo)
        {
            LabelState prevSt;
            bool hasPrev = _states.TryGetValue(entityKey, out prevSt) && prevSt != null && prevSt.Initialized;
            if (prevSt == null)
            {
                prevSt = new LabelState();
                _states[entityKey] = prevSt;
            }

            Tilemap map = tm.tilemap;
            float zPos = map.transform.position.z - 0.5f;
            TextMeshProUGUI tmp = GetPooledLabel(poolIdx, tm);
            if (!tmp.gameObject.activeSelf) tmp.gameObject.SetActive(true);

            if (!string.Equals(prevSt.LastRawName, rawName, StringComparison.Ordinal) || string.IsNullOrEmpty(prevSt.UpperName))
            {
                prevSt.LastRawName = rawName;
                prevSt.UpperName = rawName.ToUpper();
            }
            if (!string.Equals(tmp.text, prevSt.UpperName, StringComparison.Ordinal))
            {
                tmp.text = prevSt.UpperName;
            }

            prevSt.LastSeenGen = _rebuildGen;
            while (_boundKeys.Count <= poolIdx) _boundKeys.Add(null);
            _boundKeys[poolIdx] = entityKey;

            bool needGeo = forceGeo || !hasPrev || prevSt.LastTileCount != tiles.Count;
            if (!needGeo)
            {
                ApplyLabelTransform(tmp, prevSt, zPos, true);
                return;
            }

            double sumX, sumY;
            CollectDeterministicSamples(tiles, map, out sumX, out sumY);

            int n = _samplePts.Count;
            if (n == 0) return;

            double mx = sumX / n;
            double my = sumY / n;

            Vector3 cellSz = map.cellSize;
            float unitW = Math.Max(0.05f, cszScale(map, cellSz));
            List<Vector3> activePts = _samplePts;
            Vector3 denseAnchor = new Vector3((float)mx, (float)my, 0f);
            double varTotal = 0;

            if (n > 8)
            {
                for (int i = 0; i < n; i++)
                {
                    double dx = _samplePts[i].x - mx;
                    double dy = _samplePts[i].y - my;
                    varTotal += dx * dx + dy * dy;
                }
                varTotal /= n;

                // Fast density probe (~28 * 90 = ~2500 checks instead of 32000) to locate mainland core
                double probeRadSq = Math.Max(unitW * unitW * 12.0, varTotal * 0.22);
                int bestIdx = 0;
                double bestScore = -1.0;
                int probeStep = Math.Max(1, n / 28);
                int jStep = Math.Max(1, n / 90);
                for (int i = 0; i < n; i += probeStep)
                {
                    Vector3 pi = _samplePts[i];
                    int neighbors = 0;
                    for (int j = 0; j < n; j += jStep)
                    {
                        double dx = _samplePts[j].x - pi.x;
                        double dy = _samplePts[j].y - pi.y;
                        if (dx * dx + dy * dy <= probeRadSq) neighbors++;
                    }
                    if (neighbors > bestScore)
                    {
                        bestScore = neighbors;
                        bestIdx = i;
                    }
                }
                denseAnchor = _samplePts[bestIdx];

                double keepRadSq = Math.Max(unitW * unitW * 36.0, varTotal * 2.0);
                _clusterPts.Clear();
                double cSumX = 0, cSumY = 0;
                for (int j = 0; j < n; j++)
                {
                    double dx = _samplePts[j].x - denseAnchor.x;
                    double dy = _samplePts[j].y - denseAnchor.y;
                    if (dx * dx + dy * dy <= keepRadSq)
                    {
                        _clusterPts.Add(_samplePts[j]);
                        cSumX += _samplePts[j].x;
                        cSumY += _samplePts[j].y;
                    }
                }

                if (_clusterPts.Count > 0 && _clusterPts.Count < n)
                {
                    activePts = _clusterPts;
                    mx = cSumX / activePts.Count;
                    my = cSumY / activePts.Count;
                }
            }

            int m = activePts.Count;
            double cxx = 0, cyy = 0, cxy = 0;
            for (int i = 0; i < m; i++)
            {
                double dx = activePts[i].x - mx;
                double dy = activePts[i].y - my;
                cxx += dx * dx;
                cyy += dy * dy;
                cxy += dx * dy;
            }
            cxx /= m;
            cyy /= m;
            cxy /= m;

            double trace = cxx + cyy;
            double diff = cxx - cyy;
            double biasedDiff = diff + 0.22 * trace;
            double angleRad = 0.5 * Math.Atan2(2.0 * cxy, biasedDiff);
            float angleDeg = (float)(angleRad * 180.0 / Math.PI);

            if (hasPrev)
            {
                if (angleDeg > 55f && prevSt.TgtAngle < -30f) angleDeg -= 180f;
                else if (angleDeg < -55f && prevSt.TgtAngle > 30f) angleDeg += 180f;
            }
            if (angleDeg > 36f) angleDeg = 36f;
            else if (angleDeg < -36f) angleDeg = -36f;
            angleRad = angleDeg * Math.PI / 180.0;

            double cosA = Math.Cos(angleRad);
            double sinA = Math.Sin(angleRad);

            double varMajor = 0, varMinor = 0;
            double minU = double.MaxValue, maxU = double.MinValue;
            double minV = double.MaxValue, maxV = double.MinValue;
            for (int i = 0; i < m; i++)
            {
                double dx = activePts[i].x - mx;
                double dy = activePts[i].y - my;
                double u = dx * cosA + dy * sinA;
                double v = -dx * sinA + dy * cosA;
                varMajor += u * u;
                varMinor += v * v;
                if (u < minU) minU = u;
                if (u > maxU) maxU = u;
                if (v < minV) minV = v;
                if (v > maxV) maxV = v;
            }

            double spanMajor = Math.Min(maxU - minU, 2.55 * Math.Sqrt(varMajor / m));
            double spanMinor = Math.Min(maxV - minV, 2.25 * Math.Sqrt(varMinor / m));

            float boxW = Math.Min(unitW * 38f, Math.Max(unitW * 2.4f, (float)spanMajor * 0.72f));
            float boxH = Math.Max(unitW * 1.15f, (float)spanMinor * 0.54f);
            if (boxH > boxW * 0.29f) boxH = boxW * 0.29f;
            if (boxH > unitW * 7.2f) boxH = unitW * 7.2f;
            int charLen = Math.Max(4, prevSt.UpperName != null ? prevSt.UpperName.Length : 4);
            float maxByLen = boxW * (2.1f / charLen);
            if (boxH > maxByLen) boxH = Math.Max(unitW * 1.05f, maxByLen);

            Vector3Int centerCell = map.WorldToCell(new Vector3((float)mx, (float)my, 0f));
            if (!tiles.Contains(centerCell) && m > 0)
            {
                double bestScore = double.MaxValue;
                Vector3 closest = activePts[0];
                for (int j = 0; j < m; j++)
                {
                    double dx = activePts[j].x - mx;
                    double dy = activePts[j].y - my;
                    double dSq = dx * dx + dy * dy;

                    double adx = activePts[j].x - denseAnchor.x;
                    double ady = activePts[j].y - denseAnchor.y;
                    double score = dSq + 0.18 * (adx * adx + ady * ady);
                    if (score < bestScore) { bestScore = score; closest = activePts[j]; }
                }

                mx = closest.x;
                my = closest.y;
            }

            prevSt.LastTileCount = tiles.Count;
            prevSt.TgtX = (float)mx;
            prevSt.TgtY = (float)my;
            prevSt.TgtAngle = angleDeg;
            prevSt.TgtW = boxW;
            prevSt.TgtH = boxH;

            if (!hasPrev)
            {
                prevSt.CurX = prevSt.TgtX;
                prevSt.CurY = prevSt.TgtY;
                prevSt.CurAngle = prevSt.TgtAngle;
                prevSt.CurW = prevSt.TgtW;
                prevSt.CurH = prevSt.TgtH;
                prevSt.Initialized = true;
            }
            else
            {
                _animating = true;
            }

            ApplyLabelTransform(tmp, prevSt, zPos, true);
        }

        private static void ApplyLabelTransform(TextMeshProUGUI tmp, LabelState st, float zPos, bool allowSizeRebuild)
        {
            RectTransform rt = tmp.rectTransform;
            float curW = st.CurW > 0.05f ? st.CurW : 0.05f;
            float curH = st.CurH > 0.05f ? st.CurH : 0.05f;

            // Keep sizeDelta + AutoSize static while animating via cheap Transform.localScale (avoids per-frame TMP mesh rebuild)
            bool needSize = !st.SizeInit;
            if (!needSize && allowSizeRebuild)
            {
                float ratio = curH / st.BaseH;
                float curAspect = curW / curH;
                float baseAspect = st.BaseW / st.BaseH;
                if (ratio < 0.72f || ratio > 1.38f || Math.Abs(curAspect - baseAspect) > baseAspect * 0.24f)
                {
                    needSize = true;
                }
            }

            if (needSize)
            {
                st.BaseW = curW;
                st.BaseH = curH;
                st.SizeInit = true;
                rt.localScale = Vector3.one;
                rt.sizeDelta = new Vector2(curW / CanvasScale, curH / CanvasScale);
                tmp.fontSizeMax = Math.Max(3.5f, (curH / CanvasScale) * 0.74f);
                tmp.fontSizeMin = 0.8f;
            }
            else
            {
                float s = curH / st.BaseH;
                rt.localScale = new Vector3(s, s, 1f);
            }

            rt.position = new Vector3(st.CurX, st.CurY, zPos);
            rt.rotation = Quaternion.Euler(0f, 0f, st.CurAngle);
        }

        private static void AnimateLabels(float zPos)
        {
            float dt = Math.Min(0.05f, Math.Max(0.005f, Time.unscaledDeltaTime));
            float alpha = (float)(1.0 - Math.Exp(-8.5 * dt));
            bool anyMoving = false;

            int count = Math.Min(_boundKeys.Count, _pool.Count);
            for (int i = 0; i < count; i++)
            {
                string key = _boundKeys[i];
                TextMeshProUGUI tmp = _pool[i];
                if (string.IsNullOrEmpty(key) || tmp == null || !tmp.gameObject.activeSelf) continue;

                LabelState st;
                if (!_states.TryGetValue(key, out st) || !st.Initialized) continue;

                float dx = st.TgtX - st.CurX;
                float dy = st.TgtY - st.CurY;
                float da = st.TgtAngle - st.CurAngle;
                float dw = st.TgtW - st.CurW;
                float dh = st.TgtH - st.CurH;

                if (Math.Abs(dx) > 0.005f || Math.Abs(dy) > 0.005f || Math.Abs(da) > 0.15f || Math.Abs(dw) > 0.01f || Math.Abs(dh) > 0.01f)
                {
                    st.CurX += dx * alpha;
                    st.CurY += dy * alpha;
                    st.CurAngle += da * alpha;
                    st.CurW += dw * alpha;
                    st.CurH += dh * alpha;
                    anyMoving = true;
                }
                else
                {
                    st.CurX = st.TgtX;
                    st.CurY = st.TgtY;
                    st.CurAngle = st.TgtAngle;
                    st.CurW = st.TgtW;
                    st.CurH = st.TgtH;
                }

                ApplyLabelTransform(tmp, st, zPos, false);
            }

            _animating = anyMoving;
        }

        private static float cszScale(Tilemap map, Vector3 csz)
        {
            return Math.Max(csz.x * Math.Abs(map.transform.lossyScale.x), csz.y * Math.Abs(map.transform.lossyScale.y));
        }
    }

    internal static class PoliticalTerrain
    {
        private static TilemapManager _tm;
        private static bool _needsRefresh = true;
        private static bool _dirtyO = true;
        private static bool _dirtyF = true;
        private static bool _dirtyG = true;
        private static readonly HashSet<Vector3Int> _pendingP = new HashSet<Vector3Int>();
        private static readonly HashSet<Vector3Int> _pendingO = new HashSet<Vector3Int>();
        private static readonly HashSet<Vector3Int> _pendingF = new HashSet<Vector3Int>();
        private static readonly HashSet<Vector3Int> _pendingG = new HashSet<Vector3Int>();
        private static readonly List<Vector3Int> _chunkKeys = new List<Vector3Int>(1024);
        private static readonly List<Vector3Int> _landKeys = new List<Vector3Int>(1024);
        private static int _cachedKeysDictCount = -1;
        private static bool _layerScanActive;
        private static char _layerScanMode = '\0';
        private static int _layerScanIndex;
        private static bool _terrainTaskActive;
        private static bool _terrainTaskToPastel;
        private static int _terrainTaskIndex;
        private static readonly Color[] _terrainPastelColors = new Color[8];
        private static char _lastActiveMode = '\0';
        private static int _lastDictCount;
        private static float _stableReadyTime;
        private static float _nextProbeTime;
        private static bool _hasProbeCell;
        private static Vector3Int _probeCell;
        private static bool _terrainPastelApplied;
        private static bool _origTerrainCaptured;
        private static readonly Color[] _origTerrainColors = new Color[8];
        private static readonly bool[] _hasOrigTerrainColor = new bool[8];
        private static bool _canBorder = true;
        private static Color _mountainCol = new Color(0.188f, 0.188f, 0.188f, 1f);
        private static Color _jungleCol = new Color(0.624f, 0.624f, 0.624f, 1f);
        private static Color _desertCol = new Color(0.898f, 0.898f, 0.898f, 1f);
        private static Color _forestCol = new Color(0.737f, 0.737f, 0.737f, 1f);
        private static Color _tundraCol = new Color(0.812f, 0.812f, 0.812f, 1f);

        internal static int DiplomacyFocusId;

        private static readonly FieldInfo FiCanBorder = AccessTools.Field(typeof(TilemapManager), "canBorder");
        private static readonly FieldInfo FiMountainCol = AccessTools.Field(typeof(TilemapManager), "mountainColor");
        private static readonly FieldInfo FiJungleCol = AccessTools.Field(typeof(TilemapManager), "jungleColor");
        private static readonly FieldInfo FiDesertCol = AccessTools.Field(typeof(TilemapManager), "desertColor");
        private static readonly FieldInfo FiForestCol = AccessTools.Field(typeof(TilemapManager), "forestColor");
        private static readonly FieldInfo FiTundraCol = AccessTools.Field(typeof(TilemapManager), "tundraColor");

        internal static bool BypassSetColorPrefix;
        private static readonly Dictionary<int, Color> _nationColors = new Dictionary<int, Color>(64);
        private static readonly Dictionary<int, Color> _originColors = new Dictionary<int, Color>(64);
        private static readonly Dictionary<int, Color> _faithColors = new Dictionary<int, Color>(64);
        private static readonly Dictionary<int, Color> _groupColors = new Dictionary<int, Color>(64);
        private static readonly Vector3Int[] _dirs = new Vector3Int[]
        {
            new Vector3Int(1, 0, 0), new Vector3Int(-1, 0, 0),
            new Vector3Int(0, 1, 0), new Vector3Int(0, -1, 0)
        };

        private static void SyncVanillaFields(TilemapManager tm)
        {
            if (tm == null) return;
            try
            {
                if (FiCanBorder != null) _canBorder = (bool)FiCanBorder.GetValue(tm);
                if (FiMountainCol != null) _mountainCol = (Color)FiMountainCol.GetValue(tm);
                if (FiJungleCol != null) _jungleCol = (Color)FiJungleCol.GetValue(tm);
                if (FiDesertCol != null) _desertCol = (Color)FiDesertCol.GetValue(tm);
                if (FiForestCol != null) _forestCol = (Color)FiForestCol.GetValue(tm);
                if (FiTundraCol != null) _tundraCol = (Color)FiTundraCol.GetValue(tm);
            }
            catch { }
        }

        internal static void ResetForScene()
        {
            _tm = null;
            _needsRefresh = true;
            _dirtyO = true;
            _dirtyF = true;
            _dirtyG = true;
            _pendingP.Clear();
            _pendingO.Clear();
            _pendingF.Clear();
            _pendingG.Clear();
            _chunkKeys.Clear();
            _landKeys.Clear();
            _cachedKeysDictCount = -1;
            _layerScanActive = false;
            _layerScanMode = '\0';
            _layerScanIndex = 0;
            _terrainTaskActive = false;
            _terrainTaskToPastel = false;
            _terrainTaskIndex = 0;
            _lastActiveMode = '\0';
            _lastDictCount = 0;
            _stableReadyTime = 0f;
            _nextProbeTime = 0f;
            _hasProbeCell = false;
            _terrainPastelApplied = false;
            _origTerrainCaptured = false;
            DiplomacyFocusId = 0;
            for (int i = 0; i < 8; i++) _hasOrigTerrainColor[i] = false;
            BypassSetColorPrefix = false;
            _nationColors.Clear();
            _originColors.Clear();
            _faithColors.Clear();
            _groupColors.Clear();
        }

        internal static void MarkRefresh()
        {
            _nationColors.Clear();
            _originColors.Clear();
            _faithColors.Clear();
            _groupColors.Clear();
            _hasProbeCell = false;
            _stableReadyTime = 0f;
            _needsRefresh = true;
            _dirtyO = true;
            _dirtyF = true;
            _dirtyG = true;
            _pendingP.Clear();
            _pendingO.Clear();
            _pendingF.Clear();
            _pendingG.Clear();
            _layerScanActive = false;
            _layerScanMode = '\0';
            _layerScanIndex = 0;
        }

        internal static void InvalidateColorCache()
        {
            _nationColors.Clear();
            _originColors.Clear();
            _faithColors.Clear();
            _groupColors.Clear();
        }

        internal static void ToggleDiplomacyFocus(TilemapManager tm, int nationId)
        {
            if (nationId <= 0 || DiplomacyFocusId == nationId)
            {
                DiplomacyFocusId = 0;
            }
            else
            {
                DiplomacyFocusId = nationId;
                if (tm != null && GetActiveLayerChar(tm) != 'P')
                {
                    tm.switchPolitical();
                }
            }
            _stableReadyTime = 0f;
            if (tm != null)
            {
                RefreshClaimedPoliticalTiles(tm);
            }
            else
            {
                _needsRefresh = true;
            }
        }

        internal static void RefreshNationTilesOnPolitical(TilemapManager tm, int nationId)
        {
            if (tm == null || tm.tilemap == null || tm.tileDataDict == null || tm.nationTiles == null || nationId <= 0) return;
            if (GetActiveLayerChar(tm) != 'P')
            {
                _needsRefresh = true;
                return;
            }
            HashSet<Vector3Int> tiles;
            if (!tm.nationTiles.TryGetValue(nationId, out tiles) || tiles == null || tiles.Count == 0) return;

            SyncVanillaFields(tm);
            bool usePol = Plugin.PoliticalTerrainEnabled;
            BypassSetColorPrefix = true;
            try
            {
                foreach (Vector3Int pos in tiles)
                {
                    TileData td;
                    if (tm.tileDataDict.TryGetValue(pos, out td) && td != null)
                    {
                        tm.tilemap.SetColor(pos, ComputeLayerColor(tm, pos, td, 'P', usePol));
                    }
                }
            }
            finally
            {
                BypassSetColorPrefix = false;
            }
        }

        private static void RefreshClaimedPoliticalTiles(TilemapManager tm)
        {
            if (tm == null || tm.tilemap == null || tm.tileDataDict == null) return;
            if (!Plugin.PoliticalTerrainEnabled || tm.nationTiles == null)
            {
                RefreshLayerTiles(tm, 'P');
                return;
            }
            _needsRefresh = false;
            SyncVanillaFields(tm);
            EnsureLayersAndOrder(tm, true);
            ApplyPastelTerrainMap(tm);
            InvalidateColorCache();

            BypassSetColorPrefix = true;
            try
            {
                foreach (KeyValuePair<int, HashSet<Vector3Int>> kv in tm.nationTiles)
                {
                    if (kv.Key <= 0 || kv.Value == null) continue;
                    foreach (Vector3Int pos in kv.Value)
                    {
                        TileData td;
                        if (tm.tileDataDict.TryGetValue(pos, out td) && td != null)
                        {
                            tm.tilemap.SetColor(pos, ComputeLayerColor(tm, pos, td, 'P', true));
                        }
                    }
                }
            }
            finally
            {
                BypassSetColorPrefix = false;
            }
        }

        private static char GetLayerMode(Tilemap map)
        {
            if (_tm == null || map == null) return '\0';
            if (map == _tm.tilemap) return 'P';
            if (map == _tm.originMap) return 'O';
            if (map == _tm.faithMap) return 'F';
            if (map == _tm.groupMap) return 'G';
            return '\0';
        }

        private static char GetActiveLayerChar(TilemapManager tm)
        {
            if (tm == null) return '\0';
            if (tm.tilemap != null && tm.tilemap.gameObject.activeInHierarchy) return 'P';
            if (tm.originMap != null && tm.originMap.gameObject.activeInHierarchy) return 'O';
            if (tm.faithMap != null && tm.faithMap.gameObject.activeInHierarchy) return 'F';
            if (tm.groupMap != null && tm.groupMap.gameObject.activeInHierarchy) return 'G';
            return '\0';
        }

        private static Tilemap GetLayerTilemap(TilemapManager tm, char mode)
        {
            if (tm == null) return null;
            if (mode == 'P') return tm.tilemap;
            if (mode == 'O') return tm.originMap;
            if (mode == 'F') return tm.faithMap;
            if (mode == 'G') return tm.groupMap;
            return null;
        }

        private static int GetLayerOwner(TileData td, char mode)
        {
            if (td == null) return 0;
            if (mode == 'P') return td.kingdomIndex;
            if (mode == 'O') return td.originIndex;
            if (mode == 'F') return td.faithIndex;
            if (mode == 'G') return td.groupIndex;
            return 0;
        }

        internal static bool IsTargetTilemap(Tilemap map)
        {
            if (!Plugin.PoliticalTerrainEnabled || BypassSetColorPrefix || _tm == null || map == null) return false;
            return GetLayerMode(map) != '\0';
        }

        internal static void OnSwitchPolitical(TilemapManager tm) { OnSwitchLayer(tm, 'P'); }
        internal static void OnSwitchOrigins(TilemapManager tm) { OnSwitchLayer(tm, 'O'); }
        internal static void OnSwitchFaiths(TilemapManager tm) { OnSwitchLayer(tm, 'F'); }
        internal static void OnSwitchGroups(TilemapManager tm) { OnSwitchLayer(tm, 'G'); }

        private static HashSet<Vector3Int> GetPendingSet(char mode)
        {
            if (mode == 'P') return _pendingP;
            if (mode == 'O') return _pendingO;
            if (mode == 'F') return _pendingF;
            if (mode == 'G') return _pendingG;
            return null;
        }

        private static bool IsLayerFullDirty(char mode)
        {
            if (mode == 'P') return _needsRefresh;
            if (mode == 'O') return _dirtyO;
            if (mode == 'F') return _dirtyF;
            if (mode == 'G') return _dirtyG;
            return false;
        }

        private static void SetLayerFullDirty(char mode, bool val)
        {
            if (mode == 'P') _needsRefresh = val;
            else if (mode == 'O') _dirtyO = val;
            else if (mode == 'F') _dirtyF = val;
            else if (mode == 'G') _dirtyG = val;
        }

        private static void QueueCellForInactiveLayer(char mode, Vector3Int pos)
        {
            if (IsLayerFullDirty(mode)) return;
            HashSet<Vector3Int> set = GetPendingSet(mode);
            if (set == null) return;
            if (set.Count >= 6000)
            {
                set.Clear();
                SetLayerFullDirty(mode, true);
                return;
            }
            set.Add(pos);
        }

        private static void EnsureCachedKeys(TilemapManager tm)
        {
            if (tm == null || tm.tileDataDict == null) return;
            int cnt = tm.tileDataDict.Count;
            if (_cachedKeysDictCount == cnt && _chunkKeys.Count == cnt) return;
            _cachedKeysDictCount = cnt;
            _chunkKeys.Clear();
            _landKeys.Clear();
            if (_chunkKeys.Capacity < cnt) _chunkKeys.Capacity = cnt;
            foreach (KeyValuePair<Vector3Int, TileData> kv in tm.tileDataDict)
            {
                _chunkKeys.Add(kv.Key);
                TileData td = kv.Value;
                if (td != null && td.terrainIndex != 3)
                {
                    _landKeys.Add(kv.Key);
                }
            }
        }

        private static void FlushPendingCells(TilemapManager tm, char mode)
        {
            if (tm == null || tm.tileDataDict == null) return;
            HashSet<Vector3Int> pending = GetPendingSet(mode);
            if (pending == null || pending.Count == 0) return;
            Tilemap targetMap = GetLayerTilemap(tm, mode);
            if (targetMap == null)
            {
                pending.Clear();
                return;
            }

            SyncVanillaFields(tm);
            EnsureLayersAndOrder(tm, Plugin.PoliticalTerrainEnabled);
            InvalidateColorCache();
            bool usePol = Plugin.PoliticalTerrainEnabled;
            BypassSetColorPrefix = true;
            try
            {
                foreach (Vector3Int pos in pending)
                {
                    TileData td;
                    if (tm.tileDataDict.TryGetValue(pos, out td) && td != null)
                    {
                        targetMap.SetColor(pos, ComputeLayerColor(tm, pos, td, mode, usePol));
                    }
                }
            }
            finally
            {
                BypassSetColorPrefix = false;
            }
            pending.Clear();
        }

        private static void StartLayerScan(TilemapManager tm, char mode, int immediateBudget)
        {
            if (tm == null || tm.tileDataDict == null || tm.tileDataDict.Count == 0) return;
            if (GetLayerTilemap(tm, mode) == null) return;

            EnsureCachedKeys(tm);
            SyncVanillaFields(tm);
            EnsureLayersAndOrder(tm, Plugin.PoliticalTerrainEnabled);
            InvalidateColorCache();

            _layerScanActive = true;
            _layerScanMode = mode;
            _layerScanIndex = 0;
            HashSet<Vector3Int> pending = GetPendingSet(mode);
            if (pending != null) pending.Clear();

            if (immediateBudget > 0)
            {
                StepLayerScan(tm, immediateBudget);
            }
        }

        private static void StepLayerScan(TilemapManager tm, int budget)
        {
            if (!_layerScanActive || tm == null || tm.tileDataDict == null)
            {
                _layerScanActive = false;
                return;
            }

            Tilemap targetMap = GetLayerTilemap(tm, _layerScanMode);
            if (targetMap == null)
            {
                _layerScanActive = false;
                return;
            }

            EnsureCachedKeys(tm);
            int total = _chunkKeys.Count;
            if (_layerScanIndex >= total)
            {
                _layerScanActive = false;
                SetLayerFullDirty(_layerScanMode, false);
                FlushPendingCells(tm, _layerScanMode);
                return;
            }

            int end = _layerScanIndex + budget;
            if (end > total) end = total;
            bool usePol = Plugin.PoliticalTerrainEnabled;

            BypassSetColorPrefix = true;
            try
            {
                for (int i = _layerScanIndex; i < end; i++)
                {
                    Vector3Int pos = _chunkKeys[i];
                    TileData td;
                    if (tm.tileDataDict.TryGetValue(pos, out td) && td != null)
                    {
                        targetMap.SetColor(pos, ComputeLayerColor(tm, pos, td, _layerScanMode, usePol));
                    }
                }
            }
            finally
            {
                BypassSetColorPrefix = false;
            }

            _layerScanIndex = end;
            if (_layerScanIndex >= total)
            {
                _layerScanActive = false;
                SetLayerFullDirty(_layerScanMode, false);
                FlushPendingCells(tm, _layerScanMode);
            }
        }

        private static void StartTerrainTask(TilemapManager tm, bool toPastel, int immediateBudget)
        {
            if (tm == null || tm.terrainMap == null || tm.tileDataDict == null) return;
            if (toPastel && _terrainPastelApplied) return;
            if (!toPastel && !_terrainPastelApplied) return;

            if (toPastel)
            {
                CaptureOriginalTerrainPalette(tm);
                if (!_origTerrainCaptured) return;
                Color parchment = new Color(0.91f, 0.88f, 0.78f, 1f);
                for (int i = 0; i < 8; i++)
                {
                    if (_hasOrigTerrainColor[i])
                    {
                        float blend = (i == 2 || i == 1) ? 0.30f : 0.48f;
                        _terrainPastelColors[i] = Color.Lerp(_origTerrainColors[i], parchment, blend);
                        _terrainPastelColors[i].a = _origTerrainColors[i].a;
                    }
                }
            }
            else if (!_origTerrainCaptured)
            {
                _terrainPastelApplied = false;
                return;
            }

            EnsureCachedKeys(tm);
            _terrainTaskActive = true;
            _terrainTaskToPastel = toPastel;
            _terrainTaskIndex = 0;

            if (immediateBudget > 0)
            {
                StepTerrainTask(tm, immediateBudget);
            }
        }

        private static void StepTerrainTask(TilemapManager tm, int budget)
        {
            if (!_terrainTaskActive || tm == null || tm.terrainMap == null || tm.tileDataDict == null)
            {
                _terrainTaskActive = false;
                return;
            }

            EnsureCachedKeys(tm);
            int total = _landKeys.Count;
            if (_terrainTaskIndex >= total)
            {
                _terrainTaskActive = false;
                _terrainPastelApplied = _terrainTaskToPastel;
                return;
            }

            int end = _terrainTaskIndex + budget;
            if (end > total) end = total;
            Color[] pal = _terrainTaskToPastel ? _terrainPastelColors : _origTerrainColors;

            for (int i = _terrainTaskIndex; i < end; i++)
            {
                Vector3Int pos = _landKeys[i];
                TileData td;
                if (tm.tileDataDict.TryGetValue(pos, out td) && td != null)
                {
                    int ti = td.terrainIndex;
                    if (ti >= 0 && ti < 8 && _hasOrigTerrainColor[ti])
                    {
                        tm.terrainMap.SetColor(pos, pal[ti]);
                    }
                }
            }

            _terrainTaskIndex = end;
            if (_terrainTaskIndex >= total)
            {
                _terrainTaskActive = false;
                _terrainPastelApplied = _terrainTaskToPastel;
            }
        }

        private static void OnSwitchLayer(TilemapManager tm, char mode)
        {
            if (tm == null) return;
            _tm = tm;
            _lastActiveMode = mode;
            EnsureLayersAndOrder(tm, Plugin.PoliticalTerrainEnabled);
            if (Plugin.PoliticalTerrainEnabled)
            {
                StartTerrainTask(tm, true, 12000);
                if (IsLayerFullDirty(mode))
                {
                    StartLayerScan(tm, mode, 4500);
                }
                else
                {
                    FlushPendingCells(tm, mode);
                }
            }
            else
            {
                StartTerrainTask(tm, false, 12000);
                if (tm.terrainMap != null && tm.terrainMap.gameObject.activeSelf)
                    tm.terrainMap.gameObject.SetActive(false);
            }
        }

        internal static void OnSwitchTerrain(TilemapManager tm)
        {
            DiplomacyFocusId = 0;
            _layerScanActive = false;
            if (tm != null && tm.terrainMap != null)
            {
                tm.terrainMap.color = Color.white;
                StartTerrainTask(tm, false, 12000);
            }
        }

        internal static void Tick(TilemapManager tm)
        {
            if (tm == null) return;
            if (tm != _tm)
            {
                _tm = tm;
                MarkRefresh();
                _lastActiveMode = '\0';
                _lastDictCount = 0;
                _cachedKeysDictCount = -1;
                _terrainTaskActive = false;
                _stableReadyTime = Time.unscaledTime + 0.03f;
                _nextProbeTime = 0f;
            }

            if (tm.loadScreen != null && tm.loadScreen.activeInHierarchy)
            {
                MarkRefresh();
                _lastDictCount = 0;
                _cachedKeysDictCount = -1;
                _terrainTaskActive = false;
                _stableReadyTime = Time.unscaledTime + 0.03f;
                return;
            }

            int dictCount = tm.tileDataDict != null ? tm.tileDataDict.Count : 0;
            if (dictCount != _lastDictCount)
            {
                _lastDictCount = dictCount;
                MarkRefresh();
                _cachedKeysDictCount = -1;
                _terrainTaskActive = false;
                _stableReadyTime = Time.unscaledTime + 0.03f;
                return;
            }

            char activeMode = GetActiveLayerChar(tm);
            if (activeMode != _lastActiveMode)
            {
                _lastActiveMode = activeMode;
                if (activeMode != '\0') EnsureLayersAndOrder(tm, Plugin.PoliticalTerrainEnabled);
            }
            else if (activeMode != '\0' && Plugin.PoliticalTerrainEnabled && tm.terrainMap != null && !tm.terrainMap.gameObject.activeSelf)
            {
                EnsureLayersAndOrder(tm, true);
            }

            if (dictCount == 0) return;

            if (Time.unscaledTime >= _stableReadyTime)
            {
                if (_terrainTaskActive)
                {
                    StepTerrainTask(tm, 20000);
                }
                else if (Plugin.PoliticalTerrainEnabled && activeMode != '\0' && !_terrainPastelApplied)
                {
                    StartTerrainTask(tm, true, 12000);
                }
            }

            if (activeMode == '\0') return;

            if (activeMode == 'P' && !_needsRefresh && !_layerScanActive && Plugin.PoliticalTerrainEnabled && Time.unscaledTime >= _nextProbeTime)
            {
                _nextProbeTime = Time.unscaledTime + 0.45f;
                if (!_hasProbeCell)
                {
                    int idx = 0;
                    int target = dictCount / 2;
                    foreach (KeyValuePair<Vector3Int, TileData> kv in tm.tileDataDict)
                    {
                        if (idx++ < target) continue;
                        if (kv.Value != null && kv.Value.kingdomIndex <= 0 && kv.Value.terrainIndex != 3 && tm.tilemap.HasTile(kv.Key))
                        {
                            _probeCell = kv.Key;
                            _hasProbeCell = true;
                            break;
                        }
                    }
                }
                if (_hasProbeCell)
                {
                    TileData ptd;
                    if (!tm.tileDataDict.TryGetValue(_probeCell, out ptd) || ptd == null || ptd.kingdomIndex > 0)
                    {
                        _hasProbeCell = false;
                    }
                    else if (tm.tilemap.GetColor(_probeCell).a > 0.05f)
                    {
                        _needsRefresh = true;
                        _pendingP.Clear();
                        _stableReadyTime = 0f;
                    }
                }
            }

            if (Time.unscaledTime >= _stableReadyTime)
            {
                if (_layerScanActive)
                {
                    if (_layerScanMode == activeMode)
                    {
                        StepLayerScan(tm, 7000);
                    }
                    else if (IsLayerFullDirty(activeMode))
                    {
                        StartLayerScan(tm, activeMode, 4500);
                    }
                    else
                    {
                        _layerScanActive = false;
                        FlushPendingCells(tm, activeMode);
                    }
                }
                else if (IsLayerFullDirty(activeMode))
                {
                    StartLayerScan(tm, activeMode, 4500);
                }
                else
                {
                    FlushPendingCells(tm, activeMode);
                }
            }
        }

        internal static void OnTileChanged(TilemapManager tm, Vector3Int loc)
        {
            if (!Plugin.PoliticalTerrainEnabled || tm == null || tm.tileDataDict == null) return;
            _tm = tm;
            char activeMode = GetActiveLayerChar(tm);

            Tilemap activeMap = GetLayerTilemap(tm, activeMode);
            if (activeMap != null)
            {
                BypassSetColorPrefix = true;
                try
                {
                    for (int dx = -2; dx <= 2; dx++)
                    {
                        int rem = 2 - Math.Abs(dx);
                        for (int dy = -rem; dy <= rem; dy++)
                        {
                            if (dx == 0 && dy == 0) continue;
                            Vector3Int nb = new Vector3Int(loc.x + dx, loc.y + dy, loc.z);
                            TileData ntd;
                            if (tm.tileDataDict.TryGetValue(nb, out ntd) && ntd != null && GetLayerOwner(ntd, activeMode) > 0)
                            {
                                activeMap.SetColor(nb, ComputeLayerColor(tm, nb, ntd, activeMode, true));
                            }
                        }
                    }
                }
                finally
                {
                    BypassSetColorPrefix = false;
                }
            }

            for (int dx = -2; dx <= 2; dx++)
            {
                int rem = 2 - Math.Abs(dx);
                for (int dy = -rem; dy <= rem; dy++)
                {
                    Vector3Int nb = (dx == 0 && dy == 0) ? loc : new Vector3Int(loc.x + dx, loc.y + dy, loc.z);
                    if (activeMode != 'P') QueueCellForInactiveLayer('P', nb);
                    if (activeMode != 'O') QueueCellForInactiveLayer('O', nb);
                    if (activeMode != 'F') QueueCellForInactiveLayer('F', nb);
                    if (activeMode != 'G') QueueCellForInactiveLayer('G', nb);
                }
            }
        }

        internal static void TransformTilemapSetColor(Tilemap map, Vector3Int pos, ref Color color)
        {
            if (_tm == null || _tm.tileDataDict == null) return;
            char mode = GetLayerMode(map);
            if (mode == '\0') return;
            TileData td;
            if (!_tm.tileDataDict.TryGetValue(pos, out td) || td == null) return;
            color = ComputeLayerColor(_tm, pos, td, mode, true);
        }

        private static void EnsureLayersAndOrder(TilemapManager tm, bool enableTerrainOverlay)
        {
            if (tm == null) return;
            if (tm.terrainMap != null)
            {
                if (tm.terrainMap.gameObject.activeSelf != enableTerrainOverlay)
                    tm.terrainMap.gameObject.SetActive(enableTerrainOverlay);
                tm.terrainMap.color = Color.white;
            }

            if (!enableTerrainOverlay || tm.terrainMap == null) return;

            TilemapRenderer terR = tm.terrainMap.GetComponent<TilemapRenderer>();
            if (terR == null) return;
            int baseOrder = terR.sortingOrder;
            int maxLayerOrder = baseOrder + 1;

            Tilemap[] maps = new Tilemap[] { tm.tilemap, tm.originMap, tm.faithMap, tm.groupMap };
            for (int i = 0; i < maps.Length; i++)
            {
                TilemapRenderer r = maps[i] != null ? maps[i].GetComponent<TilemapRenderer>() : null;
                if (r != null)
                {
                    if (r.sortingOrder <= baseOrder) r.sortingOrder = baseOrder + 1;
                    if (r.sortingOrder > maxLayerOrder) maxLayerOrder = r.sortingOrder;
                }
            }

            TilemapRenderer covR = tm.terrainCover != null ? tm.terrainCover.GetComponent<TilemapRenderer>() : null;
            if (covR != null && covR.sortingOrder <= maxLayerOrder) covR.sortingOrder = maxLayerOrder + 1;

            TilemapRenderer bioR = tm.biomeCover != null ? tm.biomeCover.GetComponent<TilemapRenderer>() : null;
            if (bioR != null && bioR.sortingOrder <= maxLayerOrder) bioR.sortingOrder = maxLayerOrder + 1;

            TilemapRenderer fortR = tm.fortMap != null ? tm.fortMap.GetComponent<TilemapRenderer>() : null;
            if (fortR != null && fortR.sortingOrder <= maxLayerOrder) fortR.sortingOrder = maxLayerOrder + 2;

            MapLabels.SyncSortingOrder(maxLayerOrder + 10);
        }

        private static void CaptureOriginalTerrainPalette(TilemapManager tm)
        {
            if (_origTerrainCaptured || tm == null || tm.terrainMap == null || tm.tileDataDict == null) return;
            int found = 0;
            bool flatColored = false;
            foreach (KeyValuePair<Vector3Int, TileData> kv in tm.tileDataDict)
            {
                TileData td = kv.Value;
                if (td == null) continue;
                int ti = td.terrainIndex;
                if (ti < 0 || ti >= 8 || _hasOrigTerrainColor[ti]) continue;
                Color c = tm.terrainMap.GetColor(kv.Key);
                if (ti == 0 && Math.Abs(c.r - 1f) < 0.02f && Math.Abs(c.g - 1f) < 0.02f && Math.Abs(c.b - 1f) < 0.02f)
                {
                    return;
                }
                if (ti == 0) flatColored = true;
                _origTerrainColors[ti] = c;
                _hasOrigTerrainColor[ti] = true;
                found++;
                if (found >= 7) break;
            }
            if (flatColored || found > 0) _origTerrainCaptured = true;
        }

        private static void ApplyPastelTerrainMap(TilemapManager tm)
        {
            StartTerrainTask(tm, true, 12000);
        }

        private static void RestoreOriginalTerrainMap(TilemapManager tm)
        {
            StartTerrainTask(tm, false, 12000);
        }

        private static Color GetLayerColor(TilemapManager tm, char mode, int id)
        {
            if (id <= 0) return Color.white;
            Color c;
            if (mode == 'P')
            {
                if (_nationColors.TryGetValue(id, out c)) return c;
                if (tm != null && tm.nations != null)
                {
                    for (int i = 0; i < tm.nations.Count; i++)
                    {
                        Nations n = tm.nations[i];
                        if (n != null && n.ID > 0) _nationColors[n.ID] = n.color;
                    }
                    if (_nationColors.TryGetValue(id, out c)) return c;
                }
            }
            else if (mode == 'O')
            {
                if (_originColors.TryGetValue(id, out c)) return c;
                if (tm != null && tm.origins != null)
                {
                    for (int i = 0; i < tm.origins.Count; i++)
                    {
                        Origins o = tm.origins[i];
                        if (o != null && o.ID > 0) _originColors[o.ID] = o.color;
                    }
                    if (_originColors.TryGetValue(id, out c)) return c;
                }
            }
            else if (mode == 'F')
            {
                if (_faithColors.TryGetValue(id, out c)) return c;
                if (tm != null && tm.faiths != null)
                {
                    for (int i = 0; i < tm.faiths.Count; i++)
                    {
                        Faiths f = tm.faiths[i];
                        if (f != null && f.ID > 0) _faithColors[f.ID] = f.color;
                    }
                    if (_faithColors.TryGetValue(id, out c)) return c;
                }
            }
            else if (mode == 'G')
            {
                if (_groupColors.TryGetValue(id, out c)) return c;
                if (tm != null && tm.groups != null)
                {
                    for (int i = 0; i < tm.groups.Count; i++)
                    {
                        Group g = tm.groups[i];
                        if (g != null && g.ID > 0) _groupColors[g.ID] = g.color;
                    }
                    if (_groupColors.TryGetValue(id, out c)) return c;
                }
            }
            return Color.white;
        }

        private static bool IsSameLayerAcrossNarrowRiver(Dictionary<Vector3Int, TileData> dict, Vector3Int pos, Vector3Int dir, char mode, int ownerId)
        {
            for (int step = 2; step <= 3; step++)
            {
                TileData jumpTd;
                if (!dict.TryGetValue(pos + dir * step, out jumpTd) || jumpTd == null) return false;
                if (jumpTd.terrainIndex == 3) continue;
                return GetLayerOwner(jumpTd, mode) == ownerId;
            }
            return false;
        }

        private static int GetBorderType(TilemapManager tm, Vector3Int pos, char mode, int ownerId)
        {
            bool outer = false;
            Dictionary<Vector3Int, TileData> dict = tm.tileDataDict;
            for (int d = 0; d < 4; d++)
            {
                TileData ntd;
                int nOwner = 0;
                if (!dict.TryGetValue(pos + _dirs[d], out ntd) || ntd == null || (nOwner = GetLayerOwner(ntd, mode)) <= 0)
                {
                    if (ntd != null && ntd.terrainIndex == 3 && IsSameLayerAcrossNarrowRiver(dict, pos, _dirs[d], mode, ownerId))
                    {
                        continue;
                    }
                    outer = true;
                }
                else if (nOwner != ownerId)
                {
                    return 2;
                }
            }
            return outer ? 1 : 0;
        }

        private static bool IsInnerBevelTile(TilemapManager tm, Vector3Int pos, char mode, int ownerId)
        {
            Dictionary<Vector3Int, TileData> dict = tm.tileDataDict;
            for (int d = 0; d < 4; d++)
            {
                Vector3Int nb = pos + _dirs[d];
                TileData ntd;
                if (dict.TryGetValue(nb, out ntd) && ntd != null && GetLayerOwner(ntd, mode) == ownerId)
                {
                    if (GetBorderType(tm, nb, mode, ownerId) != 0) return true;
                }
            }
            return false;
        }

        private static Color BoostSaturation(Color c, float amount)
        {
            float avg = (c.r + c.g + c.b) / 3f;
            return new Color(
                Mathf.Clamp01(avg + (c.r - avg) * amount),
                Mathf.Clamp01(avg + (c.g - avg) * amount),
                Mathf.Clamp01(avg + (c.b - avg) * amount),
                c.a);
        }

        private static Color ComputeDiplomacyColor(TilemapManager tm, int ownerId, out float fillAlpha)
        {
            if (ownerId == DiplomacyFocusId)
            {
                fillAlpha = 0.85f;
                return new Color(0.14f, 0.88f, 0.42f, 1f);
            }
            if (HistoryAutopilot.AreNationsAtWar(DiplomacyFocusId, ownerId))
            {
                fillAlpha = 0.85f;
                return new Color(0.92f, 0.16f, 0.16f, 1f);
            }
            Nations focusN = tm.brush != null ? tm.brush.GetNationByID(DiplomacyFocusId) : null;
            Nations otherN = tm.brush != null ? tm.brush.GetNationByID(ownerId) : null;
            if (focusN != null && otherN != null && focusN.group > 0 && focusN.group == otherN.group)
            {
                fillAlpha = 0.82f;
                return new Color(0.20f, 0.56f, 0.96f, 1f);
            }
            if (HistoryAutopilot.GetNationHostility(DiplomacyFocusId, ownerId) >= 1.0f)
            {
                fillAlpha = 0.80f;
                return new Color(0.94f, 0.60f, 0.16f, 1f);
            }
            if (focusN != null && otherN != null && ((focusN.faith > 0 && focusN.faith == otherN.faith) || (focusN.origin > 0 && focusN.origin == otherN.origin)))
            {
                fillAlpha = 0.62f;
                return new Color(0.32f, 0.72f, 0.78f, 1f);
            }
            fillAlpha = 0.42f;
            return new Color(0.56f, 0.58f, 0.62f, 1f);
        }

        private static Color ComputeLayerColor(TilemapManager tm, Vector3Int pos, TileData td, char mode, bool usePolTerrain)
        {
            if (td == null || td.terrainIndex == 3) return Color.clear;
            int ownerId = GetLayerOwner(td, mode);

            if (!usePolTerrain)
            {
                if (ownerId <= 0)
                {
                    switch (td.terrainIndex)
                    {
                        case 0: return Color.white;
                        case 1: return Color.gray;
                        case 2: return _mountainCol;
                        case 3: return Color.clear;
                        case 4: return _jungleCol;
                        case 5: return _desertCol;
                        case 6: return _forestCol;
                        case 7: return _tundraCol;
                        default: return Color.white;
                    }
                }
                Color vc = GetLayerColor(tm, mode, ownerId);
                if (_canBorder && GetBorderType(tm, pos, mode, ownerId) != 0)
                {
                    return new Color(vc.r * 0.8f, vc.g * 0.8f, vc.b * 0.8f, vc.a);
                }
                return vc;
            }

            if (ownerId <= 0) return Color.clear;

            float fillAlpha = 0.75f;
            Color bc;
            if (mode == 'P' && DiplomacyFocusId > 0)
            {
                bc = ComputeDiplomacyColor(tm, ownerId, out fillAlpha);
            }
            else
            {
                bc = BoostSaturation(GetLayerColor(tm, mode, ownerId), 1.16f);
                float lum = 0.299f * bc.r + 0.587f * bc.g + 0.114f * bc.b;
                if (lum < 0.48f) fillAlpha = 0.80f;
            }

            if (!_canBorder)
            {
                return new Color(bc.r, bc.g, bc.b, fillAlpha);
            }

            int bType = GetBorderType(tm, pos, mode, ownerId);
            if (bType == 2)
            {
                return new Color(bc.r * 0.16f, bc.g * 0.16f, bc.b * 0.16f, 1.0f);
            }
            if (bType == 1)
            {
                return new Color(bc.r * 0.22f, bc.g * 0.22f, bc.b * 0.22f, 1.0f);
            }
            if (IsInnerBevelTile(tm, pos, mode, ownerId))
            {
                return new Color(bc.r * 0.72f, bc.g * 0.72f, bc.b * 0.72f, Math.Max(0.88f, fillAlpha));
            }
            return new Color(bc.r, bc.g, bc.b, fillAlpha);
        }

        private static void RefreshLayerTiles(TilemapManager tm, char mode)
        {
            if (tm == null || tm.tileDataDict == null) return;
            if (GetLayerTilemap(tm, mode) == null) return;

            EnsureLayersAndOrder(tm, Plugin.PoliticalTerrainEnabled);
            if (Plugin.PoliticalTerrainEnabled)
            {
                StartTerrainTask(tm, true, 12000);
            }
            else
            {
                StartTerrainTask(tm, false, 12000);
            }
            SetLayerFullDirty(mode, true);
            StartLayerScan(tm, mode, 4500);
        }

        private static readonly float[,] CartoPaletteHsv = new float[,]
        {
            { 0.99f, 0.76f, 0.62f }, // Crimson Burgundy
            { 0.11f, 0.82f, 0.76f }, // Imperial Amber Gold
            { 0.41f, 0.72f, 0.46f }, // Deep Pine Emerald
            { 0.61f, 0.76f, 0.64f }, // Royal Cobalt Blue
            { 0.04f, 0.74f, 0.54f }, // Terracotta Bronze
            { 0.50f, 0.74f, 0.54f }, // Deep Petrol Teal
            { 0.78f, 0.64f, 0.54f }, // Dark Plum Violet
            { 0.14f, 0.72f, 0.64f }, // Mustard Ochre
            { 0.93f, 0.72f, 0.56f }, // Wine Claret
            { 0.36f, 0.66f, 0.42f }, // Dark Forest Green
            { 0.07f, 0.82f, 0.68f }, // Burnt Copper Orange
            { 0.56f, 0.72f, 0.60f }, // Prussian Slate Blue
            { 0.20f, 0.58f, 0.48f }, // Olive Moss (distinct from grass plains)
            { 0.67f, 0.68f, 0.58f }, // Deep Indigo
            { 0.02f, 0.82f, 0.70f }, // Brick Scarlet
            { 0.45f, 0.70f, 0.50f }, // Sea Spruce
            { 0.85f, 0.62f, 0.54f }, // Mulberry Purple
            { 0.09f, 0.66f, 0.52f }, // Umber Chestnut
            { 0.53f, 0.78f, 0.66f }, // Cerulean Bay
            { 0.96f, 0.68f, 0.46f }, // Dark Maroon
            { 0.16f, 0.68f, 0.56f }, // Antique Brass
            { 0.64f, 0.74f, 0.50f }, // Midnight Navy
            { 0.39f, 0.62f, 0.54f }, // Jade Malachite
            { 0.73f, 0.60f, 0.60f }  // Amethyst Slate
        };

        private static float ColorDistWeighted(Color a, Color b)
        {
            float dr = a.r - b.r;
            float dg = a.g - b.g;
            float db = a.b - b.b;
            float rgbDist = 2.2f * dr * dr + 4.0f * dg * dg + 2.8f * db * db;

            float ha, sa, va, hb, sb, vb;
            Color.RGBToHSV(a, out ha, out sa, out va);
            Color.RGBToHSV(b, out hb, out sb, out vb);
            float dh = Math.Abs(ha - hb);
            if (dh > 0.5f) dh = 1.0f - dh;
            float hueBonus = Math.Min(dh * 3.2f, 0.45f);
            return rgbDist + hueBonus;
        }

        internal static Color PickDistinctNationColor(TilemapManager tm)
        {
            Color best = Color.HSVToRGB(0.99f, 0.76f, 0.62f);
            float bestScore = float.MinValue;

            int parentId = (tm != null && tm.brush != null && tm.brush.nationSelected) ? tm.brush.selectedNation : 0;
            Color parentCol = Color.clear;
            bool hasParent = false;
            if (parentId > 0 && tm.brush != null)
            {
                Nations pn = tm.brush.GetNationByID(parentId);
                if (pn != null) { parentCol = pn.color; hasParent = true; }
            }

            int hoverId = 0;
            Color hoverCol = Color.clear;
            if (tm != null && tm.brush != null && tm.tilemap != null && tm.tileDataDict != null)
            {
                Vector3Int mcell = tm.tilemap.WorldToCell(tm.brush.mouseWorldPos);
                TileData mtd;
                if (tm.tileDataDict.TryGetValue(mcell, out mtd) && mtd != null && mtd.kingdomIndex > 0 && mtd.kingdomIndex != parentId)
                {
                    Nations hn = tm.brush.GetNationByID(mtd.kingdomIndex);
                    if (hn != null) { hoverId = hn.ID; hoverCol = hn.color; }
                }
            }

            int palCount = CartoPaletteHsv.GetLength(0);
            int palOffset = UnityEngine.Random.Range(0, palCount);

            // Sample all 24 curated deep cartographic hues (jittered slightly) + 28 broad natural HSV candidates
            for (int attempt = 0; attempt < 52; attempt++)
            {
                float h, s, v;
                if (attempt < palCount)
                {
                    int pi = (palOffset + attempt) % palCount;
                    h = (CartoPaletteHsv[pi, 0] + UnityEngine.Random.Range(-0.014f, 0.014f) + 1.0f) % 1.0f;
                    s = Mathf.Clamp(CartoPaletteHsv[pi, 1] + UnityEngine.Random.Range(-0.05f, 0.05f), 0.54f, 0.90f);
                    v = Mathf.Clamp(CartoPaletteHsv[pi, 2] + UnityEngine.Random.Range(-0.04f, 0.04f), 0.40f, 0.78f);
                }
                else
                {
                    // Broad sweep across natural hues while avoiding bright grass-greens (H 0.22..0.35 with high V)
                    h = UnityEngine.Random.Range(0f, 1f);
                    s = UnityEngine.Random.Range(0.58f, 0.88f);
                    if (h >= 0.21f && h <= 0.36f)
                    {
                        v = UnityEngine.Random.Range(0.38f, 0.52f); // deep olive/pine only
                    }
                    else
                    {
                        v = UnityEngine.Random.Range(0.42f, 0.74f);
                    }
                }

                Color cand = Color.HSVToRGB(h, s, v);
                if (tm == null || tm.nations == null || tm.nations.Count == 0)
                {
                    return cand;
                }

                float minDist = float.MaxValue;
                int sameFamilyCount = 0;
                for (int i = 0; i < tm.nations.Count; i++)
                {
                    Nations n = tm.nations[i];
                    if (n == null || n.ID <= 0 || n.isDead) continue;
                    float d = ColorDistWeighted(cand, n.color);
                    if (d < minDist) minDist = d;

                    float nh, ns, nv;
                    Color.RGBToHSV(n.color, out nh, out ns, out nv);
                    float dh = Math.Abs(h - nh);
                    if (dh > 0.5f) dh = 1.0f - dh;
                    if (dh < 0.055f) sameFamilyCount++;
                }

                float score = minDist - sameFamilyCount * 0.22f;

                // Ensure clear separation from grassy terrain background (approx RGB 0.44, 0.68, 0.32)
                float tr = cand.r - 0.44f;
                float tg = cand.g - 0.68f;
                float tb = cand.b - 0.32f;
                float tDist = 2.0f * tr * tr + 3.5f * tg * tg + 2.0f * tb * tb;
                if (tDist < 0.16f) score -= (0.16f - tDist) * 4.0f;

                if (hasParent)
                {
                    float pd = ColorDistWeighted(cand, parentCol);
                    if (pd < 0.70f) score -= (0.70f - pd) * 2.6f;
                }
                if (hoverId > 0)
                {
                    float hd = ColorDistWeighted(cand, hoverCol);
                    if (hd < 0.65f) score -= (0.65f - hd) * 2.2f;
                }

                if (score > bestScore)
                {
                    bestScore = score;
                    best = cand;
                }
            }
            return best;
        }

        internal static Color PickVibrantColor()
        {
            float h = UnityEngine.Random.Range(0f, 1f);
            float s = UnityEngine.Random.Range(0.58f, 0.88f);
            float v = (h >= 0.21f && h <= 0.36f)
                ? UnityEngine.Random.Range(0.38f, 0.54f)
                : UnityEngine.Random.Range(0.42f, 0.76f);
            return Color.HSVToRGB(h, s, v);
        }
    }

    internal static class WorldChronicle
    {
        internal struct Entry
        {
            public int Turn;
            public string RuText;
            public string EnText;
            public Color DotColor;
            public bool HasLoc;
            public float WorldX;
            public float WorldY;
        }

        private const int MaxEntries = 80;
        internal static readonly List<Entry> Entries = new List<Entry>(84);
        private static readonly Dictionary<long, int> _lastWarLogTurn = new Dictionary<long, int>();
        private static readonly Dictionary<long, int> _lastPeaceLogTurn = new Dictionary<long, int>();
        private static readonly Dictionary<long, int> _lastCityLogTurn = new Dictionary<long, int>();

        internal static void ResetForScene()
        {
            Entries.Clear();
            _lastWarLogTurn.Clear();
            _lastPeaceLogTurn.Clear();
            _lastCityLogTurn.Clear();
        }

        private static long PairKey(int a, int b)
        {
            int lo = a < b ? a : b;
            int hi = a < b ? b : a;
            return ((long)lo << 32) | (uint)hi;
        }

        internal static void AddEvent(int turn, string ruText, string enText, Color col, float wx, float wy, bool hasLoc)
        {
            if (Entries.Count >= MaxEntries) Entries.RemoveAt(0);
            Entry e = new Entry();
            e.Turn = Math.Max(0, turn);
            e.RuText = ruText;
            e.EnText = enText;
            e.DotColor = col;
            e.HasLoc = hasLoc;
            e.WorldX = wx;
            e.WorldY = wy;
            Entries.Add(e);
        }

        internal static void AddEraEvent(int turn, EraPresetId id)
        {
            string ruName = id == EraPresetId.Early ? "Ранняя эпоха" : (id == EraPresetId.Middle ? "Средняя эпоха" : "Поздняя эпоха");
            string enName = id == EraPresetId.Early ? "Early Era" : (id == EraPresetId.Middle ? "Middle Era" : "Late Era");
            AddEvent(turn, "Наступила " + ruName, enName + " began", new Color(0.95f, 0.80f, 0.25f, 1f), 0f, 0f, false);
        }

        internal static void AddWarStartEvent(TilemapManager tm, int turn, int attackerId, int defenderId, float wx, float wy)
        {
            long key = PairKey(attackerId, defenderId);
            int lastT;
            if (_lastWarLogTurn.TryGetValue(key, out lastT) && (turn - lastT) < 12) return;
            _lastWarLogTurn[key] = turn;

            Nations na = (tm != null && tm.brush != null) ? tm.brush.GetNationByID(attackerId) : null;
            Nations nd = (tm != null && tm.brush != null) ? tm.brush.GetNationByID(defenderId) : null;
            string n1 = na != null && !string.IsNullOrEmpty(na.name) ? na.name : ("#" + attackerId);
            string n2 = nd != null && !string.IsNullOrEmpty(nd.name) ? nd.name : ("#" + defenderId);
            Color col = na != null ? na.color : new Color(0.92f, 0.22f, 0.22f, 1f);
            AddEvent(turn, "Война: " + n1 + " vs " + n2, "War: " + n1 + " vs " + n2, col, wx, wy, true);
        }

        internal static void AddFallEvent(int turn, Nations n)
        {
            if (n == null) return;
            string nm = !string.IsNullOrEmpty(n.name) ? n.name : ("#" + n.ID);
            AddEvent(turn, "Пала держава " + nm, nm + " collapsed", n.color, 0f, 0f, false);
        }

        internal static void AddRebellionEvent(int turn, Nations rebel, Nations parent, float wx, float wy)
        {
            if (rebel == null) return;
            string rn = !string.IsNullOrEmpty(rebel.name) ? rebel.name : ("#" + rebel.ID);
            string pn = (parent != null && !string.IsNullOrEmpty(parent.name)) ? parent.name : "?";
            AddEvent(turn, "Восстание: " + rn + " от " + pn, "Rebellion: " + rn + " split from " + pn, rebel.color, wx, wy, true);
        }

        internal static void AddPeaceEvent(TilemapManager tm, int turn, int idA, int idB)
        {
            if (tm == null || tm.brush == null || tm.nationTiles == null) return;
            Nations na = tm.brush.GetNationByID(idA);
            Nations nb = tm.brush.GetNationByID(idB);
            if (na == null || nb == null || na.isDead || nb.isDead) return;
            HashSet<Vector3Int> ta, tb;
            int ca = (tm.nationTiles.TryGetValue(idA, out ta) && ta != null) ? ta.Count : 0;
            int cb = (tm.nationTiles.TryGetValue(idB, out tb) && tb != null) ? tb.Count : 0;
            if (ca < 20 || cb < 20) return;

            long key = PairKey(idA, idB);
            int lastP;
            if (_lastPeaceLogTurn.TryGetValue(key, out lastP) && (turn - lastP) < 12) return;
            _lastPeaceLogTurn[key] = turn;

            AddEvent(turn, "Мирный договор: " + na.name + " и " + nb.name, "Peace treaty: " + na.name + " & " + nb.name, new Color(0.50f, 0.85f, 0.62f, 1f), 0f, 0f, false);
        }

        internal static void AddCityCaptureEvent(TilemapManager tm, int turn, int attackerId, int defenderId, float wx, float wy, bool isCapital)
        {
            if (tm == null || tm.brush == null) return;
            if (!isCapital)
            {
                long key = PairKey(attackerId, defenderId);
                int lastC;
                if (_lastCityLogTurn.TryGetValue(key, out lastC) && (turn - lastC) < 6) return;
                _lastCityLogTurn[key] = turn;
            }

            Nations na = tm.brush.GetNationByID(attackerId);
            Nations nd = tm.brush.GetNationByID(defenderId);
            if (na == null || nd == null) return;
            if (isCapital)
            {
                AddEvent(turn, "Пала столица " + nd.name + "! Взята " + na.name, na.name + " captured " + nd.name + "'s capital!", new Color(0.98f, 0.72f, 0.18f, 1f), wx, wy, true);
            }
            else
            {
                AddEvent(turn, "Взят город " + nd.name + ": " + na.name, na.name + " captured a city from " + nd.name, na.color, wx, wy, true);
            }
        }

        internal static void AddAllianceFormedEvent(int turn, Group grp, Nations a, Nations b)
        {
            if (grp == null || a == null || b == null) return;
            AddEvent(turn, "Союз «" + grp.name + "»: " + a.name + " + " + b.name, "Alliance «" + grp.name + "»: " + a.name + " & " + b.name, grp.color, 0f, 0f, false);
        }

        internal static void AddAllianceJoinedEvent(int turn, Group grp, Nations n)
        {
            if (grp == null || n == null) return;
            AddEvent(turn, n.name + " вступила в «" + grp.name + "»", n.name + " joined «" + grp.name + "»", grp.color, 0f, 0f, false);
        }
    }

    internal static class WorldUI
    {
        private struct NationStat
        {
            public int ID;
            public string Name;
            public Color Col;
            public int Tiles;
            public int Cities;
            public bool AtWar;
            public string GroupName;
            public float CenterX;
            public float CenterY;
            public bool HasCenter;
        }

        private static TilemapManager _tm;
        private static bool _panelOpen;
        private static int _activeTab; // 0 = Top-10, 1 = Chronicle
        private static bool _tooltipEnabled;
        internal static bool IsTooltipEnabled { get { return _tooltipEnabled; } }
        private static Vector2 _scrollPos;
        private static int _hoveredNationId;

        private static float _nextStatsTime;
        private static readonly List<NationStat> _stats = new List<NationStat>(48);
        private static readonly Dictionary<int, int> _cityCountById = new Dictionary<int, int>(48);
        private static readonly Dictionary<int, string> _faithNameById = new Dictionary<int, string>(32);
        private static readonly Dictionary<int, string> _originNameById = new Dictionary<int, string>(32);
        private static readonly Dictionary<int, string> _groupNameById = new Dictionary<int, string>(32);

        private static Rect _barRect;
        private static Rect _panelRect;
        private static Rect _bannerRect;
        private static bool _stylesInit;
        private static Texture2D _texBgDark;
        private static Texture2D _texBgRow;
        private static Texture2D _texBgHeader;
        private static Texture2D _texBgBtn;
        private static Texture2D _texBgBtnAct;
        private static Texture2D _texBorder;
        private static Texture2D _texWhite;
        private static GUIStyle _lblTitle;
        private static GUIStyle _lblNormal;
        private static GUIStyle _lblSmall;
        private static GUIStyle _lblBold;
        private static GUIStyle _btnStyle;
        private static GUIStyle _btnActStyle;

        private static GameObject _blockerBar;
        private static GameObject _blockerPanel;
        private static GameObject _blockerBanner;
        private static RectTransform _blockerBarRt;
        private static RectTransform _blockerPanelRt;
        private static RectTransform _blockerBannerRt;
        private static Canvas _blockerCanvas;
        private static Rect _lastBarSynced;
        private static Rect _lastPanelSynced;
        private static Rect _lastBannerSynced;
        private static bool _lastBarVis;
        private static bool _lastPanelVis;
        private static bool _lastBannerVis;

        private static Vector3Int _lastTipCell;
        private static int _lastTipTurn = -1;
        private static int _lastTipDipId = -1;
        private static bool _lastTipRu;
        private static bool _lastTipValid;
        private static bool _lastTipHasOwner;
        private static Color _lastTipSwatch;
        private static string _lastTipHeader;
        private static string _lastTipBody;

        internal static void LoadPrefs()
        {
            _tooltipEnabled = PlayerPrefs.GetInt(Plugin.PrefTooltipKey, 0) != 0;
        }

        private static void ToggleTooltip()
        {
            _tooltipEnabled = !_tooltipEnabled;
            PlayerPrefs.SetInt(Plugin.PrefTooltipKey, _tooltipEnabled ? 1 : 0);
            PlayerPrefs.Save();
            _lastTipTurn = -1;
        }

        internal static void ResetForScene()
        {
            _tm = null;
            _panelOpen = false;
            _hoveredNationId = 0;
            _tooltipEnabled = PlayerPrefs.GetInt(Plugin.PrefTooltipKey, 0) != 0;
            _nextStatsTime = 0f;
            _stats.Clear();
            _cityCountById.Clear();
            _faithNameById.Clear();
            _originNameById.Clear();
            _groupNameById.Clear();
            _barRect = Rect.zero;
            _panelRect = Rect.zero;
            _bannerRect = Rect.zero;
            _blockerBar = null;
            _blockerPanel = null;
            _blockerBanner = null;
            _blockerBarRt = null;
            _blockerPanelRt = null;
            _blockerBannerRt = null;
            _blockerCanvas = null;
            _lastBarSynced = Rect.zero;
            _lastPanelSynced = Rect.zero;
            _lastBannerSynced = Rect.zero;
            _lastBarVis = false;
            _lastPanelVis = false;
            _lastBannerVis = false;
            _lastTipTurn = -1;
            _lastTipValid = false;
        }

        private static Texture2D MakeTex(Color c)
        {
            Texture2D t = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            t.hideFlags = HideFlags.HideAndDontSave;
            t.SetPixel(0, 0, c);
            t.Apply();
            return t;
        }

        private static void EnsureStyles()
        {
            if (_stylesInit && _texBgDark != null) return;
            _texBgDark = MakeTex(new Color(0.09f, 0.11f, 0.15f, 0.92f));
            _texBgRow = MakeTex(new Color(0.14f, 0.17f, 0.23f, 0.88f));
            _texBgHeader = MakeTex(new Color(0.13f, 0.15f, 0.20f, 0.96f));
            _texBgBtn = MakeTex(new Color(0.17f, 0.20f, 0.27f, 0.94f));
            _texBgBtnAct = MakeTex(new Color(0.20f, 0.48f, 0.34f, 0.96f));
            _texBorder = MakeTex(new Color(0.35f, 0.40f, 0.48f, 0.85f));
            _texWhite = MakeTex(Color.white);

            _lblTitle = new GUIStyle(GUI.skin.label);
            _lblTitle.fontSize = 14;
            _lblTitle.fontStyle = FontStyle.Bold;
            _lblTitle.normal.textColor = new Color(0.96f, 0.95f, 0.89f, 1f);
            _lblTitle.alignment = TextAnchor.MiddleLeft;

            _lblBold = new GUIStyle(GUI.skin.label);
            _lblBold.fontSize = 13;
            _lblBold.fontStyle = FontStyle.Bold;
            _lblBold.normal.textColor = new Color(0.95f, 0.95f, 0.95f, 1f);
            _lblBold.wordWrap = true;

            _lblNormal = new GUIStyle(GUI.skin.label);
            _lblNormal.fontSize = 12;
            _lblNormal.normal.textColor = new Color(0.88f, 0.90f, 0.93f, 1f);
            _lblNormal.wordWrap = true;

            _lblSmall = new GUIStyle(GUI.skin.label);
            _lblSmall.fontSize = 11;
            _lblSmall.normal.textColor = new Color(0.70f, 0.74f, 0.80f, 1f);
            _lblSmall.wordWrap = true;

            _btnStyle = new GUIStyle(GUI.skin.button);
            _btnStyle.fontSize = 12;
            _btnStyle.fontStyle = FontStyle.Bold;
            _btnStyle.normal.background = _texBgBtn;
            _btnStyle.hover.background = _texBgRow;
            _btnStyle.active.background = _texBgHeader;
            _btnStyle.normal.textColor = new Color(0.94f, 0.94f, 0.92f, 1f);
            _btnStyle.hover.textColor = Color.white;
            _btnStyle.border = new RectOffset(2, 2, 2, 2);

            _btnActStyle = new GUIStyle(_btnStyle);
            _btnActStyle.normal.background = _texBgBtnAct;
            _btnActStyle.hover.background = _texBgBtnAct;
            _btnActStyle.normal.textColor = Color.white;

            _stylesInit = true;
        }

        private static bool IsInputBusy(TilemapManager tm)
        {
            if (tm == null) return true;
            if (tm.loadScreen != null && tm.loadScreen.activeInHierarchy) return true;
            if (tm.nameCity != null && tm.nameCity.activeInHierarchy) return true;
            if (tm.card != null)
            {
                if (tm.card.NewNationInput != null && tm.card.NewNationInput.activeInHierarchy) return true;
                if (tm.card.NewFaithInput != null && tm.card.NewFaithInput.activeInHierarchy) return true;
            }
            if (tm.esc != null)
            {
                if (tm.esc.isSaving || tm.esc.isTyping || tm.esc.isRenaming || tm.esc.isLeadering ||
                    tm.esc.isCreating || tm.esc.isCitying || tm.esc.isFaithing || tm.esc.isReFaithing || tm.esc.isReOrigining)
                {
                    return true;
                }
            }
            EventSystem es = EventSystem.current;
            if (es != null && es.currentSelectedGameObject != null)
            {
                if (es.currentSelectedGameObject.GetComponent<TMP_InputField>() != null ||
                    es.currentSelectedGameObject.GetComponent<InputField>() != null)
                {
                    return true;
                }
            }
            return false;
        }

        private static bool IsAnyMenuOpen(TilemapManager tm)
        {
            if (tm == null) return true;
            if (tm.loadScreen != null && tm.loadScreen.activeInHierarchy) return true;
            if (tm.esc != null)
            {
                if ((tm.esc.exitMenu != null && tm.esc.exitMenu.activeInHierarchy) ||
                    (tm.esc.saveMenu != null && tm.esc.saveMenu.activeInHierarchy) ||
                    (tm.esc.loadMenu != null && tm.esc.loadMenu.activeInHierarchy) ||
                    (tm.esc.weightMenu != null && tm.esc.weightMenu.activeInHierarchy) ||
                    (tm.esc.settingsMenu != null && tm.esc.settingsMenu.activeInHierarchy) ||
                    (tm.esc.sceneMenu != null && tm.esc.sceneMenu.activeInHierarchy) ||
                    (tm.esc.aysDesk != null && tm.esc.aysDesk.activeInHierarchy) ||
                    (tm.esc.aysMain != null && tm.esc.aysMain.activeInHierarchy))
                {
                    return true;
                }
            }
            if (tm.card != null)
            {
                if ((tm.card.deadList != null && tm.card.deadList.activeInHierarchy) ||
                    (tm.card.deadFaithList != null && tm.card.deadFaithList.activeInHierarchy) ||
                    (tm.card.ays != null && tm.card.ays.activeInHierarchy))
                {
                    return true;
                }
            }
            return false;
        }

        internal static bool IsMouseOverUiRect()
        {
            if (CleanScreenMode.Active || _tm == null || IsAnyMenuOpen(_tm)) return false;
            Vector2 guiPos = new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
            if (_barRect.width > 0f && _barRect.Contains(guiPos)) return true;
            if (_panelOpen && _panelRect.width > 0f && _panelRect.Contains(guiPos)) return true;
            if (PoliticalTerrain.DiplomacyFocusId > 0 && _bannerRect.width > 0f && _bannerRect.Contains(guiPos)) return true;
            return false;
        }

        private static GameObject CreateBlockerObject(Transform parent, string name, out RectTransform rt)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.SetAsLastSibling();
            rt = go.AddComponent<RectTransform>();
            Image img = go.AddComponent<Image>();
            img.color = Color.clear;
            img.raycastTarget = true;
            go.SetActive(false);
            return go;
        }

        private static bool RectDiff(Rect a, Rect b)
        {
            return Math.Abs(a.x - b.x) > 0.5f || Math.Abs(a.y - b.y) > 0.5f ||
                   Math.Abs(a.width - b.width) > 0.5f || Math.Abs(a.height - b.height) > 0.5f;
        }

        private static void SyncBlockerRect(GameObject go, RectTransform rt, Rect guiRect, bool active, ref Rect lastSynced, ref bool lastVis)
        {
            if (go == null || rt == null || _blockerCanvas == null) return;
            bool wantVis = active && guiRect.width > 0f && guiRect.height > 0f;
            if (!wantVis)
            {
                if (lastVis || go.activeSelf) go.SetActive(false);
                lastVis = false;
                return;
            }
            if (!lastVis || !go.activeSelf)
            {
                go.SetActive(true);
                lastVis = true;
                lastSynced = Rect.zero;
            }
            if (!RectDiff(guiRect, lastSynced)) return;
            lastSynced = guiRect;

            RectTransform canvasRt = _blockerCanvas.GetComponent<RectTransform>();
            if (canvasRt == null) return;
            Camera uiCam = _blockerCanvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : _blockerCanvas.worldCamera;
            Vector2 screenBL = new Vector2(guiRect.x, Screen.height - (guiRect.y + guiRect.height));
            Vector2 screenTR = new Vector2(guiRect.x + guiRect.width, Screen.height - guiRect.y);
            Vector2 localBL, localTR;
            if (RectTransformUtility.ScreenPointToLocalPointInRectangle(canvasRt, screenBL, uiCam, out localBL) &&
                RectTransformUtility.ScreenPointToLocalPointInRectangle(canvasRt, screenTR, uiCam, out localTR))
            {
                rt.anchorMin = new Vector2(0.5f, 0.5f);
                rt.anchorMax = new Vector2(0.5f, 0.5f);
                rt.pivot = new Vector2(0f, 0f);
                rt.anchoredPosition = localBL;
                rt.sizeDelta = new Vector2(Math.Max(1f, localTR.x - localBL.x), Math.Max(1f, localTR.y - localBL.y));
            }
        }

        private static void SyncBlockers()
        {
            if (_tm == null || _tm.card == null || _tm.card.turnText == null) return;
            if (_blockerCanvas == null)
            {
                _blockerCanvas = _tm.card.turnText.GetComponentInParent<Canvas>();
                if (_blockerCanvas != null)
                {
                    _blockerBar = CreateBlockerObject(_blockerCanvas.transform, "DoodleRU_BarBlocker", out _blockerBarRt);
                    _blockerPanel = CreateBlockerObject(_blockerCanvas.transform, "DoodleRU_PanelBlocker", out _blockerPanelRt);
                    _blockerBanner = CreateBlockerObject(_blockerCanvas.transform, "DoodleRU_BannerBlocker", out _blockerBannerRt);
                }
            }
            bool visible = !CleanScreenMode.Active && !IsAnyMenuOpen(_tm);
            SyncBlockerRect(_blockerBar, _blockerBarRt, _barRect, visible, ref _lastBarSynced, ref _lastBarVis);
            SyncBlockerRect(_blockerPanel, _blockerPanelRt, _panelRect, visible && _panelOpen, ref _lastPanelSynced, ref _lastPanelVis);
            SyncBlockerRect(_blockerBanner, _blockerBannerRt, _bannerRect, visible && PoliticalTerrain.DiplomacyFocusId > 0, ref _lastBannerSynced, ref _lastBannerVis);
        }

        private static void UpdateHoveredNation(TilemapManager tm)
        {
            _hoveredNationId = 0;
            if (CleanScreenMode.Active || tm == null || tm.tilemap == null || tm.tileDataDict == null) return;
            if (IsMouseOverUiRect()) return;
            Camera cam = Camera.main;
            if (cam == null) return;
            Vector3 wp = cam.ScreenToWorldPoint(Input.mousePosition);
            Vector3Int cell = tm.tilemap.WorldToCell(wp);
            TileData td;
            if (tm.tileDataDict.TryGetValue(cell, out td) && td != null && td.terrainIndex != 3 && td.kingdomIndex > 0)
            {
                _hoveredNationId = td.kingdomIndex;
            }
        }

        internal static void Tick(TilemapManager tm)
        {
            _tm = tm;
            if (tm == null) return;
            SyncBlockers();

            if (PoliticalTerrain.DiplomacyFocusId > 0 && tm.brush != null)
            {
                Nations fn = tm.brush.GetNationByID(PoliticalTerrain.DiplomacyFocusId);
                if (fn == null || fn.isDead)
                {
                    PoliticalTerrain.ToggleDiplomacyFocus(tm, 0);
                }
            }

            if (IsInputBusy(tm) || IsAnyMenuOpen(tm)) return;

            UpdateHoveredNation(tm);

            if (!CleanScreenMode.Active)
            {
                if (Input.GetKeyDown(KeyCode.Tab))
                {
                    _panelOpen = !_panelOpen;
                    if (_panelOpen) _nextStatsTime = 0f;
                }
                if (Input.GetKeyDown(KeyCode.T))
                {
                    ToggleTooltip();
                }
                if (Input.GetKeyDown(KeyCode.J))
                {
                    int targetId = _hoveredNationId > 0 ? _hoveredNationId : ((tm.brush != null && tm.brush.nationSelected) ? tm.brush.selectedNation : 0);
                    if (PoliticalTerrain.DiplomacyFocusId > 0 && (targetId == 0 || targetId == PoliticalTerrain.DiplomacyFocusId))
                        PoliticalTerrain.ToggleDiplomacyFocus(tm, 0);
                    else if (targetId > 0)
                        PoliticalTerrain.ToggleDiplomacyFocus(tm, targetId);
                }
            }
        }

        private static void RefreshNameMaps(TilemapManager tm)
        {
            _faithNameById.Clear();
            _originNameById.Clear();
            _groupNameById.Clear();

            if (tm.faiths != null)
            {
                for (int i = 0; i < tm.faiths.Count; i++)
                {
                    Faiths f = tm.faiths[i];
                    if (f != null && f.ID > 0) _faithNameById[f.ID] = f.name;
                }
            }
            if (tm.origins != null)
            {
                for (int i = 0; i < tm.origins.Count; i++)
                {
                    Origins o = tm.origins[i];
                    if (o != null && o.ID > 0) _originNameById[o.ID] = o.name;
                }
            }
            if (tm.groups != null)
            {
                for (int i = 0; i < tm.groups.Count; i++)
                {
                    Group g = tm.groups[i];
                    if (g != null && g.ID > 0) _groupNameById[g.ID] = g.name;
                }
            }
        }

        private static void RefreshStatsIfNeeded(TilemapManager tm)
        {
            if (tm == null) return;
            if (!_panelOpen && !_tooltipEnabled) return;
            if (Time.unscaledTime < _nextStatsTime) return;
            _nextStatsTime = Time.unscaledTime + (_panelOpen ? 1.25f : 2.50f);

            RefreshNameMaps(tm);
            if (!_panelOpen) return;

            _stats.Clear();
            _cityCountById.Clear();

            if (tm.markers != null && tm.tilemap != null && tm.tileDataDict != null)
            {
                Transform mr = tm.markers.transform;
                int mc = mr.childCount;
                for (int i = 0; i < mc; i++)
                {
                    Transform ch = mr.GetChild(i);
                    if (ch == null) continue;
                    Vector3Int cell = tm.tilemap.WorldToCell(ch.position);
                    TileData mtd;
                    if (tm.tileDataDict.TryGetValue(cell, out mtd) && mtd != null && mtd.kingdomIndex > 0)
                    {
                        int curC;
                        _cityCountById.TryGetValue(mtd.kingdomIndex, out curC);
                        _cityCountById[mtd.kingdomIndex] = curC + 1;
                    }
                }
            }

            if (tm.nations == null || tm.nationTiles == null) return;
            for (int i = 0; i < tm.nations.Count; i++)
            {
                Nations n = tm.nations[i];
                if (n == null || n.ID <= 0 || n.isDead) continue;
                HashSet<Vector3Int> tiles;
                if (!tm.nationTiles.TryGetValue(n.ID, out tiles) || tiles == null || tiles.Count == 0) continue;

                double sx = 0, sy = 0;
                int sampleCount = 0;
                int step = Math.Max(1, tiles.Count / 28);
                int idx = 0;
                if (tm.tilemap != null)
                {
                    foreach (Vector3Int c in tiles)
                    {
                        if ((idx++ % step) == 0)
                        {
                            Vector3 wp = tm.tilemap.GetCellCenterWorld(c);
                            sx += wp.x;
                            sy += wp.y;
                            sampleCount++;
                            if (sampleCount >= 32) break;
                        }
                    }
                }

                int cities = 0;
                _cityCountById.TryGetValue(n.ID, out cities);

                NationStat st = new NationStat();
                st.ID = n.ID;
                st.Name = !string.IsNullOrEmpty(n.name) ? n.name : ("#" + n.ID);
                st.Col = n.color;
                st.Tiles = tiles.Count;
                st.Cities = cities;
                st.AtWar = HistoryAutopilot.IsNationAtWar(n.ID);
                string gName;
                st.GroupName = (n.group > 0 && _groupNameById.TryGetValue(n.group, out gName)) ? gName : null;
                st.HasCenter = sampleCount > 0;
                if (sampleCount > 0)
                {
                    st.CenterX = (float)(sx / sampleCount);
                    st.CenterY = (float)(sy / sampleCount);
                }
                _stats.Add(st);
            }

            _stats.Sort(delegate(NationStat a, NationStat b) { return b.Tiles.CompareTo(a.Tiles); });
        }

        private static void DrawBoxWithBorder(Rect r, Texture2D fill)
        {
            GUI.DrawTexture(r, fill);
            GUI.DrawTexture(new Rect(r.x, r.y, r.width, 1f), _texBorder);
            GUI.DrawTexture(new Rect(r.x, r.yMax - 1f, r.width, 1f), _texBorder);
            GUI.DrawTexture(new Rect(r.x, r.y, 1f, r.height), _texBorder);
            GUI.DrawTexture(new Rect(r.xMax - 1f, r.y, 1f, r.height), _texBorder);
        }

        private static void DrawSwatch(Rect r, Color c)
        {
            Color prev = GUI.color;
            GUI.color = new Color(c.r, c.g, c.b, 1f);
            GUI.DrawTexture(r, _texWhite);
            GUI.color = prev;
        }

        internal static void DrawOnGUI()
        {
            if (CleanScreenMode.Active || _tm == null || IsAnyMenuOpen(_tm)) return;
            EnsureStyles();
            RefreshStatsIfNeeded(_tm);

            bool ru = Plugin.IsRussian;

            // 1. Compact bottom-left action bar cleanly above brush size icons
            float barW = 286f;
            float barH = 28f;
            _barRect = new Rect(12f, Screen.height - 102f, barW, barH);
            if (GUI.Button(new Rect(_barRect.x, _barRect.y, 148f, barH), ru ? "Державы / Лог [Tab]" : "Ledger / Log [Tab]", _panelOpen ? _btnActStyle : _btnStyle))
            {
                _panelOpen = !_panelOpen;
                if (_panelOpen) _nextStatsTime = 0f;
            }
            bool dipOn = PoliticalTerrain.DiplomacyFocusId > 0;
            if (GUI.Button(new Rect(_barRect.x + 154f, _barRect.y, 132f, barH), ru ? "Дипломатия [J]" : "Diplomacy [J]", dipOn ? _btnActStyle : _btnStyle))
            {
                if (dipOn)
                {
                    PoliticalTerrain.ToggleDiplomacyFocus(_tm, 0);
                }
                else
                {
                    int focus = _hoveredNationId > 0 ? _hoveredNationId : ((_tm.brush != null && _tm.brush.nationSelected) ? _tm.brush.selectedNation : 0);
                    if (focus <= 0 && _tm.nations != null)
                    {
                        for (int i = 0; i < _tm.nations.Count; i++)
                        {
                            if (_tm.nations[i] != null && _tm.nations[i].ID > 0 && !_tm.nations[i].isDead) { focus = _tm.nations[i].ID; break; }
                        }
                    }
                    if (focus > 0) PoliticalTerrain.ToggleDiplomacyFocus(_tm, focus);
                }
            }

            // 2. Diplomacy Banner cleanly anchored above bottom-left bar
            if (dipOn)
            {
                Nations fn = _tm.brush != null ? _tm.brush.GetNationByID(PoliticalTerrain.DiplomacyFocusId) : null;
                string fnName = fn != null ? fn.name : ("#" + PoliticalTerrain.DiplomacyFocusId);
                float bw = 420f;
                float by = _panelOpen ? 10f : (_barRect.y - 46f);
                _bannerRect = new Rect(12f, by, bw, 40f);
                DrawBoxWithBorder(_bannerRect, _texBgDark);
                string title = (ru ? "Дипломатия: " : "Diplomacy: ") + fnName;
                string legend = ru ? "Зелён: мы | Синий: союз | Голуб: вера | Красн: война | Оранж: враги" : "Green: self | Blue: ally | Teal: kin | Red: war | Orange: hostile";
                GUI.Label(new Rect(_bannerRect.x + 8f, _bannerRect.y + 2f, bw - 38f, 18f), title, _lblTitle);
                GUI.Label(new Rect(_bannerRect.x + 8f, _bannerRect.y + 20f, bw - 38f, 16f), legend, _lblSmall);
                if (GUI.Button(new Rect(_bannerRect.xMax - 28f, _bannerRect.y + 7f, 22f, 24f), "X", _btnStyle))
                {
                    PoliticalTerrain.ToggleDiplomacyFocus(_tm, 0);
                }
            }
            else
            {
                _bannerRect = Rect.zero;
            }

            // 3. Collapsible Top-10 Powers & World Chronicle window
            if (_panelOpen)
            {
                float pw = 392f;
                float ph = Math.Min(390f, Screen.height - 150f);
                _panelRect = new Rect(12f, _barRect.y - ph - 8f, pw, ph);
                DrawBoxWithBorder(_panelRect, _texBgDark);

                GUI.DrawTexture(new Rect(_panelRect.x + 1f, _panelRect.y + 1f, pw - 2f, 34f), _texBgHeader);
                if (GUI.Button(new Rect(_panelRect.x + 6f, _panelRect.y + 5f, 118f, 24f), ru ? "Топ держав" : "Top Powers", _activeTab == 0 ? _btnActStyle : _btnStyle))
                    _activeTab = 0;
                if (GUI.Button(new Rect(_panelRect.x + 128f, _panelRect.y + 5f, 108f, 24f), ru ? "Летопись" : "Chronicle", _activeTab == 1 ? _btnActStyle : _btnStyle))
                    _activeTab = 1;
                if (GUI.Button(new Rect(_panelRect.x + 240f, _panelRect.y + 5f, 82f, 24f), (ru ? "Подск: " : "Tip: ") + (_tooltipEnabled ? (ru ? "Вкл" : "On") : (ru ? "Выкл" : "Off")), _tooltipEnabled ? _btnActStyle : _btnStyle))
                    ToggleTooltip();
                if (GUI.Button(new Rect(_panelRect.xMax - 28f, _panelRect.y + 5f, 22f, 24f), "X", _btnStyle))
                    _panelOpen = false;

                Rect viewRect = new Rect(_panelRect.x + 6f, _panelRect.y + 40f, pw - 12f, ph - 48f);
                if (_activeTab == 0)
                {
                    int showCount = Math.Min(_stats.Count, 20);
                    float contentH = Math.Max(viewRect.height - 4f, showCount * 28f + 4f);
                    _scrollPos = GUI.BeginScrollView(viewRect, _scrollPos, new Rect(0f, 0f, viewRect.width - 18f, contentH));
                    for (int i = 0; i < showCount; i++)
                    {
                        NationStat st = _stats[i];
                        Rect row = new Rect(2f, i * 28f + 2f, viewRect.width - 22f, 25f);
                        GUI.DrawTexture(row, _texBgRow);
                        DrawSwatch(new Rect(row.x + 4f, row.y + 5f, 14f, 14f), st.Col);
                        string warTag = st.AtWar ? " [!]" : "";
                        string allyTag = !string.IsNullOrEmpty(st.GroupName) ? (" [" + st.GroupName + "]") : "";
                        string line = "#" + (i + 1) + " " + st.Name + warTag + allyTag;
                        if (GUI.Button(new Rect(row.x + 22f, row.y + 1f, row.width - 126f, 23f), line, _lblNormal))
                        {
                            if (st.HasCenter)
                            {
                                float desiredOrtho = Mathf.Clamp((float)Math.Sqrt(st.Tiles) * 1.9f, 12f, 85f);
                                CameraSmoother.FocusWorldPoint(st.CenterX, st.CenterY, desiredOrtho);
                            }
                        }
                        GUI.Label(new Rect(row.xMax - 102f, row.y + 2f, 68f, 21f), st.Tiles + " (" + st.Cities + ")", _lblSmall);
                        bool isDip = PoliticalTerrain.DiplomacyFocusId == st.ID;
                        if (GUI.Button(new Rect(row.xMax - 30f, row.y + 2f, 26f, 21f), ru ? "Д" : "D", isDip ? _btnActStyle : _btnStyle))
                        {
                            PoliticalTerrain.ToggleDiplomacyFocus(_tm, st.ID);
                        }
                    }
                    GUI.EndScrollView();
                }
                else
                {
                    int cnt = WorldChronicle.Entries.Count;
                    float rowH = 30f;
                    float contentH = Math.Max(viewRect.height - 4f, cnt * rowH + 4f);
                    _scrollPos = GUI.BeginScrollView(viewRect, _scrollPos, new Rect(0f, 0f, viewRect.width - 18f, contentH));
                    if (cnt == 0)
                    {
                        GUI.Label(new Rect(8f, 8f, viewRect.width - 28f, 28f), ru ? "Событий пока нет..." : "No chronicle events yet...", _lblSmall);
                    }
                    for (int i = 0; i < cnt; i++)
                    {
                        WorldChronicle.Entry e = WorldChronicle.Entries[cnt - 1 - i];
                        Rect row = new Rect(2f, i * rowH + 2f, viewRect.width - 22f, rowH - 3f);
                        GUI.DrawTexture(row, _texBgRow);
                        DrawSwatch(new Rect(row.x + 4f, row.y + 7f, 10f, 12f), e.DotColor);
                        string txt = "[" + (ru ? "Ход " : "T") + e.Turn + "] " + (ru ? e.RuText : e.EnText);
                        if (GUI.Button(new Rect(row.x + 18f, row.y + 1f, row.width - 22f, row.height - 2f), txt, _lblSmall))
                        {
                            if (e.HasLoc) CameraSmoother.FocusWorldPoint(e.WorldX, e.WorldY, 32f);
                        }
                    }
                    GUI.EndScrollView();
                }
            }
            else
            {
                _panelRect = Rect.zero;
            }

            // 4. Live Hover Cursor Tooltip
            DrawCursorTooltip(ru);
        }

        private static string GetTerrainName(int idx, bool ru)
        {
            switch (idx)
            {
                case 0: return ru ? "Равнина" : "Plains";
                case 1: return ru ? "Холмы" : "Hills";
                case 2: return ru ? "Горы" : "Mountains";
                case 4: return ru ? "Джунгли" : "Jungle";
                case 5: return ru ? "Пустыня" : "Desert";
                case 6: return ru ? "Лес" : "Forest";
                case 7: return ru ? "Тундра" : "Tundra";
                default: return ru ? "Суша" : "Land";
            }
        }

        private static void DrawCursorTooltip(bool ru)
        {
            if (!_tooltipEnabled) return;
            if (IsMouseOverUiRect()) return;
            EventSystem es = EventSystem.current;
            if (es != null && es.IsPointerOverGameObject()) return;

            Camera cam = Camera.main;
            if (cam == null || _tm == null || _tm.tilemap == null || _tm.tileDataDict == null) return;

            Vector3 wp = cam.ScreenToWorldPoint(Input.mousePosition);
            Vector3Int cell = _tm.tilemap.WorldToCell(wp);
            int curTurn = _tm.card != null ? _tm.card.turnCount : 0;
            int dipId = PoliticalTerrain.DiplomacyFocusId;

            if (cell != _lastTipCell || curTurn != _lastTipTurn || dipId != _lastTipDipId || ru != _lastTipRu)
            {
                _lastTipCell = cell;
                _lastTipTurn = curTurn;
                _lastTipDipId = dipId;
                _lastTipRu = ru;
                _lastTipValid = false;

                TileData td;
                if (_tm.tileDataDict.TryGetValue(cell, out td) && td != null && td.terrainIndex != 3 && _tm.tilemap.HasTile(cell))
                {
                    _lastTipValid = true;
                    string terName = GetTerrainName(td.terrainIndex, ru);
                    string extraBadge = "";
                    if (td.CityIndex)
                    {
                        bool isCap = td.kingdomIndex > 0 && HistoryAutopilot.IsCapitalCell(_tm, td.kingdomIndex, cell);
                        extraBadge += isCap ? (ru ? " | ★ Столица" : " | ★ Capital") : (ru ? " | Город" : " | City");
                    }
                    if (td.isProtected) extraBadge += ru ? " | Защита форта" : " | Fortified";

                    if (td.kingdomIndex > 0 && _tm.brush != null)
                    {
                        Nations n = _tm.brush.GetNationByID(td.kingdomIndex);
                        if (n != null)
                        {
                            _lastTipHasOwner = true;
                            _lastTipSwatch = n.color;
                            int tiles = 0;
                            if (_tm.nationTileCounts != null && _tm.nationTileCounts.TryGetValue(n.ID, out tiles)) { }
                            else if (_tm.nationTiles != null)
                            {
                                HashSet<Vector3Int> nt;
                                if (_tm.nationTiles.TryGetValue(n.ID, out nt) && nt != null) tiles = nt.Count;
                            }
                            _lastTipHeader = (!string.IsNullOrEmpty(n.name) ? n.name : ("#" + n.ID)) + (n.isTribe ? (ru ? " (Племя)" : " (Tribe)") : "");

                            string faithStr = "-";
                            if (n.faith > 0) _faithNameById.TryGetValue(n.faith, out faithStr);
                            string origStr = "-";
                            if (n.origin > 0) _originNameById.TryGetValue(n.origin, out origStr);
                            string grpStr = "-";
                            if (n.group > 0) _groupNameById.TryGetValue(n.group, out grpStr);

                            string warLine = HistoryAutopilot.IsNationAtWar(n.ID) ? (ru ? "Статус: В войне" : "Status: At War") : (ru ? "Статус: Мир" : "Status: Peace");
                            if (dipId > 0 && dipId != n.ID)
                            {
                                if (HistoryAutopilot.AreNationsAtWar(dipId, n.ID))
                                    warLine = ru ? "К нам: ВОЙНА" : "Relation: AT WAR";
                                else if (HistoryAutopilot.GetNationHostility(dipId, n.ID) >= 1.0f)
                                    warLine = ru ? "К нам: Враждебность" : "Relation: Hostile";
                            }

                            _lastTipBody = (ru ? "Размер: " : "Tiles: ") + tiles + "\n" +
                                           (ru ? "Вера: " : "Faith: ") + (faithStr ?? "-") + " | " + (ru ? "Союз: " : "Group: ") + (grpStr ?? "-") + "\n" +
                                           (ru ? "Культура: " : "Origin: ") + (origStr ?? "-") + "\n" +
                                           warLine + "\n" +
                                           terName + extraBadge + (ru ? "  [J — дипл.]" : "  [J — diplo]");
                        }
                        else
                        {
                            _lastTipHasOwner = false;
                            _lastTipHeader = ru ? "Неизвестная земля" : "Unknown Land";
                            _lastTipBody = terName + extraBadge;
                        }
                    }
                    else
                    {
                        _lastTipHasOwner = false;
                        _lastTipHeader = ru ? "Свободные земли" : "Unclaimed Land";
                        _lastTipBody = terName + extraBadge;
                    }
                }
            }

            if (!_lastTipValid) return;

            bool hasOwner = _lastTipHasOwner;
            float tw = hasOwner ? 248f : 176f;
            float th = hasOwner ? 112f : 48f;
            float mx = Input.mousePosition.x + 18f;
            float my = (Screen.height - Input.mousePosition.y) + 18f;
            if (mx + tw > Screen.width - 8f) mx = Input.mousePosition.x - tw - 12f;
            if (my + th > Screen.height - 8f) my = (Screen.height - Input.mousePosition.y) - th - 12f;

            Rect box = new Rect(mx, my, tw, th);
            DrawBoxWithBorder(box, _texBgDark);
            if (hasOwner)
            {
                DrawSwatch(new Rect(box.x + 8f, box.y + 8f, 12f, 14f), _lastTipSwatch);
                GUI.Label(new Rect(box.x + 25f, box.y + 5f, tw - 32f, 20f), _lastTipHeader, _lblBold);
                GUI.Label(new Rect(box.x + 8f, box.y + 26f, tw - 16f, th - 30f), _lastTipBody, _lblSmall);
            }
            else
            {
                GUI.Label(new Rect(box.x + 8f, box.y + 5f, tw - 16f, 20f), _lastTipHeader, _lblBold);
                GUI.Label(new Rect(box.x + 8f, box.y + 24f, tw - 16f, 20f), _lastTipBody, _lblSmall);
            }
        }
    }

    internal static class CommunityLinksUI
    {
        private static Sprite _telegramSprite;
        private static readonly HashSet<int> _adjustedBtnIds = new HashSet<int>();

        internal static void ApplyMenuLinks(Component menuComp)
        {
            if (menuComp == null) return;
            try
            {
                Scene sc = menuComp.gameObject.scene;
                Button[] allBtns = Resources.FindObjectsOfTypeAll<Button>();
                for (int i = 0; i < allBtns.Length; i++)
                {
                    Button b = allBtns[i];
                    if (b == null || b.gameObject == null || b.gameObject.scene != sc) continue;
                    int pCount = b.onClick != null ? b.onClick.GetPersistentEventCount() : 0;
                    for (int k = 0; k < pCount; k++)
                    {
                        string mName = b.onClick.GetPersistentMethodName(k);
                        if (mName == "openYT" || mName == "openBsky")
                        {
                            b.gameObject.SetActive(false);
                            break;
                        }
                        if (mName == "openDiscord")
                        {
                            b.gameObject.SetActive(true);
                            int bid = b.GetInstanceID();
                            if (!_adjustedBtnIds.Contains(bid))
                            {
                                _adjustedBtnIds.Add(bid);
                                RectTransform rt = b.GetComponent<RectTransform>();
                                if (rt != null)
                                {
                                    rt.anchoredPosition = new Vector2(rt.anchoredPosition.x, rt.anchoredPosition.y + 3f);
                                    rt.sizeDelta = rt.sizeDelta * 0.86f;
                                }
                            }
                            Image img = b.GetComponent<Image>();
                            if (img != null)
                            {
                                img.sprite = GetOrCreateTelegramSprite(img.sprite);
                                img.color = Color.white;
                                img.preserveAspect = true;
                            }
                            break;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("CommunityLinksUI.ApplyMenuLinks failed: " + ex.Message);
            }
        }

        private static Sprite GetOrCreateTelegramSprite(Sprite origSprite)
        {
            if (_telegramSprite != null) return _telegramSprite;

            const int size = 128;
            Color32[] srcPixels = ExtractOriginalPixels(origSprite, size);

            // Identify outer frame solid pixels and fill the interior cutout (including Discord anti-aliased edge)
            bool[] solid = new bool[size * size];
            bool[] interior = new bool[size * size];
            if (srcPixels != null)
            {
                for (int i = 0; i < srcPixels.Length; i++)
                {
                    solid[i] = srcPixels[i].a >= 245;
                }
                int margin = Mathf.RoundToInt(size * 0.16f);
                for (int y = margin; y < size - margin; y++)
                {
                    for (int x = margin; x < size - margin; x++)
                    {
                        int idx = y * size + x;
                        if (solid[idx]) continue;
                        bool hasL = false, hasR = false, hasB = false, hasT = false;
                        for (int lx = x - 1; lx >= 0; lx--) { if (solid[y * size + lx]) { hasL = true; break; } }
                        for (int rx = x + 1; rx < size; rx++) { if (solid[y * size + rx]) { hasR = true; break; } }
                        for (int by = y - 1; by >= 0; by--) { if (solid[by * size + x]) { hasB = true; break; } }
                        for (int ty = y + 1; ty < size; ty++) { if (solid[ty * size + x]) { hasT = true; break; } }
                        if (hasL && hasR && hasB && hasT)
                        {
                            interior[idx] = true;
                        }
                    }
                }
                // Dilate interior mask by 2px to overwrite semi-transparent Discord AA border completely
                bool[] dilated = (bool[])interior.Clone();
                for (int y = margin; y < size - margin; y++)
                {
                    for (int x = margin; x < size - margin; x++)
                    {
                        if (!interior[y * size + x]) continue;
                        for (int dy = -2; dy <= 2; dy++)
                        {
                            for (int dx = -2; dx <= 2; dx++)
                            {
                                dilated[(y + dy) * size + (x + dx)] = true;
                            }
                        }
                    }
                }
                interior = dilated;
            }

            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            tex.filterMode = FilterMode.Bilinear;
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.hideFlags = HideFlags.HideAndDontSave;
            UnityEngine.Object.DontDestroyOnLoad(tex);

            Color32 tgBlue = new Color32(36, 161, 222, 255);
            Color32 clear = new Color32(0, 0, 0, 0);
            Color32[] pixels = new Color32[size * size];

            // Clean anti-aliased Telegram paper plane geometry (normalized 0..1, y up)
            Vector2 pNose = new Vector2(0.76f, 0.71f);
            Vector2 pLeft = new Vector2(0.21f, 0.50f);
            Vector2 pMid = new Vector2(0.43f, 0.43f);
            Vector2 pKeel = new Vector2(0.47f, 0.27f);
            Vector2 pFold = new Vector2(0.51f, 0.39f);
            Vector2 pBottom = new Vector2(0.65f, 0.28f);

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    int idx = y * size + x;
                    byte baseAlpha = 0;
                    if (srcPixels != null)
                    {
                        baseAlpha = interior[idx] ? (byte)255 : srcPixels[idx].a;
                    }
                    else
                    {
                        float nx0 = (x + 0.5f) / size;
                        float ny0 = (y + 0.5f) / size;
                        if (nx0 >= 0.08f && nx0 <= 0.92f && ny0 >= 0.08f && ny0 <= 0.92f) baseAlpha = 255;
                    }

                    if (baseAlpha == 0)
                    {
                        pixels[idx] = clear;
                        continue;
                    }

                    // 3x3 supersampling inside the plane cutout for razor-sharp smooth edges
                    int hits = 0;
                    for (int sy = 0; sy < 3; sy++)
                    {
                        float ny = (y + (sy + 0.5f) / 3f) / size;
                        for (int sx = 0; sx < 3; sx++)
                        {
                            float nx = (x + (sx + 0.5f) / 3f) / size;
                            Vector2 pt = new Vector2(nx, ny);
                            if (PointInTri(pt, pNose, pLeft, pMid)
                                || PointInTri(pt, pNose, pFold, pBottom)
                                || PointInTri(pt, pMid, pKeel, pFold))
                            {
                                hits++;
                            }
                        }
                    }

                    float keep = (9 - hits) / 9f;
                    byte finalA = (byte)Mathf.RoundToInt(baseAlpha * keep);
                    pixels[idx] = finalA == 0 ? clear : new Color32(tgBlue.r, tgBlue.g, tgBlue.b, finalA);
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(false, false);

            _telegramSprite = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f);
            _telegramSprite.hideFlags = HideFlags.HideAndDontSave;
            UnityEngine.Object.DontDestroyOnLoad(_telegramSprite);
            return _telegramSprite;
        }

        private static Color32[] ExtractOriginalPixels(Sprite sp, int size)
        {
            if (sp == null || sp.texture == null) return null;
            RenderTexture rt = null;
            RenderTexture prev = RenderTexture.active;
            try
            {
                Texture2D src = sp.texture;
                Rect tr = sp.textureRect;
                Vector2 scale = new Vector2(tr.width / src.width, tr.height / src.height);
                Vector2 offset = new Vector2(tr.x / src.width, tr.y / src.height);

                rt = RenderTexture.GetTemporary(size, size, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                Graphics.Blit(src, rt, scale, offset);

                RenderTexture.active = rt;
                Texture2D readable = new Texture2D(size, size, TextureFormat.RGBA32, false);
                readable.ReadPixels(new Rect(0, 0, size, size), 0, 0);
                readable.Apply(false, false);
                Color32[] data = readable.GetPixels32();
                UnityEngine.Object.Destroy(readable);
                return data;
            }
            catch
            {
                return null;
            }
            finally
            {
                RenderTexture.active = prev;
                if (rt != null) RenderTexture.ReleaseTemporary(rt);
            }
        }

        private static bool PointInTri(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
        {
            float d1 = Sign(p, a, b);
            float d2 = Sign(p, b, c);
            float d3 = Sign(p, c, a);
            bool hasNeg = (d1 < 0f) || (d2 < 0f) || (d3 < 0f);
            bool hasPos = (d1 > 0f) || (d2 > 0f) || (d3 > 0f);
            return !(hasNeg && hasPos);
        }

        private static float Sign(Vector2 p1, Vector2 p2, Vector2 p3)
        {
            return (p1.x - p3.x) * (p2.y - p3.y) - (p2.x - p3.x) * (p1.y - p3.y);
        }
    }

    internal static class FastLookupCache
    {
        private static TilemapManager _tmRef;
        private static readonly Dictionary<int, Nations> _nations = new Dictionary<int, Nations>(64);
        private static int _nationsCount = -1;
        private static readonly Dictionary<int, Origins> _origins = new Dictionary<int, Origins>(64);
        private static int _originsCount = -1;
        private static readonly Dictionary<int, Faiths> _faiths = new Dictionary<int, Faiths>(32);
        private static int _faithsCount = -1;
        private static readonly Dictionary<int, Group> _groups = new Dictionary<int, Group>(32);
        private static int _groupsCount = -1;

        private static readonly Vector3Int[] _dirs4 = new Vector3Int[]
        {
            Vector3Int.up, Vector3Int.down, Vector3Int.left, Vector3Int.right
        };

        internal static void ResetForScene()
        {
            _tmRef = null;
            _nations.Clear(); _nationsCount = -1;
            _origins.Clear(); _originsCount = -1;
            _faiths.Clear(); _faithsCount = -1;
            _groups.Clear(); _groupsCount = -1;
        }

        private static void CheckTm(TilemapManager tm)
        {
            if (!object.ReferenceEquals(_tmRef, tm))
            {
                _tmRef = tm;
                _nations.Clear(); _nationsCount = -1;
                _origins.Clear(); _originsCount = -1;
                _faiths.Clear(); _faithsCount = -1;
                _groups.Clear(); _groupsCount = -1;
            }
        }

        internal static Nations GetNation(mouseBrush mb, int id)
        {
            TilemapManager tm = mb.tileMan;
            if (tm == null || tm.nations == null) return null;
            CheckTm(tm);
            List<Nations> list = tm.nations;
            if (_nationsCount != list.Count)
            {
                _nations.Clear();
                for (int i = 0; i < list.Count; i++)
                {
                    Nations x = list[i];
                    if (x != null && !_nations.ContainsKey(x.ID)) _nations[x.ID] = x;
                }
                _nationsCount = list.Count;
            }
            Nations res;
            if (_nations.TryGetValue(id, out res)) return res;
            return null;
        }

        internal static Origins GetOrigin(mouseBrush mb, int id)
        {
            TilemapManager tm = mb.tileMan;
            if (tm == null || tm.origins == null) return null;
            CheckTm(tm);
            List<Origins> list = tm.origins;
            if (_originsCount != list.Count)
            {
                _origins.Clear();
                for (int i = 0; i < list.Count; i++)
                {
                    Origins x = list[i];
                    if (x != null && !_origins.ContainsKey(x.ID)) _origins[x.ID] = x;
                }
                _originsCount = list.Count;
            }
            Origins res;
            if (_origins.TryGetValue(id, out res)) return res;
            return null;
        }

        internal static Faiths GetFaith(mouseBrush mb, int id)
        {
            TilemapManager tm = mb.tileMan;
            if (tm == null || tm.faiths == null) return null;
            CheckTm(tm);
            List<Faiths> list = tm.faiths;
            if (_faithsCount != list.Count)
            {
                _faiths.Clear();
                for (int i = 0; i < list.Count; i++)
                {
                    Faiths x = list[i];
                    if (x != null && !_faiths.ContainsKey(x.ID)) _faiths[x.ID] = x;
                }
                _faithsCount = list.Count;
            }
            Faiths res;
            if (_faiths.TryGetValue(id, out res)) return res;
            return null;
        }

        internal static Group GetGroup(mouseBrush mb, int id)
        {
            TilemapManager tm = mb.tileMan;
            if (tm == null || tm.groups == null) return null;
            CheckTm(tm);
            List<Group> list = tm.groups;
            if (_groupsCount != list.Count)
            {
                _groups.Clear();
                for (int i = 0; i < list.Count; i++)
                {
                    Group x = list[i];
                    if (x != null && !_groups.ContainsKey(x.ID)) _groups[x.ID] = x;
                }
                _groupsCount = list.Count;
            }
            Group res;
            if (_groups.TryGetValue(id, out res)) return res;
            return null;
        }

        internal static bool IsBorderOwner(TilemapManager tm, Vector3Int pos, int kind)
        {
            if (tm == null || tm.tileDataDict == null) return false;
            TileData td;
            if (!tm.tileDataDict.TryGetValue(pos, out td) || td == null) return false;
            int id = kind == 0 ? td.kingdomIndex : (kind == 1 ? td.faithIndex : (kind == 2 ? td.originIndex : td.groupIndex));
            if (id == 0) return false;
            for (int i = 0; i < 4; i++)
            {
                TileData ntd;
                if (tm.tileDataDict.TryGetValue(pos + _dirs4[i], out ntd) && ntd != null)
                {
                    int nid = kind == 0 ? ntd.kingdomIndex : (kind == 1 ? ntd.faithIndex : (kind == 2 ? ntd.originIndex : ntd.groupIndex));
                    if (nid != 0 && nid != id) return true;
                }
            }
            return false;
        }
    }

    internal static class Hooks
    {
        private static readonly MethodInfo TmpGetText = AccessTools.PropertyGetter(typeof(TMP_Text), "text");
        private static readonly MethodInfo HelperGetLogicText = typeof(Plugin).GetMethod("GetLogicText", BindingFlags.Static | BindingFlags.Public);

        [HarmonyPatch(typeof(mouseBrush), "GetNationByID")]
        [HarmonyPrefix]
        public static bool FastGetNationPrefix(mouseBrush __instance, int id, ref Nations __result)
        {
            if (__instance == null || __instance.tileMan == null) return true;
            __result = FastLookupCache.GetNation(__instance, id);
            return false;
        }

        [HarmonyPatch(typeof(mouseBrush), "GetOriginByID")]
        [HarmonyPrefix]
        public static bool FastGetOriginPrefix(mouseBrush __instance, int id, ref Origins __result)
        {
            if (__instance == null || __instance.tileMan == null) return true;
            __result = FastLookupCache.GetOrigin(__instance, id);
            return false;
        }

        [HarmonyPatch(typeof(mouseBrush), "GetFaithByID")]
        [HarmonyPrefix]
        public static bool FastGetFaithPrefix(mouseBrush __instance, int id, ref Faiths __result)
        {
            if (__instance == null || __instance.tileMan == null) return true;
            __result = FastLookupCache.GetFaith(__instance, id);
            return false;
        }

        [HarmonyPatch(typeof(mouseBrush), "GetGroupByID")]
        [HarmonyPrefix]
        public static bool FastGetGroupPrefix(mouseBrush __instance, int id, ref Group __result)
        {
            if (__instance == null || __instance.tileMan == null) return true;
            __result = FastLookupCache.GetGroup(__instance, id);
            return false;
        }

        [HarmonyPatch(typeof(TilemapManager), "IsBorderTile")]
        [HarmonyPrefix]
        public static bool FastIsBorderTilePrefix(TilemapManager __instance, Vector3Int pos, ref bool __result)
        {
            __result = FastLookupCache.IsBorderOwner(__instance, pos, 0);
            return false;
        }

        [HarmonyPatch(typeof(TilemapManager), "IsBorderFaith")]
        [HarmonyPrefix]
        public static bool FastIsBorderFaithPrefix(TilemapManager __instance, Vector3Int pos, ref bool __result)
        {
            __result = FastLookupCache.IsBorderOwner(__instance, pos, 1);
            return false;
        }

        [HarmonyPatch(typeof(TilemapManager), "IsBorderOrigin")]
        [HarmonyPrefix]
        public static bool FastIsBorderOriginPrefix(TilemapManager __instance, Vector3Int pos, ref bool __result)
        {
            __result = FastLookupCache.IsBorderOwner(__instance, pos, 2);
            return false;
        }

        [HarmonyPatch(typeof(TilemapManager), "IsBorderGroup")]
        [HarmonyPrefix]
        public static bool FastIsBorderGroupPrefix(TilemapManager __instance, Vector3Int pos, ref bool __result)
        {
            __result = FastLookupCache.IsBorderOwner(__instance, pos, 3);
            return false;
        }

        [HarmonyPatch(typeof(FontEngine), "LoadFontFace", new Type[] { typeof(Font) })]
        [HarmonyPrefix]
        public static bool LoadFontFace1Prefix(Font font, ref FontEngineError __result)
        {
            if (font != null && font == Plugin._markerFont && Plugin._ttfBytes != null)
            {
                __result = FontEngine.LoadFontFace(Plugin._ttfBytes);
                return false;
            }
            return true;
        }

        [HarmonyPatch(typeof(FontEngine), "LoadFontFace", new Type[] { typeof(Font), typeof(int) })]
        [HarmonyPrefix]
        public static bool LoadFontFace2Prefix(Font font, int pointSize, ref FontEngineError __result)
        {
            if (font != null && font == Plugin._markerFont && Plugin._ttfBytes != null)
            {
                __result = FontEngine.LoadFontFace(Plugin._ttfBytes, pointSize);
                return false;
            }
            return true;
        }

        [HarmonyPatch(typeof(FontEngine), "LoadFontFace", new Type[] { typeof(Font), typeof(int), typeof(int) })]
        [HarmonyPrefix]
        public static bool LoadFontFace3Prefix(Font font, int pointSize, int faceIndex, ref FontEngineError __result)
        {
            if (font != null && font == Plugin._markerFont && Plugin._ttfBytes != null)
            {
                __result = FontEngine.LoadFontFace(Plugin._ttfBytes, pointSize, faceIndex);
                return false;
            }
            return true;
        }

        [HarmonyPatch(typeof(TMP_Text), "text", MethodType.Setter)]
        [HarmonyPrefix]
        public static void TmpSetTextPrefix(TMP_Text __instance, ref string value)
        {
            if (__instance == null || value == null) return;
            if (Plugin.SuppressOriginalCapture) return;
            if (value.StartsWith("FPS:", StringComparison.Ordinal)) return;
            if (MapLabels.IsLabelObject(__instance.gameObject)) return;

            int id = __instance.GetInstanceID();
            if (Plugin.CustomButtonTextIds.Contains(id)) return;
            if (Plugin.IsInputFieldText(__instance)) return;

            string prevRaw, prevOut;
            bool prevLang;
            if (Plugin.LastSetterLang.TryGetValue(id, out prevLang) && prevLang == Plugin.IsRussian &&
                Plugin.LastRawSetterInput.TryGetValue(id, out prevRaw) && string.Equals(prevRaw, value, StringComparison.Ordinal) &&
                Plugin.LastSetterOutput.TryGetValue(id, out prevOut))
            {
                value = prevOut;
                return;
            }

            string rawIn = value;
            string baseOrig = Plugin.Untranslate(rawIn);
            Plugin.OriginalTexts[id] = baseOrig;
            if (!Plugin.OriginalStyles.ContainsKey(id))
            {
                Plugin.OriginalStyles[id] = new Plugin.SavedTextStyle
                {
                    EnableAutoSizing = __instance.enableAutoSizing,
                    FontSize = __instance.fontSize
                };
            }

            if (Plugin.IsRussian)
            {
                string tr = Plugin.Translate(baseOrig);
                if (tr != baseOrig)
                {
                    Plugin.ApplyAutoSizeIfNeeded(__instance, baseOrig, tr);
                    value = tr;
                }
            }
            else
            {
                Plugin.RestoreOriginalStyle(__instance, id);
                value = Plugin.Rebrand(baseOrig);
            }

            Plugin.LastRawSetterInput[id] = rawIn;
            Plugin.LastSetterOutput[id] = value;
            Plugin.LastSetterLang[id] = Plugin.IsRussian;
        }

        [HarmonyPatch(typeof(TextMeshProUGUI), "OnEnable")]
        [HarmonyPrefix]
        public static void TmpUGUIOnEnablePrefix(TextMeshProUGUI __instance)
        {
            Plugin.ProcessTmpText(__instance);
        }

        [HarmonyPatch(typeof(TextMeshPro), "OnEnable")]
        [HarmonyPrefix]
        public static void Tmp3DOnEnablePrefix(TextMeshPro __instance)
        {
            Plugin.ProcessTmpText(__instance);
        }

        [HarmonyPatch(typeof(Text), "text", MethodType.Setter)]
        [HarmonyPrefix]
        public static void UiTextSetTextPrefix(Text __instance, ref string value)
        {
            if (__instance == null || value == null) return;
            if (Plugin.SuppressOriginalCapture) return;
            int id = __instance.GetInstanceID();
            string prevRaw, prevOut;
            bool prevLang;
            if (Plugin.LastSetterLang.TryGetValue(id, out prevLang) && prevLang == Plugin.IsRussian &&
                Plugin.LastRawSetterInput.TryGetValue(id, out prevRaw) && string.Equals(prevRaw, value, StringComparison.Ordinal) &&
                Plugin.LastSetterOutput.TryGetValue(id, out prevOut))
            {
                value = prevOut;
                return;
            }

            string rawIn = value;
            string baseOrig = Plugin.Untranslate(rawIn);
            Plugin.OriginalTexts[id] = baseOrig;
            if (Plugin.IsRussian)
            {
                value = Plugin.Translate(baseOrig);
            }
            else
            {
                value = Plugin.Rebrand(baseOrig);
            }
            Plugin.LastRawSetterInput[id] = rawIn;
            Plugin.LastSetterOutput[id] = value;
            Plugin.LastSetterLang[id] = Plugin.IsRussian;
        }

        [HarmonyPatch(typeof(TMP_Dropdown), "AddOptions", typeof(List<string>))]
        [HarmonyPrefix]
        public static void DropdownAddOptionsPrefix(TMP_Dropdown __instance, List<string> options)
        {
            if (options == null) return;
            List<string> baseOpts = new List<string>(options.Count);
            for (int i = 0; i < options.Count; i++) baseOpts.Add(Plugin.Untranslate(options[i]));
            if (__instance != null)
            {
                Plugin.OriginalDropdownOptions[__instance.GetInstanceID()] = baseOpts;
            }
            for (int i = 0; i < options.Count; i++)
            {
                options[i] = Plugin.IsRussian ? Plugin.Translate(baseOpts[i]) : Plugin.Rebrand(baseOpts[i]);
            }
        }

        [HarmonyPatch(typeof(menuButtons), "Start")]
        [HarmonyPostfix]
        public static void MenuButtonsStartPostfix(menuButtons __instance)
        {
            CommunityLinksUI.ApplyMenuLinks(__instance);
        }

        [HarmonyPatch(typeof(demoButtons), "Start")]
        [HarmonyPostfix]
        public static void DemoButtonsStartPostfix(demoButtons __instance)
        {
            CommunityLinksUI.ApplyMenuLinks(__instance);
        }

        [HarmonyPatch(typeof(menuButtons), "openYT")]
        [HarmonyPrefix]
        public static bool MenuOpenYTPrefix() { Application.OpenURL(Plugin.TelegramUrl); return false; }

        [HarmonyPatch(typeof(menuButtons), "openDiscord")]
        [HarmonyPrefix]
        public static bool MenuOpenDiscordPrefix() { Application.OpenURL(Plugin.TelegramUrl); return false; }

        [HarmonyPatch(typeof(menuButtons), "openBsky")]
        [HarmonyPrefix]
        public static bool MenuOpenBskyPrefix() { Application.OpenURL(Plugin.TelegramUrl); return false; }

        [HarmonyPatch(typeof(demoButtons), "openYT")]
        [HarmonyPrefix]
        public static bool DemoOpenYTPrefix() { Application.OpenURL(Plugin.TelegramUrl); return false; }

        [HarmonyPatch(typeof(demoButtons), "openDiscord")]
        [HarmonyPrefix]
        public static bool DemoOpenDiscordPrefix() { Application.OpenURL(Plugin.TelegramUrl); return false; }

        [HarmonyPatch(typeof(demoButtons), "openBsky")]
        [HarmonyPrefix]
        public static bool DemoOpenBskyPrefix() { Application.OpenURL(Plugin.TelegramUrl); return false; }

        [HarmonyPatch(typeof(gameSettings), "Start")]
        [HarmonyPostfix]
        public static void GameSettingsStartPostfix(gameSettings __instance)
        {
            SettingsUI.InjectIntoSettings(__instance);
        }

        [HarmonyPatch(typeof(gameSettings), "LoadSettings")]
        [HarmonyPostfix]
        public static void GameSettingsLoadPostfix(gameSettings __instance)
        {
            DisplayPerf.ApplyRefreshRate(__instance);
            SettingsUI.RefreshTexts();
        }

        [HarmonyPatch(typeof(gameSettings), "SetRes")]
        [HarmonyPostfix]
        public static void GameSettingsSetResPostfix(gameSettings __instance)
        {
            DisplayPerf.ApplyRefreshRate(__instance);
        }

        [HarmonyPatch(typeof(gameSettings), "maxFPS")]
        [HarmonyPostfix]
        public static void GameSettingsMaxFpsPostfix(gameSettings __instance)
        {
            DisplayPerf.OnOriginalFpsChanged(__instance);
        }

        [HarmonyPatch(typeof(camMovement), "Update")]
        [HarmonyPrefix]
        public static bool CamMovementUpdatePrefix(camMovement __instance)
        {
            return CameraSmoother.TickGameCam(__instance);
        }

        [HarmonyPatch(typeof(makerCam), "Update")]
        [HarmonyPrefix]
        public static bool MakerCamUpdatePrefix(makerCam __instance)
        {
            return CameraSmoother.TickMakerCam(__instance);
        }

        [HarmonyPatch(typeof(cardWeights), "openCards")]
        [HarmonyPostfix]
        public static void CardWeightsOpenPostfix(cardWeights __instance)
        {
            SetupWeightsUI.Inject(__instance);
        }

        [HarmonyPatch(typeof(cardWeights), "confirmWeights")]
        [HarmonyPostfix]
        public static void CardWeightsConfirmPostfix(cardWeights __instance)
        {
            SetupWeightsUI.Inject(__instance);
            if (__instance != null && __instance.card != null)
            {
                AutopilotHUD.EnsureInjected(__instance.card);
            }
        }

        [HarmonyPatch(typeof(drawCard), "Draw")]
        [HarmonyPrefix]
        public static bool DrawPrefix(drawCard __instance)
        {
            if (HistoryAutopilot.Enabled && (HistoryAutopilot.Paused || !HistoryAutopilot.InAiDraw))
            {
                return false;
            }
            if (__instance != null && __instance.brush != null)
            {
                HistoryAutopilot.EnsureNonNullCoroutine(__instance.brush);
            }
            return true;
        }

        [HarmonyPatch(typeof(drawCard), "Update")]
        [HarmonyPostfix]
        public static void DrawCardUpdatePostfix(drawCard __instance)
        {
            AutopilotHUD.EnsureInjected(__instance);
            if (__instance != null && __instance.weights != null)
            {
                SetupWeightsUI.Inject(__instance.weights);
            }
            EraManager.Tick(__instance);
        }

        [HarmonyPatch(typeof(Tilemap), "SetColor", typeof(Vector3Int), typeof(Color))]
        [HarmonyPrefix]
        public static void UnityTilemapSetColorPrefix(Tilemap __instance, [HarmonyArgument(0)] Vector3Int pos, [HarmonyArgument(1)] ref Color color)
        {
            if (PoliticalTerrain.IsTargetTilemap(__instance))
            {
                PoliticalTerrain.TransformTilemapSetColor(__instance, pos, ref color);
            }
        }

        [HarmonyPatch(typeof(TilemapManager), "Update")]
        [HarmonyPostfix]
        public static void TilemapUpdatePostfix(TilemapManager __instance)
        {
            PoliticalTerrain.Tick(__instance);
            HistoryAutopilot.Tick(__instance);
            MapLabels.Tick(__instance);
            WorldUI.Tick(__instance);
        }

        [HarmonyPatch(typeof(TilemapManager), "SetTile", typeof(Vector3Int), typeof(int), typeof(int), typeof(int), typeof(int))]
        [HarmonyPrefix]
        public static void TilemapSetTilePrefix(TilemapManager __instance, [HarmonyArgument(0)] Vector3Int loc, [HarmonyArgument(1)] int kingdom)
        {
            HistoryAutopilot.OnTileWillChange(__instance, loc, kingdom);
        }

        [HarmonyPatch(typeof(TilemapManager), "SetTile", typeof(Vector3Int), typeof(int), typeof(int), typeof(int), typeof(int))]
        [HarmonyPostfix]
        public static void TilemapSetTilePostfix(TilemapManager __instance, [HarmonyArgument(0)] Vector3Int loc)
        {
            MapLabels.MarkTileDirty();
            PoliticalTerrain.OnTileChanged(__instance, loc);
        }

        [HarmonyPatch(typeof(TilemapManager), "switchPolitical")]
        [HarmonyPostfix]
        public static void TilemapSwitchPoliticalPostfix(TilemapManager __instance)
        {
            PoliticalTerrain.OnSwitchPolitical(__instance);
        }

        [HarmonyPatch(typeof(TilemapManager), "switchOrigins")]
        [HarmonyPostfix]
        public static void TilemapSwitchOriginsPostfix(TilemapManager __instance)
        {
            PoliticalTerrain.OnSwitchOrigins(__instance);
        }

        [HarmonyPatch(typeof(TilemapManager), "switchFaiths")]
        [HarmonyPostfix]
        public static void TilemapSwitchFaithsPostfix(TilemapManager __instance)
        {
            PoliticalTerrain.OnSwitchFaiths(__instance);
        }

        [HarmonyPatch(typeof(TilemapManager), "switchGroups")]
        [HarmonyPostfix]
        public static void TilemapSwitchGroupsPostfix(TilemapManager __instance)
        {
            PoliticalTerrain.OnSwitchGroups(__instance);
        }

        [HarmonyPatch(typeof(TilemapManager), "UpdateOriginColor")]
        [HarmonyPostfix]
        public static void TilemapUpdateOriginColorPostfix()
        {
            PoliticalTerrain.MarkRefresh();
        }

        [HarmonyPatch(typeof(TilemapManager), "UpdateFaithColor")]
        [HarmonyPostfix]
        public static void TilemapUpdateFaithColorPostfix()
        {
            PoliticalTerrain.MarkRefresh();
        }

        [HarmonyPatch(typeof(TilemapManager), "UpdateGroupColor")]
        [HarmonyPostfix]
        public static void TilemapUpdateGroupColorPostfix()
        {
            PoliticalTerrain.MarkRefresh();
        }

        [HarmonyPatch(typeof(TilemapManager), "switchTerrain")]
        [HarmonyPostfix]
        public static void TilemapSwitchTerrainPostfix(TilemapManager __instance)
        {
            PoliticalTerrain.OnSwitchTerrain(__instance);
        }

        [HarmonyPatch(typeof(TilemapManager), "setBorderColor")]
        [HarmonyPostfix]
        public static void TilemapSetBorderColorPostfix()
        {
            PoliticalTerrain.MarkRefresh();
        }

        [HarmonyPatch(typeof(TilemapManager), "UpdateTileColors")]
        [HarmonyPrefix]
        public static void TilemapUpdateTileColorsPrefix()
        {
            PoliticalTerrain.InvalidateColorCache();
        }

        [HarmonyPatch(typeof(mouseBrush), "editColorButton")]
        [HarmonyPostfix]
        public static void MouseBrushEditColorPostfix()
        {
            PoliticalTerrain.InvalidateColorCache();
        }

        [HarmonyPatch(typeof(TilemapManager), "ApplyLoadedData")]
        [HarmonyPostfix]
        public static void TilemapApplyLoadedDataPostfix()
        {
            HistoryAutopilot.ResetForLoad();
            EraManager.ResetForScene();
            PoliticalTerrain.MarkRefresh();
            MapLabels.MarkDirty(true);
        }

        [HarmonyPatch(typeof(drawCard), "NewNation")]
        [HarmonyPostfix]
        public static void DrawCardNewNationPostfix(drawCard __instance)
        {
            if (__instance == null || __instance.tileMan == null || __instance.tileMan.nations == null || __instance.tileMan.nations.Count == 0) return;
            Nations last = __instance.tileMan.nations[__instance.tileMan.nations.Count - 1];
            if (last == null) return;
            string nm = !string.IsNullOrEmpty(last.name) ? last.name : ("#" + last.ID);
            if (__instance.isSplitting)
                WorldChronicle.AddEvent(__instance.turnCount, "Раскол: образована " + nm, "Split: " + nm + " formed", last.color, 0f, 0f, false);
            else if (last.isTribe)
                WorldChronicle.AddEvent(__instance.turnCount, "Племя: " + nm, "New tribe: " + nm, last.color, 0f, 0f, false);
            else
                WorldChronicle.AddEvent(__instance.turnCount, "Основана держава " + nm, nm + " founded", last.color, 0f, 0f, false);
        }

        [HarmonyPatch(typeof(drawCard), "NewFaith")]
        [HarmonyPostfix]
        public static void DrawCardNewFaithPostfix(drawCard __instance)
        {
            if (__instance == null || __instance.tileMan == null || __instance.tileMan.faiths == null || __instance.tileMan.faiths.Count == 0) return;
            Faiths last = __instance.tileMan.faiths[__instance.tileMan.faiths.Count - 1];
            if (last == null) return;
            string fn = !string.IsNullOrEmpty(last.name) ? last.name : ("#" + last.ID);
            WorldChronicle.AddEvent(__instance.turnCount, "Новая религия: " + fn, "New faith: " + fn, last.color, 0f, 0f, false);
        }

        [HarmonyPatch(typeof(TilemapManager), "UniteKingdoms")]
        [HarmonyPostfix]
        public static void TilemapUnitePostfix(TilemapManager __instance)
        {
            MapLabels.MarkDirty(true);
            if (__instance != null && __instance.card != null)
            {
                WorldChronicle.AddEvent(__instance.card.turnCount, "Объединение держав", "Kingdoms united", new Color(0.35f, 0.78f, 0.96f, 1f), 0f, 0f, false);
            }
        }

        [HarmonyPatch(typeof(TilemapManager), "AdoptFaith")]
        [HarmonyPostfix]
        public static void TilemapAdoptPostfix() { MapLabels.MarkDirty(true); }

        [HarmonyPatch(typeof(TilemapManager), "DivergeOrigin")]
        [HarmonyPostfix]
        public static void TilemapDivergePostfix() { MapLabels.MarkDirty(true); }

        [HarmonyPatch(typeof(TilemapManager), "JoinGroup")]
        [HarmonyPostfix]
        public static void TilemapJoinGroupPostfix() { MapLabels.MarkDirty(true); }

        [HarmonyPatch(typeof(TilemapManager), "removeNation")]
        [HarmonyPostfix]
        public static void TilemapRemoveNationPostfix() { MapLabels.MarkDirty(true); }

        [HarmonyPatch(typeof(TilemapManager), "deleteNation")]
        [HarmonyPostfix]
        public static void TilemapDeleteNationPostfix() { MapLabels.MarkDirty(true); }

        [HarmonyPatch(typeof(TilemapManager), "removeFaith")]
        [HarmonyPostfix]
        public static void TilemapRemoveFaithPostfix() { MapLabels.MarkDirty(true); }

        [HarmonyPatch(typeof(TilemapManager), "deleteFaith")]
        [HarmonyPostfix]
        public static void TilemapDeleteFaithPostfix() { MapLabels.MarkDirty(true); }

        [HarmonyPatch(typeof(TilemapManager), "RandomNationButton")]
        [HarmonyPostfix]
        public static void TilemapRandomNationPostfix() { MapLabels.MarkDirty(true); }

        [HarmonyPatch(typeof(mouseBrush), "editNationNameButton")]
        [HarmonyPostfix]
        public static void EditNationNamePostfix() { MapLabels.MarkDirty(true); }

        [HarmonyPatch(typeof(mouseBrush), "editFaithNameButton")]
        [HarmonyPostfix]
        public static void EditFaithNamePostfix() { MapLabels.MarkDirty(true); }

        [HarmonyPatch(typeof(mouseBrush), "editOriginNameButton")]
        [HarmonyPostfix]
        public static void EditOriginNamePostfix() { MapLabels.MarkDirty(true); }

        [HarmonyPatch(typeof(mouseBrush), "editGroupNameButton")]
        [HarmonyPostfix]
        public static void EditGroupNamePostfix() { MapLabels.MarkDirty(true); }

        [HarmonyPatch(typeof(drawCard), "ranNatCol")]
        [HarmonyPrefix]
        public static bool RanNatColPrefix(drawCard __instance)
        {
            if (__instance == null || __instance.colPic == null) return true;
            Color c = PoliticalTerrain.PickDistinctNationColor(__instance.tileMan);
            __instance.colPic.getColor(c);
            return false;
        }

        [HarmonyPatch(typeof(drawCard), "ranFaithCol")]
        [HarmonyPrefix]
        public static bool RanFaithColPrefix(drawCard __instance)
        {
            if (__instance == null || __instance.faithCol == null) return true;
            __instance.faithCol.getColor(PoliticalTerrain.PickVibrantColor());
            return false;
        }

        [HarmonyPatch(typeof(drawCard), "ranFaithMCol")]
        [HarmonyPrefix]
        public static bool RanFaithMColPrefix(drawCard __instance)
        {
            if (__instance == null || __instance.faithMCol == null) return true;
            __instance.faithMCol.getColor(PoliticalTerrain.PickVibrantColor());
            return false;
        }

        [HarmonyPatch(typeof(drawCard), "ranGroupCol")]
        [HarmonyPrefix]
        public static bool RanGroupColPrefix(drawCard __instance)
        {
            if (__instance == null || __instance.brush == null || __instance.brush.groupMakerCol == null) return true;
            __instance.brush.groupMakerCol.getColor(PoliticalTerrain.PickVibrantColor());
            return false;
        }

        [HarmonyPatch(typeof(mouseBrush), "ranGroupCol")]
        [HarmonyPrefix]
        public static bool BrushRanGroupColPrefix(mouseBrush __instance)
        {
            if (__instance == null || __instance.groupMakerCol == null) return true;
            __instance.groupMakerCol.getColor(PoliticalTerrain.PickVibrantColor());
            return false;
        }

        public static IEnumerable<CodeInstruction> LogicGetTextTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            foreach (CodeInstruction ins in instructions)
            {
                if ((ins.opcode == OpCodes.Callvirt || ins.opcode == OpCodes.Call) && ins.operand as MethodInfo == TmpGetText)
                {
                    yield return new CodeInstruction(OpCodes.Call, HelperGetLogicText);
                }
                else
                {
                    yield return ins;
                }
            }
        }

        public static IEnumerable<CodeInstruction> FastLoadBatchTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            foreach (CodeInstruction ins in instructions)
            {
                if (ins.opcode == OpCodes.Ldc_I4 && ins.operand is int)
                {
                    int val = (int)ins.operand;
                    if (val == 1000 || val == 2000 || val == 3000 || val == 5000)
                    {
                        CodeInstruction rep = new CodeInstruction(OpCodes.Ldc_I4, 50000);
                        rep.labels.AddRange(ins.labels);
                        rep.blocks.AddRange(ins.blocks);
                        yield return rep;
                        continue;
                    }
                }
                yield return ins;
            }
        }
    }
}
