using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Game.Data.Levels;
using UnityEditor;
using UnityEngine;

namespace Game.Editor
{
    /// <summary>
    /// Unity Editor window for measuring detailed level difficulty from LevelDataSO assets.
    /// Supports single-level inspection and batch analysis across all levels with wave-pacing checks.
    /// </summary>
    public sealed class LevelDifficultyWindow : EditorWindow
    {
        private const string DefaultLevelsFolder = "Assets/Data/Level";

        private LevelDataSO _selectedLevel;
        private LevelDifficultyReport _singleReport;
        private readonly List<LevelDifficultyReport> _batchReports = new();

        private float _weightC = 0.30f;
        private float _weightDp = 0.30f;
        private float _weightM = 0.40f;

        private Vector2 _scrollPosition;
        private bool _showPersonBreakdown = true;
        private string _statusMessage;

        [MenuItem("Tools/Level Difficulty Analyzer")]
        public static void ShowWindow()
        {
            LevelDifficultyWindow window = GetWindow<LevelDifficultyWindow>("Level Difficulty Analyzer");
            window.minSize = new Vector2(820f, 540f);
            window.Show();
        }

        private DifficultyWeights CurrentWeights => new(_weightC, _weightDp, _weightM);

        private void OnGUI()
        {
            EditorGUILayout.Space(6f);
            EditorGUILayout.LabelField("Level Difficulty Analyzer", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(
                "Formula: Difficulty = 100 * (wC * C + wDp * Dp + wM * M)\n" +
                "C = 0.80*T + 0.20*O | Dp = 0.25*L + 0.30*H + 0.45*Y | M = 0.70*Bt + 0.30*R",
                MessageType.Info);

            DrawWeightsSection();
            EditorGUILayout.Space(6f);

            _scrollPosition = EditorGUILayout.BeginScrollView(_scrollPosition);

            DrawSingleLevelSection();
            EditorGUILayout.Space(12f);
            DrawBatchSection();

            EditorGUILayout.EndScrollView();

            if (!string.IsNullOrEmpty(_statusMessage))
                EditorGUILayout.HelpBox(_statusMessage, MessageType.None);
        }

        private void DrawWeightsSection()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField("Weights:", GUILayout.Width(58f));
                _weightC = EditorGUILayout.FloatField("C", _weightC, GUILayout.Width(110f));
                _weightDp = EditorGUILayout.FloatField("Dp", _weightDp, GUILayout.Width(110f));
                _weightM = EditorGUILayout.FloatField("M", _weightM, GUILayout.Width(110f));

                float sum = _weightC + _weightDp + _weightM;
                Color prevColor = GUI.color;
                if (Mathf.Abs(sum - 1f) > 0.001f)
                    GUI.color = new Color(1f, 0.55f, 0.45f);
                EditorGUILayout.LabelField($"Sum = {sum:0.00}", GUILayout.Width(80f));
                GUI.color = prevColor;

                GUILayout.FlexibleSpace();
                if (GUILayout.Button("Reset (0.30 / 0.30 / 0.40)", GUILayout.Width(175f)))
                {
                    _weightC = 0.30f;
                    _weightDp = 0.30f;
                    _weightM = 0.40f;
                }
            }
        }

