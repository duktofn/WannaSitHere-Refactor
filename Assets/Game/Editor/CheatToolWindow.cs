using System;
using System.IO;
using Game.App;
using Game.App.SaveAndLoad;
using Game.Bootstrap;
using Game.Data.Levels;
using UnityEditor;
using UnityEngine;

namespace Game.Editor
{
    /// <summary>
    /// Editor tooling window for jumping between levels and resetting persistent save data
    /// in both Edit Mode and Play Mode.
    /// </summary>
    public sealed class CheatToolWindow : EditorWindow
    {
        private GameManager _subscribedManager;
        private Vector2 _scrollPosition;
        private int _targetLevel = 1;
        private int _cachedTotalLevels;
        private bool _diskSaveExists;
        private int _diskSavedLevel = 1;
        private string _feedbackMessage;
        private MessageType _feedbackType = MessageType.Info;

        private GUIStyle _headerStyle;
        private GUIStyle _sectionTitleStyle;
        private GUIStyle _wrappedLabelStyle;

        [MenuItem("Tools/Cheat Tool")]
        public static void ShowWindow()
        {
            CheatToolWindow window = GetWindow<CheatToolWindow>("Cheat Tool");
            window.minSize = new Vector2(360f, 390f);
            window.Show();
        }

        private void OnEnable()
        {
            EditorApplication.playModeStateChanged += HandlePlayModeStateChanged;
            RefreshContext(resetTargetLevel: true);
        }

        private void OnDisable()
        {
            EditorApplication.playModeStateChanged -= HandlePlayModeStateChanged;
            UnsubscribeFromGameManager();
        }

        private void OnFocus()
        {
            RefreshContext(resetTargetLevel: false);
            Repaint();
        }

        private void OnHierarchyChange()
        {
            RefreshContext(resetTargetLevel: false);
            Repaint();
        }

        private void OnProjectChange()
        {
            RefreshCatalogLevelCount();
            Repaint();
        }

        private void OnInspectorUpdate()
        {
            SyncGameManagerSubscription();
            RefreshDiskSaveSnapshot();
            Repaint();
        }

        private void OnGUI()
        {
            EnsureStyles();
            SyncGameManagerSubscription();

            bool isPlaying = EditorApplication.isPlaying;
            GameManager gameManager = isPlaying ? _subscribedManager ?? ResolveGameManager() : null;
            int totalLevels = GetTotalLevels(gameManager);
            int maxLevel = Mathf.Max(1, totalLevels);
            _targetLevel = ClampLevel(_targetLevel, maxLevel);

            _scrollPosition = EditorGUILayout.BeginScrollView(_scrollPosition);

            EditorGUILayout.LabelField("Wanna Sit Here - Cheat Tool", _headerStyle);
            EditorGUILayout.Space(4f);

            DrawStatusBox(isPlaying, gameManager, totalLevels);
            EditorGUILayout.Space(8f);

            DrawLevelControls(isPlaying, gameManager, totalLevels, maxLevel);
            EditorGUILayout.Space(8f);

            DrawSaveControls(isPlaying, gameManager);

            if (!string.IsNullOrEmpty(_feedbackMessage))
            {
                EditorGUILayout.Space(8f);
                EditorGUILayout.HelpBox(_feedbackMessage, _feedbackType);
            }

            EditorGUILayout.EndScrollView();
        }

