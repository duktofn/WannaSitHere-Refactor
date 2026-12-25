using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Game.Core.Board;
using Game.Data.Board;
using Game.Data.Conditions;
using Game.Data.Levels;
using Game.Data.People;
using UnityEditor;
using UnityEngine;

namespace Game.Editor
{
    /// <summary>
    /// Exports all LevelDataSO assets and PersonDefinitionSO presets into a single
    /// JSON file compatible with level-designer.html.
    /// </summary>
    public static class LevelJsonExporter
    {
        private const string DefaultLevelsFolder = "Assets/Data/Level";
        private const string DefaultPersonsFolder = "Assets/Data/Person";

        [MenuItem("Tools/Export All Levels to JSON...")]
        public static void ExportAllLevelsMenu()
        {
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string savePath = EditorUtility.SaveFilePanel(
                "Export All Levels to JSON",
                projectRoot,
                "levels-export.json",
                "json");

            if (string.IsNullOrEmpty(savePath))
                return;

            ExportToPath(savePath);
        }

        public static int ExportToPath(string savePath)
        {
            var payload = new LevelBundleDto
            {
                exportedAt = DateTime.UtcNow.ToString("o"),
                personPresets = CollectPersonPresets(),
                levels = CollectLevels()
            };

            string json = JsonUtility.ToJson(payload, true);
            File.WriteAllText(savePath, json, Encoding.UTF8);

            Debug.Log($"[LevelJsonExporter] Exported {payload.levels.Count} levels and {payload.personPresets.Count} person presets to: {savePath}");
            EditorUtility.DisplayDialog(
                "Export Levels to JSON",
                $"Đã xuất {payload.levels.Count} level và {payload.personPresets.Count} nhân vật ra:\n{savePath}",
                "OK");

            return payload.levels.Count;
        }

        private static List<PersonPresetDto> CollectPersonPresets()
        {
            string[] guids = AssetDatabase.FindAssets("t:PersonDefinitionSO", new[] { DefaultPersonsFolder });
            var presets = new List<PersonPresetDto>(guids.Length);

            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                PersonDefinitionSO asset = AssetDatabase.LoadAssetAtPath<PersonDefinitionSO>(path);
                if (asset == null)
                    continue;

                presets.Add(new PersonPresetDto
                {
                    name = string.IsNullOrWhiteSpace(asset.personName) ? asset.name : asset.personName,
                    trait = (int)asset.trait
                });
            }

            presets.Sort((a, b) =>
            {
                int cmp = a.trait.CompareTo(b.trait);
                return cmp != 0 ? cmp : string.Compare(a.name, b.name, StringComparison.Ordinal);
            });

            return presets;
        }

        private static List<LevelDto> CollectLevels()
        {
            string[] guids = AssetDatabase.FindAssets("t:LevelDataSO", new[] { DefaultLevelsFolder });
            var assets = new List<LevelDataSO>(guids.Length);

            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                LevelDataSO asset = AssetDatabase.LoadAssetAtPath<LevelDataSO>(path);
                if (asset != null)
                    assets.Add(asset);
            }

            assets.Sort((a, b) => ExtractLevelNumber(a.name).CompareTo(ExtractLevelNumber(b.name)));

            var result = new List<LevelDto>(assets.Count);
            for (int i = 0; i < assets.Count; i++)
                result.Add(ConvertLevel(assets[i]));

            return result;
        }

        private static LevelDto ConvertLevel(LevelDataSO level)
        {
            int mainW = level.mainGrid != null ? level.mainGrid.GridSize.x : 4;
            int mainH = level.mainGrid != null ? level.mainGrid.GridSize.y : 4;
            int waitW = level.waitGrid != null ? level.waitGrid.GridSize.x : 6;
            int waitH = level.waitGrid != null ? level.waitGrid.GridSize.y : 2;

            var cells = new List<CellDto>(mainW * mainH);
            for (int y = 0; y < mainH; y++)
            {
                for (int x = 0; x < mainW; x++)
                {
                    CellDataSO cell = level.mainGrid != null ? level.mainGrid.Get(x, y) : null;
                    if (cell == null)
                    {
                        cells.Add(new CellDto { t = (int)CellType.Block, f = 0 });
                    }
                    else
                    {
                        cells.Add(new CellDto { t = (int)cell.type, f = (int)cell.food });
                    }
                }
            }

            var persons = new List<PersonDto>();
            if (level.personConfigs != null)
            {
                for (int i = 0; i < level.personConfigs.Count; i++)
                {
                    LevelPersonConfig cfg = level.personConfigs[i];
                    if (cfg == null)
                        continue;

                    var condDtos = new List<ConditionDto>();
                    if (cfg.conditions != null)
                    {
                        for (int c = 0; c < cfg.conditions.Count; c++)
                        {
                            ConditionDataSO cond = cfg.conditions[c];
                            if (cond == null)
                                continue;

                            condDtos.Add(new ConditionDto
                            {
                                type = (int)cond.type,
                                target = (int)cond.target,
                                targetTrait = (int)cond.targetTrait,
                                foodTarget = (int)cond.foodTarget
                            });
                        }
                    }

                    persons.Add(new PersonDto
                    {
                        name = cfg.definition != null ? cfg.definition.personName : "Unknown",
                        trait = cfg.definition != null ? (int)cfg.definition.trait : 0,
                        gridId = (int)cfg.gridId,
                        x = cfg.position.x,
                        y = cfg.position.y,
                        conditions = condDtos
                    });
                }
            }

            return new LevelDto
            {
                id = level.name,
                name = level.name,
                levelMove = level.levelMove,
                mainW = mainW,
                mainH = mainH,
                waitW = waitW,
                waitH = waitH,
                cells = cells,
                persons = persons
            };
        }

        private static int ExtractLevelNumber(string name)
        {
            Match match = Regex.Match(name ?? string.Empty, @"\d+");
            return match.Success && int.TryParse(match.Value, out int num) ? num : int.MaxValue;
        }

        [Serializable]
        private sealed class LevelBundleDto
        {
            public string exportedAt;
            public List<PersonPresetDto> personPresets;
            public List<LevelDto> levels;
        }

        [Serializable]
        private sealed class PersonPresetDto
        {
            public string name;
            public int trait;
        }

        [Serializable]
        private sealed class LevelDto
        {
            public string id;
            public string name;
            public int levelMove;
            public int mainW;
            public int mainH;
            public int waitW;
            public int waitH;
            public List<CellDto> cells;
            public List<PersonDto> persons;
        }

        [Serializable]
        private sealed class CellDto
        {
            public int t;
            public int f;
        }

        [Serializable]
        private sealed class PersonDto
        {
            public string name;
            public int trait;
            public int gridId;
            public int x;
            public int y;
            public List<ConditionDto> conditions;
        }

        [Serializable]
        private sealed class ConditionDto
        {
            public int type;
            public int target;
            public int targetTrait;
            public int foodTarget;
        }
    }
}