        private void DrawSingleLevelSection()
        {
            EditorGUILayout.LabelField("1. Single Level Inspection", EditorStyles.boldLabel);

            using (new EditorGUILayout.HorizontalScope())
            {
                var nextLevel = (LevelDataSO)EditorGUILayout.ObjectField(
                    "Level SO",
                    _selectedLevel,
                    typeof(LevelDataSO),
                    false);

                if (nextLevel != _selectedLevel)
                {
                    _selectedLevel = nextLevel;
                    _singleReport = _selectedLevel != null
                        ? LevelDifficultyAnalyzer.Analyze(_selectedLevel, CurrentWeights)
                        : null;
                }

                GUI.enabled = _selectedLevel != null;
                if (GUILayout.Button("Measure", GUILayout.Width(90f)))
                {
                    _singleReport = LevelDifficultyAnalyzer.Analyze(_selectedLevel, CurrentWeights);
                }

                GUI.enabled = true;
            }

            if (_singleReport == null)
                return;

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                if (_singleReport.ValidationErrors.Count > 0)
                {
                    EditorGUILayout.HelpBox(
                        string.Join("\n", _singleReport.ValidationErrors),
                        MessageType.Error);
                }

                EditorGUILayout.LabelField(
                    $"{_singleReport.LevelName}   |   Difficulty: {_singleReport.Difficulty:0.00} / 100   |   Status: {_singleReport.StatusText}",
                    EditorStyles.boldLabel);

                EditorGUILayout.LabelField(
                    $"Layout: Seats(S)={_singleReport.SeatCount}, Persons(P)={_singleReport.PersonCount}, " +
                    $"Wait(W)={_singleReport.WaitCount}, Foods={_singleReport.FoodCount}, " +
                    $"LevelMove={_singleReport.LevelMove}, MinMoves(M*)={_singleReport.MinMoves}");

                EditorGUILayout.LabelField(
                    $"Condition (C={_singleReport.C:0.000}): T={_singleReport.T:0.000}, O={_singleReport.O:0.000}");

                EditorGUILayout.LabelField(
                    $"Dependency (Dp={_singleReport.Dp:0.000}): L={_singleReport.L:0.000}, " +
                    $"H={_singleReport.H:0.000} (d_max={_singleReport.MaxDependencyDepth}), " +
                    $"Y={_singleReport.Y:0.000} (cycle={_singleReport.CyclePersonCount})");

                EditorGUILayout.LabelField(
                    $"Move Pressure (M={_singleReport.M:0.000}): Bt={_singleReport.Bt:0.000}, R={_singleReport.R:0.000}");

                _showPersonBreakdown = EditorGUILayout.Foldout(_showPersonBreakdown, "Per-Person Breakdown");
                if (_showPersonBreakdown && _singleReport.PersonDetails.Count > 0)
                {
                    DrawPersonBreakdownTable(_singleReport.PersonDetails);
                }
            }
        }

        private static void DrawPersonBreakdownTable(List<PersonDifficultyDetail> details)
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                EditorGUILayout.LabelField("Person", EditorStyles.miniBoldLabel, GUILayout.Width(90f));
                EditorGUILayout.LabelField("Trait", EditorStyles.miniBoldLabel, GUILayout.Width(65f));
                EditorGUILayout.LabelField("Ri", EditorStyles.miniBoldLabel, GUILayout.Width(55f));
                EditorGUILayout.LabelField("Ti", EditorStyles.miniBoldLabel, GUILayout.Width(55f));
                EditorGUILayout.LabelField("Depth", EditorStyles.miniBoldLabel, GUILayout.Width(50f));
                EditorGUILayout.LabelField("Cycle", EditorStyles.miniBoldLabel, GUILayout.Width(45f));
                EditorGUILayout.LabelField("Conditions", EditorStyles.miniBoldLabel);
            }

            for (int i = 0; i < details.Count; i++)
            {
                PersonDifficultyDetail d = details[i];
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.LabelField(d.PersonName, GUILayout.Width(90f));
                    EditorGUILayout.LabelField(d.Trait.ToString(), GUILayout.Width(65f));
                    EditorGUILayout.LabelField(d.ExpectedValidSeatRatio.ToString("0.000"), GUILayout.Width(55f));
                    EditorGUILayout.LabelField(d.Tightness.ToString("0.000"), GUILayout.Width(55f));
                    EditorGUILayout.LabelField(d.DependencyDepth.HasValue ? d.DependencyDepth.Value.ToString() : "-", GUILayout.Width(50f));
                    EditorGUILayout.LabelField(d.InCycle ? "Yes" : "No", GUILayout.Width(45f));
                    EditorGUILayout.LabelField(d.ConditionsSummary);
                }
            }
        }

        private void DrawBatchSection()
        {
            EditorGUILayout.LabelField("2. Batch Analysis (All Levels)", EditorStyles.boldLabel);

            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Analyze All Levels in Assets/Data/Level", GUILayout.Height(26f)))
                {
                    AnalyzeAllLevels();
                }

                GUI.enabled = _batchReports.Count > 0;
                if (GUILayout.Button("Export CSV", GUILayout.Width(110f), GUILayout.Height(26f)))
                {
                    ExportCsv();
                }

                GUI.enabled = true;
            }

            if (_batchReports.Count == 0)
                return;

            EditorGUILayout.Space(4f);
            DrawBatchTable();
        }

        private void AnalyzeAllLevels()
        {
            _batchReports.Clear();
            string[] guids = AssetDatabase.FindAssets("t:LevelDataSO", new[] { DefaultLevelsFolder });
            var levels = new List<LevelDataSO>(guids.Length);

            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                LevelDataSO asset = AssetDatabase.LoadAssetAtPath<LevelDataSO>(path);
                if (asset != null)
                    levels.Add(asset);
            }

            levels.Sort((a, b) => ExtractLevelNumber(a.name).CompareTo(ExtractLevelNumber(b.name)));

            DifficultyWeights weights = CurrentWeights;
            for (int i = 0; i < levels.Count; i++)
                _batchReports.Add(LevelDifficultyAnalyzer.Analyze(levels[i], weights));

            int invalidCount = 0;
            double totalDiff = 0.0;
            for (int i = 0; i < _batchReports.Count; i++)
            {
                if (!_batchReports[i].IsValid || !_batchReports[i].IsSolvable || !_batchReports[i].IsSolvableWithinMoves)
                    invalidCount++;
                totalDiff += _batchReports[i].Difficulty;
            }

            double avg = _batchReports.Count > 0 ? totalDiff / _batchReports.Count : 0.0;
            _statusMessage = $"Analyzed {_batchReports.Count} levels. Avg Difficulty = {avg:0.00}. Invalid/Unsolvable = {invalidCount}.";
        }

        private void DrawBatchTable()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                EditorGUILayout.LabelField("Level", EditorStyles.miniBoldLabel, GUILayout.Width(68f));
                EditorGUILayout.LabelField("Diff", EditorStyles.miniBoldLabel, GUILayout.Width(52f));
                EditorGUILayout.LabelField("C", EditorStyles.miniBoldLabel, GUILayout.Width(48f));
                EditorGUILayout.LabelField("T", EditorStyles.miniBoldLabel, GUILayout.Width(48f));
                EditorGUILayout.LabelField("O", EditorStyles.miniBoldLabel, GUILayout.Width(48f));
                EditorGUILayout.LabelField("Dp", EditorStyles.miniBoldLabel, GUILayout.Width(48f));
                EditorGUILayout.LabelField("L", EditorStyles.miniBoldLabel, GUILayout.Width(48f));
                EditorGUILayout.LabelField("H", EditorStyles.miniBoldLabel, GUILayout.Width(48f));
                EditorGUILayout.LabelField("Y", EditorStyles.miniBoldLabel, GUILayout.Width(48f));
                EditorGUILayout.LabelField("M", EditorStyles.miniBoldLabel, GUILayout.Width(48f));
                EditorGUILayout.LabelField("Bt", EditorStyles.miniBoldLabel, GUILayout.Width(48f));
                EditorGUILayout.LabelField("M*/Mv", EditorStyles.miniBoldLabel, GUILayout.Width(52f));
                EditorGUILayout.LabelField("Status", EditorStyles.miniBoldLabel);
            }

            for (int i = 0; i < _batchReports.Count; i++)
            {
                LevelDifficultyReport r = _batchReports[i];
                bool hasWaveWarning = CheckWaveOrderViolation(i);

                Color prevColor = GUI.color;
                if (!r.IsValid || !r.IsSolvable || !r.IsSolvableWithinMoves)
                    GUI.color = new Color(1f, 0.55f, 0.55f);
                else if (hasWaveWarning)
                    GUI.color = new Color(1f, 0.9f, 0.55f);

                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button(r.LevelName, EditorStyles.linkLabel, GUILayout.Width(68f)))
                    {
                        _selectedLevel = r.Asset;
                        _singleReport = r;
                        EditorGUIUtility.PingObject(r.Asset);
                    }

                    EditorGUILayout.LabelField(r.Difficulty.ToString("0.00"), GUILayout.Width(52f));
                    EditorGUILayout.LabelField(r.C.ToString("0.000"), GUILayout.Width(48f));
                    EditorGUILayout.LabelField(r.T.ToString("0.000"), GUILayout.Width(48f));
                    EditorGUILayout.LabelField(r.O.ToString("0.000"), GUILayout.Width(48f));
                    EditorGUILayout.LabelField(r.Dp.ToString("0.000"), GUILayout.Width(48f));
                    EditorGUILayout.LabelField(r.L.ToString("0.000"), GUILayout.Width(48f));
                    EditorGUILayout.LabelField(r.H.ToString("0.000"), GUILayout.Width(48f));
                    EditorGUILayout.LabelField(r.Y.ToString("0.000"), GUILayout.Width(48f));
                    EditorGUILayout.LabelField(r.M.ToString("0.000"), GUILayout.Width(48f));
                    EditorGUILayout.LabelField(r.Bt.ToString("0.000"), GUILayout.Width(48f));
                    EditorGUILayout.LabelField($"{r.MinMoves}/{r.LevelMove}", GUILayout.Width(52f));
                    EditorGUILayout.LabelField(hasWaveWarning ? $"{r.StatusText} (Wave Check)" : r.StatusText);
                }

                GUI.color = prevColor;
            }
        }

        private bool CheckWaveOrderViolation(int index)
        {
            // Skip Lv 1 & 2 (indices 0, 1) as tutorial
            if (index < 2)
                return false;

            double current = _batchReports[index].Difficulty;
            int tier = index % 5;

            // Within wave: strictly increasing from previous tier
            if (tier > 0 && current <= _batchReports[index - 1].Difficulty)
                return true;

            // Across waves: same tier must be harder than previous wave's same tier
            if (index >= 5 && current <= _batchReports[index - 5].Difficulty)
                return true;

            return false;
        }

        private void ExportCsv()
        {
            string savePath = EditorUtility.SaveFilePanel(
                "Export Level Difficulty CSV",
                Application.dataPath,
                "LevelDifficultyReport.csv",
                "csv");

            if (string.IsNullOrEmpty(savePath))
                return;

            var sb = new StringBuilder();
            sb.AppendLine("Level,Difficulty,C,T,O,Dp,L,H,Y,M,Bt,R,M*,LevelMove,S,P,W,Status");

            CultureInfo inv = CultureInfo.InvariantCulture;
            for (int i = 0; i < _batchReports.Count; i++)
            {
                LevelDifficultyReport r = _batchReports[i];
                sb.AppendLine(string.Format(
                    inv,
                    "{0},{1:0.00},{2:0.000},{3:0.000},{4:0.000},{5:0.000},{6:0.000},{7:0.000},{8:0.000},{9:0.000},{10:0.000},{11:0.000},{12},{13},{14},{15},{16},{17}",
                    r.LevelName,
                    r.Difficulty,
                    r.C, r.T, r.O,
                    r.Dp, r.L, r.H, r.Y,
                    r.M, r.Bt, r.R,
                    r.MinMoves, r.LevelMove,
                    r.SeatCount, r.PersonCount, r.WaitCount,
                    r.StatusText));
            }

            File.WriteAllText(savePath, sb.ToString(), Encoding.UTF8);
            _statusMessage = $"Exported {_batchReports.Count} rows to {savePath}";
        }

        private static int ExtractLevelNumber(string name)
        {
            Match match = Regex.Match(name ?? string.Empty, @"\d+");
            return match.Success && int.TryParse(match.Value, out int num) ? num : int.MaxValue;
        }
    }
}