        private void DrawStatusBox(bool isPlaying, GameManager gameManager, int totalLevels)
        {
            EditorGUILayout.BeginVertical("box");
            EditorGUILayout.LabelField("Status", _sectionTitleStyle);

            EditorGUILayout.LabelField("Mode", isPlaying ? "Play Mode" : "Edit Mode");

            if (isPlaying)
            {
                EditorGUILayout.LabelField(
                    "Session State",
                    gameManager != null ? gameManager.SessionStateName : "Unavailable");
            }

            string savedLevelText = isPlaying && gameManager != null
                ? $"Lv {gameManager.CurrentLevel}"
                : (_diskSaveExists ? $"Lv {_diskSavedLevel}" : "Lv 1 (No save file yet)");
            EditorGUILayout.LabelField("Saved Current Level", savedLevelText);

            if (isPlaying)
            {
                string activeLevelText = gameManager == null
                    ? "Unavailable"
                    : (gameManager.ActiveLevelNumber > 0 ? $"Lv {gameManager.ActiveLevelNumber}" : "Home");
                EditorGUILayout.LabelField("Active Level", activeLevelText);
            }

            EditorGUILayout.LabelField("Total Levels", totalLevels > 0 ? totalLevels.ToString() : "0");
            EditorGUILayout.LabelField("Save Exists", _diskSaveExists ? "Yes (data.json)" : "No");

            string savePath = SaveLoadManager.SaveFilePath;
            EditorGUILayout.LabelField("Save File Path", EditorStyles.miniBoldLabel);
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField(savePath, _wrappedLabelStyle);
            if (GUILayout.Button("Open Folder", GUILayout.Width(96f), GUILayout.Height(22f)))
            {
                GUI.FocusControl(null);
                RevealSaveFolder(savePath);
            }
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.EndVertical();
        }

        private void DrawLevelControls(bool isPlaying, GameManager gameManager, int totalLevels, int maxLevel)
        {
            EditorGUILayout.BeginVertical("box");
            EditorGUILayout.LabelField($"Level Controls (1 - {maxLevel})", _sectionTitleStyle);

            if (totalLevels <= 0)
            {
                EditorGUILayout.HelpBox(
                    "No LevelDataSO entries were found in GameBootstrapper or Assets/Data. Target level is clamped to 1.",
                    MessageType.Warning);
            }

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("-5", GUILayout.Width(44f)))
                StepTargetLevel(-5, maxLevel);
            if (GUILayout.Button("-1", GUILayout.Width(44f)))
                StepTargetLevel(-1, maxLevel);

            EditorGUI.BeginChangeCheck();
            int editedLevel = EditorGUILayout.IntField(_targetLevel);
            if (EditorGUI.EndChangeCheck())
                _targetLevel = ClampLevel(editedLevel, maxLevel);

            if (GUILayout.Button("+1", GUILayout.Width(44f)))
                StepTargetLevel(1, maxLevel);
            if (GUILayout.Button("+5", GUILayout.Width(44f)))
                StepTargetLevel(5, maxLevel);
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.Space(4f);

            bool hasGameManager = isPlaying && gameManager != null;
            bool canSetLevel = !isPlaying || hasGameManager;

            EditorGUILayout.BeginHorizontal();
            EditorGUI.BeginDisabledGroup(!canSetLevel);
            if (GUILayout.Button("Set Current Level", GUILayout.Height(28f)))
            {
                GUI.FocusControl(null);
                ApplySetCurrentLevel(isPlaying, gameManager);
            }
            EditorGUI.EndDisabledGroup();

            EditorGUI.BeginDisabledGroup(!hasGameManager);
            if (GUILayout.Button("Jump & Play Level", GUILayout.Height(28f)))
            {
                GUI.FocusControl(null);
                gameManager.RequestJumpToLevel(_targetLevel);
                SetFeedback($"Jumping to Level {_targetLevel}...", MessageType.Info);
            }
            EditorGUI.EndDisabledGroup();
            EditorGUILayout.EndHorizontal();

            bool canBackToHome = hasGameManager &&
                                 !string.Equals(gameManager.SessionStateName, "Home", StringComparison.Ordinal);
            EditorGUI.BeginDisabledGroup(!canBackToHome);
            if (GUILayout.Button("Back to Home", GUILayout.Height(24f)))
            {
                GUI.FocusControl(null);
                gameManager.RequestBackToHome();
                SetFeedback("Returning to Home...", MessageType.Info);
            }
            EditorGUI.EndDisabledGroup();

            if (!isPlaying)
            {
                EditorGUILayout.HelpBox(
                    "Jump & Play Level and Back to Home are available in Play Mode (with GameBootstrapper in the scene).",
                    MessageType.None);
            }
            else if (gameManager == null)
            {
                EditorGUILayout.HelpBox(
                    "No active GameManager found in the current Play Mode scene.",
                    MessageType.Warning);
            }

            EditorGUILayout.EndVertical();
        }

