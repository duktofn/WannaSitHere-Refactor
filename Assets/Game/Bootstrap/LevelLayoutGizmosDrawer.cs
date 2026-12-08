using System.Collections.Generic;
using Game.App;
using Game.Core.Board;
using Game.Core.Levels;
using Game.Core.People;
using Game.Data.Board;
using Game.Data.Levels;
using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace Game.Bootstrap
{
    /// <summary>
    /// Draws Scene-view wireframe Gizmos for a selected <see cref="LevelDataSO"/> or
    /// the active Play Mode <see cref="LevelRuntimeData"/> using exact <see cref="GridManager"/> coordinates.
    /// </summary>
    [ExecuteAlways]
    [AddComponentMenu("Game/Debug/Level Layout Gizmos Drawer")]
    public class LevelLayoutGizmosDrawer : MonoBehaviour
    {
        private static readonly Color FoodGizmoColor = new Color(1f, 0.55f, 0.15f, 0.95f);
        private static readonly Color BlockGizmoColor = new Color(0.85f, 0.30f, 0.30f, 0.85f);
        private static readonly Color EditPersonGizmoColor = new Color(0.35f, 0.90f, 0.45f, 0.95f);

        [Header("Level Source")]
        [SerializeField] private List<LevelDataSO> levels = new();
        [SerializeField, Min(0)] private int levelIndex = 0;
        [SerializeField] private LevelDataSO _levelOverride = null;
        [SerializeField] private GameBootstrapper _bootstrapper = null;

        [Header("Display")]
        [SerializeField] private bool _showActiveRuntimeGridInPlayMode = true;
        [SerializeField] private Color _mainGridColor = Color.cyan;
        [SerializeField] private Color _waitGridColor = Color.yellow;
        [SerializeField] private bool _showNullCells = true;
        [SerializeField] private bool _showCellDetails = true;
#if !UNITY_EDITOR
#pragma warning disable CS0414
#endif
        [SerializeField] private bool _showLabels = true;
#if !UNITY_EDITOR
#pragma warning restore CS0414
#endif

        private readonly Dictionary<(GridId, Vector2Int), LevelPersonConfig> _personLookup = new();
        private bool _searchedBootstrapper;
        private Camera _cachedFallbackCamera;
        private bool _searchedFallbackCamera;

#if UNITY_EDITOR
        private static GUIStyle _labelStyle;
        private readonly List<LevelDataSO> _cachedBootstrapperLevels = new();
        private GameBootstrapper _cachedLevelsOwner;
#endif

        private void OnEnable()
        {
            InvalidateSceneCaches();
#if UNITY_EDITOR
            EditorApplication.hierarchyChanged += HandleEditorHierarchyChanged;
            Undo.undoRedoPerformed += HandleUndoRedoPerformed;
            RefreshBootstrapperLevelsCache(force: true);
#endif
        }

        private void OnDisable()
        {
#if UNITY_EDITOR
            EditorApplication.hierarchyChanged -= HandleEditorHierarchyChanged;
            Undo.undoRedoPerformed -= HandleUndoRedoPerformed;
#endif
        }

        private void OnTransformParentChanged()
        {
            InvalidateSceneCaches();
        }

        private void OnValidate()
        {
            InvalidateSceneCaches();
#if UNITY_EDITOR
            RefreshBootstrapperLevelsCache(force: true);
#endif
            int count = GetAvailableLevelCount();
            if (count > 0)
                levelIndex = Mathf.Clamp(levelIndex, 0, count - 1);
            else
                levelIndex = Mathf.Max(0, levelIndex);
        }

        private void OnDrawGizmos()
        {
            if (!isActiveAndEnabled)
                return;

            if (_showActiveRuntimeGridInPlayMode && Application.isPlaying && TryGetRuntimeLevel(out LevelRuntimeData runtimeLevel))
            {
                Camera runtimeCam = ResolveSceneCamera();
                DrawRuntimeGrid(runtimeLevel.MainGrid, _mainGridColor, runtimeCam);
                DrawRuntimeGrid(runtimeLevel.WaitGrid, _waitGridColor, runtimeCam);
                return;
            }

            LevelDataSO level = GetSelectedLevelAsset();
            if (level == null)
                return;

            Camera sceneCam = ResolveSceneCamera();
            BuildPersonLookup(level);
            DrawDataGrid(level.mainGrid, GridId.MainGrid, _mainGridColor, sceneCam);
            DrawDataGrid(level.waitGrid, GridId.WaitGrid, _waitGridColor, sceneCam);
        }

        private void InvalidateSceneCaches()
        {
            _searchedBootstrapper = false;
            _cachedFallbackCamera = null;
            _searchedFallbackCamera = false;
        }

        private bool TryGetRuntimeLevel(out LevelRuntimeData runtimeLevel)
        {
            GameBootstrapper bootstrapper = ResolveBootstrapper();
            GameManager gameManager = bootstrapper != null ? bootstrapper.GameManager : null;
            runtimeLevel = gameManager?.ActiveLevelManager?.CurrentLevel;
            return runtimeLevel != null;
        }

        private LevelDataSO GetSelectedLevelAsset()
        {
            if (_levelOverride != null)
                return _levelOverride;

            if (levels != null && levels.Count > 0)
                return levels[Mathf.Clamp(levelIndex, 0, levels.Count - 1)];

#if UNITY_EDITOR
            return GetCachedBootstrapperLevelAt(levelIndex);
#else
            return null;
#endif
        }

        private int GetAvailableLevelCount()
        {
            if (levels != null && levels.Count > 0)
                return levels.Count;

#if UNITY_EDITOR
            return GetCachedBootstrapperLevelCount();
#else
            return 0;
#endif
        }

        private GameBootstrapper ResolveBootstrapper()
        {
            if (_bootstrapper == null && !_searchedBootstrapper)
            {
                _bootstrapper = GetComponent<GameBootstrapper>();
                if (_bootstrapper == null)
                    _bootstrapper = FindFirstObjectByType<GameBootstrapper>();
                _searchedBootstrapper = true;
            }

            return _bootstrapper;
        }

        private Camera ResolveSceneCamera()
        {
            Camera mainCam = Camera.main;
            if (mainCam != null)
                return mainCam;

            if (_cachedFallbackCamera == null && !_searchedFallbackCamera)
            {
                _cachedFallbackCamera = FindFirstObjectByType<Camera>();
                _searchedFallbackCamera = true;
            }

            return _cachedFallbackCamera;
        }

        private void BuildPersonLookup(LevelDataSO level)
        {
            _personLookup.Clear();
            if (level.personConfigs == null)
                return;

            for (int i = 0; i < level.personConfigs.Count; i++)
            {
                LevelPersonConfig config = level.personConfigs[i];
                if (config == null)
                    continue;

                _personLookup[(config.gridId, config.position)] = config;
            }
        }

        private void DrawDataGrid(Grid<CellDataSO> grid, GridId gridId, Color gridColor, Camera sceneCamera)
        {
            if (grid == null || grid.GridSize.x <= 0 || grid.GridSize.y <= 0)
                return;

            Vector3 worldOrigin = GetGridWorldPos(grid.PosX, grid.PosY, sceneCamera);
            Vector2 step = grid.CellDistance + grid.CellSize;
            Vector3 wireSize = GetWireCellSize(grid.CellSize);

            for (int x = 0; x < grid.GridSize.x; x++)
            {
                for (int y = 0; y < grid.GridSize.y; y++)
                {
                    CellDataSO cell = grid.Get(x, y);
                    if (cell == null && !_showNullCells)
                        continue;

                    Vector3 cellCenter = ComputeCellCenter(x, y, grid.GridSize, step, worldOrigin);
                    if (cell == null)
                    {
                        DrawNullCell(cellCenter, wireSize, gridColor);
                        continue;
                    }

                    _personLookup.TryGetValue((gridId, new Vector2Int(x, y)), out LevelPersonConfig personConfig);
                    string personName = personConfig?.definition != null ? personConfig.definition.personName : null;

                    DrawCellGizmo(
                        cellCenter,
                        wireSize,
                        gridColor,
                        cell.type,
                        cell.food,
                        hasPerson: personConfig != null,
                        personColor: EditPersonGizmoColor,
                        x: x,
                        y: y,
                        personLabel: personName);
                }
            }
        }

        private void DrawRuntimeGrid(Grid<CellRuntimeData> grid, Color gridColor, Camera sceneCamera)
        {
            if (grid == null || grid.GridSize.x <= 0 || grid.GridSize.y <= 0)
                return;

            Vector3 worldOrigin = GetGridWorldPos(grid.PosX, grid.PosY, sceneCamera);
            Vector2 step = grid.CellDistance + grid.CellSize;
            Vector3 wireSize = GetWireCellSize(grid.CellSize);

            for (int x = 0; x < grid.GridSize.x; x++)
            {
                for (int y = 0; y < grid.GridSize.y; y++)
                {
                    CellRuntimeData cell = grid.Get(x, y);
                    if (cell == null && !_showNullCells)
                        continue;

                    Vector3 cellCenter = ComputeCellCenter(x, y, grid.GridSize, step, worldOrigin);
                    if (cell == null)
                    {
                        DrawNullCell(cellCenter, wireSize, gridColor);
                        continue;
                    }

                    PersonRuntimeData person = cell.CurrentPerson;
                    Color personColor = person != null ? GetRuntimePersonColor(person.State) : EditPersonGizmoColor;
                    string personName = person != null ? person.PersonName : null;

                    DrawCellGizmo(
                        cellCenter,
                        wireSize,
                        gridColor,
                        cell.Type,
                        cell.Food,
                        hasPerson: person != null,
                        personColor: personColor,
                        x: x,
                        y: y,
                        personLabel: personName);
                }
            }
        }

        private static void DrawNullCell(Vector3 center, Vector3 wireSize, Color gridColor)
        {
            Gizmos.color = new Color(gridColor.r, gridColor.g, gridColor.b, gridColor.a * 0.25f);
            Gizmos.DrawWireCube(center, wireSize);
        }

        private void DrawCellGizmo(
            Vector3 cellCenter,
            Vector3 wireSize,
            Color gridColor,
            CellType cellType,
            Food food,
            bool hasPerson,
            Color personColor,
            int x,
            int y,
            string personLabel)
        {
            Gizmos.color = cellType == CellType.Block ? BlockGizmoColor : gridColor;
            Gizmos.DrawWireCube(cellCenter, wireSize);

            if (_showCellDetails)
            {
                if (cellType == CellType.Block)
                {
                    Vector3 half = new Vector3(wireSize.x * 0.42f, wireSize.y * 0.42f, 0f);
                    Gizmos.color = BlockGizmoColor;
                    Gizmos.DrawLine(cellCenter - half, cellCenter + half);
                    Gizmos.DrawLine(
                        cellCenter + new Vector3(-half.x, half.y, 0f),
                        cellCenter + new Vector3(half.x, -half.y, 0f));
                }
                else if (cellType == CellType.Food)
                {
                    Gizmos.color = FoodGizmoColor;
                    Gizmos.DrawWireCube(
                        cellCenter,
                        new Vector3(wireSize.x * 0.65f, wireSize.y * 0.65f, wireSize.z));
                }
                else if (hasPerson)
                {
                    Gizmos.color = personColor;
                    float radius = Mathf.Min(wireSize.x, wireSize.y) * 0.30f;
                    Gizmos.DrawWireSphere(cellCenter, radius);
                }
            }

#if UNITY_EDITOR
            if (_showLabels)
                DrawCellLabel(cellCenter, gridColor, cellType, food, hasPerson, personColor, personLabel, x, y);
#endif
        }

        private static Vector3 ComputeCellCenter(
            int x,
            int y,
            Vector2Int gridSize,
            Vector2 step,
            Vector3 worldOrigin)
        {
            return new Vector3(
                (x - (gridSize.x - 1) / 2f) * step.x,
                (y - (gridSize.y - 1) / 2f) * step.y,
                0f) + worldOrigin;
        }

        private static Vector3 GetWireCellSize(Vector2 cellSize)
        {
            return new Vector3(
                Mathf.Max(Mathf.Abs(cellSize.x), 0.01f),
                Mathf.Max(Mathf.Abs(cellSize.y), 0.01f),
                0.01f);
        }

        private static Vector3 GetGridWorldPos(float posX, float posY, Camera sceneCamera)
        {
            if (sceneCamera == null)
                return Vector3.zero;

            float distanceToCam = Mathf.Abs(sceneCamera.transform.position.z);
            Vector3 worldPoint = sceneCamera.ViewportToWorldPoint(new Vector3(posX, posY, distanceToCam));
            worldPoint.z = 0f;
            return worldPoint;
        }

        private static Color GetRuntimePersonColor(PersonState state)
        {
            return state switch
            {
                PersonState.Happy => Color.green,
                PersonState.Angry => Color.red,
                _ => EditPersonGizmoColor
            };
        }

#if UNITY_EDITOR
        private void HandleEditorHierarchyChanged()
        {
            InvalidateSceneCaches();
            RefreshBootstrapperLevelsCache(force: true);
        }

        private void HandleUndoRedoPerformed()
        {
            RefreshBootstrapperLevelsCache(force: true);
        }

        private void RefreshBootstrapperLevelsCache(bool force)
        {
            GameBootstrapper bootstrapper = ResolveBootstrapper();
            if (!force && ReferenceEquals(bootstrapper, _cachedLevelsOwner))
                return;

            _cachedLevelsOwner = bootstrapper;
            _cachedBootstrapperLevels.Clear();
            if (bootstrapper == null)
                return;

            using (SerializedObject serialized = new SerializedObject(bootstrapper))
            {
                SerializedProperty levelDataProp = serialized.FindProperty("_levelData");
                if (levelDataProp == null || !levelDataProp.isArray)
                    return;

                for (int i = 0; i < levelDataProp.arraySize; i++)
                {
                    _cachedBootstrapperLevels.Add(
                        levelDataProp.GetArrayElementAtIndex(i).objectReferenceValue as LevelDataSO);
                }
            }
        }

        private int GetCachedBootstrapperLevelCount()
        {
            RefreshBootstrapperLevelsCache(force: false);
            return _cachedBootstrapperLevels.Count;
        }

        private LevelDataSO GetCachedBootstrapperLevelAt(int index)
        {
            RefreshBootstrapperLevelsCache(force: false);
            if (_cachedBootstrapperLevels.Count == 0)
                return null;

            return _cachedBootstrapperLevels[Mathf.Clamp(index, 0, _cachedBootstrapperLevels.Count - 1)];
        }

        private static void DrawCellLabel(
            Vector3 cellCenter,
            Color gridColor,
            CellType cellType,
            Food food,
            bool hasPerson,
            Color personColor,
            string personLabel,
            int x,
            int y)
        {
            if (_labelStyle == null)
            {
                GUIStyle baseStyle = EditorStyles.miniBoldLabel;
                _labelStyle = baseStyle != null ? new GUIStyle(baseStyle) : new GUIStyle();
                _labelStyle.alignment = TextAnchor.MiddleCenter;
                _labelStyle.fontSize = 10;
            }

            string detail = cellType switch
            {
                CellType.Food => food.ToString(),
                CellType.Block => "Block",
                _ => hasPerson ? (string.IsNullOrEmpty(personLabel) ? "Person" : personLabel) : null
            };

            string text = string.IsNullOrEmpty(detail) ? $"({x},{y})" : $"({x},{y})\n{detail}";
            Color labelColor = cellType == CellType.Block
                ? BlockGizmoColor
                : (cellType == CellType.Food ? FoodGizmoColor : (hasPerson ? personColor : gridColor));
            _labelStyle.normal.textColor = labelColor;
            Handles.Label(cellCenter, text, _labelStyle);
        }
#endif
    }
}