        private void DrawSaveControls(bool isPlaying, GameManager gameManager)
        {
            EditorGUILayout.BeginVertical("box");
            EditorGUILayout.LabelField("Save Controls", _sectionTitleStyle);

            bool canReset = !isPlaying || gameManager != null;
            EditorGUI.BeginDisabledGroup(!canReset);
            Color previousBg = GUI.backgroundColor;
            GUI.backgroundColor = new Color(0.96f, 0.52f, 0.48f, 1f);
            if (GUILayout.Button("Reset Save (data.json)", GUILayout.Height(28f)))
            {
                GUI.FocusControl(null);
                ConfirmAndResetSave(isPlaying, gameManager);
            }
            GUI.backgroundColor = previousBg;
            EditorGUI.EndDisabledGroup();

            EditorGUILayout.EndVertical();
        }

        private void StepTargetLevel(int delta, int maxLevel)
        {
            GUI.FocusControl(null);
            _targetLevel = ClampLevel(_targetLevel + delta, maxLevel);
        }

        private void ApplySetCurrentLevel(bool isPlaying, GameManager gameManager)
        {
            if (isPlaying)
            {
                if (gameManager == null)
                    return;

                gameManager.SetLevel(_targetLevel);
                RefreshDiskSaveSnapshot();
                SetFeedback($"Set current level to Lv {_targetLevel} (saved).", MessageType.Info);
                return;
            }

            SaveLoadManager saveLoad = new SaveLoadManager();
            GameData data = saveLoad.GetGameData();
            data.currentLevel = _targetLevel;
            saveLoad.SaveGameData(data);
            RefreshDiskSaveSnapshot();
            SetFeedback($"Saved currentLevel = {_targetLevel} to data.json.", MessageType.Info);
        }

        private void ConfirmAndResetSave(bool isPlaying, GameManager gameManager)
        {
            bool confirmed = EditorUtility.DisplayDialog(
                "Reset Save (data.json)",
                "Delete data.json and reset all saved progression, inventory, tutorials, and audio settings?",
                "Reset Save",
                "Cancel");

            if (!confirmed)
                return;

            if (isPlaying)
            {
                if (gameManager == null)
                    return;

                gameManager.RequestResetSaveData();
                _targetLevel = 1;
                RefreshDiskSaveSnapshot();
                SetFeedback("Reset save data and returned to Home.", MessageType.Info);
                return;
            }

            new SaveLoadManager().DeleteGameData();
            _targetLevel = 1;
            RefreshDiskSaveSnapshot();
            SetFeedback("Deleted data.json.", MessageType.Info);
        }

        private void HandlePlayModeStateChanged(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.ExitingPlayMode ||
                state == PlayModeStateChange.EnteredEditMode)
            {
                UnsubscribeFromGameManager();
            }

            bool shouldResetTarget = state == PlayModeStateChange.EnteredPlayMode ||
                                     state == PlayModeStateChange.EnteredEditMode;
            RefreshContext(shouldResetTarget);
            Repaint();
        }

        private void RefreshContext(bool resetTargetLevel)
        {
            RefreshCatalogLevelCount();
            RefreshDiskSaveSnapshot();
            SyncGameManagerSubscription();

            if (resetTargetLevel)
                _targetLevel = ClampLevel(GetSuggestedInitialLevel(), Mathf.Max(1, GetTotalLevels(_subscribedManager)));
        }

        private void SyncGameManagerSubscription()
        {
            GameManager current = EditorApplication.isPlaying ? ResolveGameManager() : null;
            if (ReferenceEquals(current, _subscribedManager))
                return;

            UnsubscribeFromGameManager();
            if (current == null)
                return;

            _subscribedManager = current;
            _subscribedManager.LevelNumberChanged += HandleGameLevelChanged;
            _subscribedManager.LevelReady += HandleGameLevelChanged;
            _subscribedManager.WinAccepted += HandleGameStateChanged;
            _subscribedManager.LoseAccepted += HandleGameStateChanged;
            _subscribedManager.SaveReset += HandleGameSaveReset;

            RefreshCatalogLevelCount();
            _targetLevel = ClampLevel(GetSuggestedInitialLevel(), Mathf.Max(1, GetTotalLevels(_subscribedManager)));
        }

        private void UnsubscribeFromGameManager()
        {
            if (_subscribedManager == null)
                return;

            _subscribedManager.LevelNumberChanged -= HandleGameLevelChanged;
            _subscribedManager.LevelReady -= HandleGameLevelChanged;
            _subscribedManager.WinAccepted -= HandleGameStateChanged;
            _subscribedManager.LoseAccepted -= HandleGameStateChanged;
            _subscribedManager.SaveReset -= HandleGameSaveReset;
            _subscribedManager = null;
        }

        private void HandleGameLevelChanged(int _)
        {
            RefreshDiskSaveSnapshot();
            Repaint();
        }

        private void HandleGameStateChanged()
        {
            RefreshDiskSaveSnapshot();
            Repaint();
        }

        private void HandleGameSaveReset()
        {
            RefreshDiskSaveSnapshot();
            _targetLevel = 1;
            SetFeedback("Save reset to Level 1.", MessageType.Info);
            Repaint();
        }

        private int GetSuggestedInitialLevel()
        {
            if (EditorApplication.isPlaying && _subscribedManager != null)
            {
                return _subscribedManager.ActiveLevelNumber > 0
                    ? _subscribedManager.ActiveLevelNumber
                    : _subscribedManager.CurrentLevel;
            }

            return _diskSavedLevel;
        }

        private int GetTotalLevels(GameManager gameManager)
        {
            if (gameManager != null && gameManager.TotalLevels > 0)
                return gameManager.TotalLevels;

            if (_cachedTotalLevels <= 0)
                RefreshCatalogLevelCount();

            return _cachedTotalLevels;
        }

        private void RefreshCatalogLevelCount()
        {
            GameBootstrapper bootstrapper = FindFirstObjectByType<GameBootstrapper>();
            if (bootstrapper != null)
            {
                using (SerializedObject serialized = new SerializedObject(bootstrapper))
                {
                    SerializedProperty levelDataProp = serialized.FindProperty("_levelData");
                    if (levelDataProp != null && levelDataProp.isArray && levelDataProp.arraySize > 0)
                    {
                        _cachedTotalLevels = levelDataProp.arraySize;
                        return;
                    }
                }
            }

            string[] levelAssets = AssetDatabase.FindAssets($"t:{nameof(LevelDataSO)}", new[] { "Assets/Data" });
            _cachedTotalLevels = levelAssets != null ? levelAssets.Length : 0;
        }

        private void RefreshDiskSaveSnapshot()
        {
            string path = SaveLoadManager.SaveFilePath;
            _diskSaveExists = !string.IsNullOrEmpty(path) && File.Exists(path);
            if (!_diskSaveExists)
            {
                _diskSavedLevel = 1;
                return;
            }

            try
            {
                GameData data = new SaveLoadManager().GetGameData();
                _diskSavedLevel = Mathf.Max(1, data.currentLevel);
            }
            catch (Exception)
            {
                _diskSavedLevel = 1;
            }
        }

        private static GameManager ResolveGameManager()
        {
            GameBootstrapper bootstrapper = FindFirstObjectByType<GameBootstrapper>();
            return bootstrapper != null ? bootstrapper.GameManager : null;
        }

        private static int ClampLevel(int level, int maxLevel)
        {
            return Mathf.Clamp(level, 1, Mathf.Max(1, maxLevel));
        }

        private static void RevealSaveFolder(string saveFilePath)
        {
            if (string.IsNullOrEmpty(saveFilePath))
                return;

            if (File.Exists(saveFilePath))
            {
                EditorUtility.RevealInFinder(saveFilePath);
                return;
            }

            string directory = Path.GetDirectoryName(saveFilePath);
            if (string.IsNullOrEmpty(directory))
                return;

            Directory.CreateDirectory(directory);
            EditorUtility.RevealInFinder(directory);
        }

        private void SetFeedback(string message, MessageType type)
        {
            _feedbackMessage = message;
            _feedbackType = type;
        }

        private void EnsureStyles()
        {
            if (_headerStyle != null)
                return;

            _headerStyle = new GUIStyle(EditorStyles.boldLabel)
            {
                fontSize = 14
            };
            _sectionTitleStyle = new GUIStyle(EditorStyles.boldLabel);
            _wrappedLabelStyle = new GUIStyle(EditorStyles.miniLabel)
            {
                wordWrap = true
            };
        }
    }
}
