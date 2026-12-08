using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Cysharp.Threading.Tasks;
using PrimeTween;
using UnityEngine;
using Game.Core.Board;
using Game.Core.Booster;
using Game.Core.Conditions;
using Game.Core.Levels;
using Game.Core.People;
using Game.Events;
using Game.View.People;
using Game.App;
using Game.View.Audio;
using Game.View.VFX;

namespace Game.View.Board
{
    public class GridManager : MonoBehaviour
    {
        private Grid<CellRuntimeData> _main;
        private Grid<CellRuntimeData> _wait;
        private LevelRuntimeData _currentLevel;
        private LevelManager _levelManager;
        private readonly Dictionary<CellRuntimeData, CellView> _cellViewMap = new();

        [SerializeField] private PersonMover personMoveManager;
        [SerializeField] private GameObject cellPrefabs;
        [SerializeField] private List<Vector2Int> adjacent = new()
        {
            Vector2Int.right,
            Vector2Int.left,
            Vector2Int.up,
            Vector2Int.down
        };
        [SerializeField] private Transform gridRoot;

        [Header("Level Spawn")]
        [SerializeField, Min(0f)] private float _spawnDuration = 0.25f;
        [SerializeField, Min(0f)] private float _personSpawnInterval = 0.15f;
        [SerializeField, Min(1f)] private float _spawnPeakScale = 1.12f;

        [Header("Win Feedback")]
        [SerializeField, Min(0f)] private float _winFeedbackDuration = 0.4f;
        [SerializeField, Min(1f)] private float _winPeakScale = 1.15f;
        [SerializeField, Min(0f)] private float _winPanelDelay = 0.1f;

        private readonly List<(Transform Target, Vector3 Scale, PersonView Person)> _spawnVisuals = new();
        private CancellationTokenSource _animationCancellation;

        [Header("Visual Effects")]
        [SerializeField] private VfxPlayer _vfxPlayer;

        [Header("Audio")]
        [SerializeField] private AudioPlayer _audioPlayer;

        public LevelManager LevelManager => _levelManager;
        public Transform WorldRoot => gridRoot != null ? gridRoot : transform;
        public List<Vector2Int> AdjacentOffsets => adjacent;
        public bool IsGameplayInputEnabled => _gameplayInputEnabled;
        private bool _gameplayInputEnabled = true;

        private void Awake()
        {
            if (personMoveManager == null)
                personMoveManager = GetComponent<PersonMover>();
        }

        public void Initialize(LevelRuntimeData level, LevelManager levelManager)
        {
            _currentLevel = level;
            _main = level?.MainGrid;
            _wait = level?.WaitGrid;
            _levelManager = levelManager;
        }

        public void SetGameplayInputEnabled(bool enabled)
        {
            _gameplayInputEnabled = enabled;
            foreach (CellView cellView in _cellViewMap.Values)
                ApplyInputState(cellView);
        }

        public void ClearGrids()
        {
            _animationCancellation?.Cancel();
            _spawnVisuals.Clear();
            _vfxPlayer?.StopAll();
            _cellViewMap.Clear();
            if (gridRoot == null) return;
            for (int i = gridRoot.childCount - 1; i >= 0; i--)
            {
                Destroy(gridRoot.GetChild(i).gameObject);
            }
        }

        public void CreateMainGrid()
        {
            if (_main == null)
                _main = _currentLevel?.MainGrid;

            if (_main == null) return;

            foreach (CellRuntimeData c in _main.GridContent)
            {
                if (c == null) continue;

                Vector2 step = _main.CellDistance + _main.CellSize;
                Vector3 cellOffset = new Vector3((c.Index.x - (_main.GridSize.x - 1) / 2f) * step.x,
                                                 (c.Index.y - (_main.GridSize.y - 1) / 2f) * step.y,
                                                 0f)
                                     + GetGridWorldPos(_main);

                GameObject tmpCell = Instantiate(cellPrefabs, cellOffset, Quaternion.identity, gridRoot);
                CellView cellView = tmpCell.GetComponent<CellView>();
                cellView.BindAudioPlayer(_audioPlayer);
                cellView.BindData(c, personMoveManager);
                cellView.CurrentPersonView?.BindVfxPlayer(_vfxPlayer);
                _cellViewMap[c] = cellView;
                ApplyInputState(cellView);

                if (c.CurrentPerson != null)
                    CheckPersonCondition(c, c.CurrentPerson, c.OwnGrid);

                PrepareSpawnVisual(cellView);
            }
        }

        public void CreateWaitGrid()
        {
            if (_wait == null)
                _wait = _currentLevel?.WaitGrid;

            if (_wait == null) return;

            foreach (CellRuntimeData c in _wait.GridContent)
            {
                if (c == null) continue;

                Vector2 step = _wait.CellDistance + _wait.CellSize;
                Vector3 cellOffset = new Vector3((c.Index.x - (_wait.GridSize.x - 1) / 2f) * step.x,
                                                 (c.Index.y - (_wait.GridSize.y - 1) / 2f) * step.y,
                                                 0f)
                                     + GetGridWorldPos(_wait);

                GameObject tmpCell = Instantiate(cellPrefabs, cellOffset, Quaternion.identity, gridRoot);
                CellView cellView = tmpCell.GetComponent<CellView>();
                cellView.BindAudioPlayer(_audioPlayer);
                cellView.BindData(c, personMoveManager);
                cellView.CurrentPersonView?.BindVfxPlayer(_vfxPlayer);
                _cellViewMap[c] = cellView;
                ApplyInputState(cellView);

                if (c.CurrentPerson != null)
                    CheckPersonCondition(c, c.CurrentPerson, c.OwnGrid);

                PrepareSpawnVisual(cellView);
            }
        }

        private void OnDisable()
        {
            _animationCancellation?.Cancel();
        }

        private void PrepareSpawnVisual(CellView cellView)
        {
            PersonView person = cellView.CurrentPersonView;
            Transform target = person != null ? person.transform
                : cellView.GetCellType() == CellType.Food ? cellView.transform : null;
            if (target == null)
                return;

            person?.CancelFeedback();
            _spawnVisuals.Add((target, target.localScale, person));
            target.localScale = Vector3.zero;
        }

        public Task PlayLevelSpawnAsync(CancellationToken cancellationToken)
        {
            return PlayBoardAnimationAsync(true, cancellationToken);
        }

        public Task PlayWinFeedbackAsync(CancellationToken cancellationToken)
        {
            return PlayBoardAnimationAsync(false, cancellationToken);
        }

        private async Task PlayBoardAnimationAsync(bool spawning, CancellationToken cancellationToken)
        {
            _animationCancellation?.Cancel();
            using (CancellationTokenSource animation = CancellationTokenSource.CreateLinkedTokenSource(
                       cancellationToken, this.GetCancellationTokenOnDestroy()))
            {
                _animationCancellation = animation;
                var visuals = _spawnVisuals.ToArray();
                Sequence sequence = default;
                try
                {
                    animation.Token.ThrowIfCancellationRequested();
                    if (!spawning)
                    {
                        // The outcome is raised before PersonMover schedules the final placement.
                        await UniTask.Yield(PlayerLoopTiming.Update, animation.Token);
                        foreach (var visual in visuals)
                        {
                            PersonView person = visual.Person;
                            if (person != null)
                                await UniTask.WaitUntil(() => person == null || !person.IsPlayingFeedback,
                                    cancellationToken: animation.Token);
                        }
                    }

                    float duration = Mathf.Max(0f, spawning ? _spawnDuration : _winFeedbackDuration);
                    float peak = Mathf.Max(1f, spawning ? _spawnPeakScale : _winPeakScale);
                    float growDuration = duration * (spawning ? 0.7f : 0.5f);
                    int personIndex = 0;
                    foreach (var visual in visuals)
                    {
                        if (visual.Target == null || !visual.Target.gameObject.activeInHierarchy ||
                            (!spawning && visual.Person == null))
                            continue;

                        visual.Person?.CancelFeedback();
                        Tween.StopAll(visual.Target);
                        Vector3 startScale = spawning ? Vector3.zero : visual.Scale;
                        visual.Target.localScale = startScale;
                        float delay = spawning && visual.Person != null
                            ? personIndex * Mathf.Max(0f, _personSpawnInterval) : 0f;
                        int currentPersonIndex = spawning && visual.Person != null ? personIndex++ : -1;
                        if (duration <= 0f)
                            continue;

                        if (!sequence.isAlive)
                            sequence = Sequence.Create(useUnscaledTime: true);
                        if (currentPersonIndex >= 0 && _audioPlayer != null)
                        {
                            float spawnPitch = Mathf.Min(1.36f, 1f + currentPersonIndex * 0.045f);
                            _ = sequence.InsertCallback(delay, () => _audioPlayer?.Play(AudioCueId.PersonSpawn, spawnPitch));
                        }
                        _ = sequence.Insert(delay, Tween.Scale(visual.Target, startScale,
                            visual.Scale * peak, growDuration, Ease.OutCubic));
                        _ = sequence.Insert(delay + growDuration, Tween.Scale(visual.Target,
                            visual.Scale * peak, visual.Scale, duration - growDuration, Ease.InOutSine));
                    }

                    await UniTask.WaitUntil(() => !sequence.isAlive, cancellationToken: animation.Token);
                    if (!spawning && _winPanelDelay > 0f)
                        await UniTask.Delay(System.TimeSpan.FromSeconds(_winPanelDelay),
                            ignoreTimeScale: true, cancellationToken: animation.Token);
                }
                finally
                {
                    sequence.Stop();
                    foreach (var visual in visuals)
                    {
                        if (visual.Target != null && (spawning || visual.Person != null))
                            visual.Target.localScale = visual.Scale;
                    }
                    if (_animationCancellation == animation)
                        _animationCancellation = null;
                }
            }
        }

        private Vector3 GetGridWorldPos(Grid<CellRuntimeData> grid)
        {
            Camera mainCam = Camera.main;
            if (mainCam == null) return Vector3.zero;

            float distanceToCam = Mathf.Abs(mainCam.transform.position.z);
            Vector3 worldPoint = mainCam.ViewportToWorldPoint(new Vector3(grid.PosX, grid.PosY, distanceToCam));
            worldPoint.z = 0;
            return worldPoint;
        }

        public List<CellRuntimeData> GetAdjacentCells(Vector2Int index, Grid<CellRuntimeData> grid)
        {
            return _levelManager?.GetAdjacentCells(index, grid) ?? new List<CellRuntimeData>();
        }

        public bool IsConditionSatisfied(CellView cell, ConditionRuntimeData condition)
        {
            return _levelManager?.IsConditionSatisfied(cell?.RuntimeData, condition) ?? false;
        }

        public bool TryMovePerson(
            CellView sourceCell,
            CellView targetCell,
            PersonRuntimeData person)
        {
            if (!_gameplayInputEnabled)
                return false;

            return _levelManager?.TryMovePerson(sourceCell?.RuntimeData, targetCell?.RuntimeData, person) ?? false;
        }

        private void ApplyInputState(CellView cellView)
        {
            cellView?.SetInputEnabled(_gameplayInputEnabled);
        }

        public void CheckPersonCondition(CellRuntimeData containCell, PersonRuntimeData person, GridId cellGrid)
        {
            _levelManager?.CheckPersonCondition(containCell, person, cellGrid);
        }

        /// <summary>
        /// Visually reverts a move by looking up CellViews from domain data
        /// and delegating the animation to <see cref="PersonMover.RevertMove"/>.
        /// </summary>
        public void RevertMoveView(MoveRecord record)
        {
            if (!_cellViewMap.TryGetValue(record.SourceCell, out CellView sourceCellView)) return;
            if (!_cellViewMap.TryGetValue(record.TargetCell, out CellView targetCellView)) return;

            personMoveManager.RevertMove(sourceCellView, targetCellView);
        }

        /// <summary>
        /// Finds the <see cref="CellView"/> associated with a given <see cref="CellRuntimeData"/>.
        /// Returns null if not found (e.g. cell from a previous level).
        /// </summary>
        public CellView FindCellView(CellRuntimeData cellData)
        {
            if (cellData == null) return null;
            _cellViewMap.TryGetValue(cellData, out CellView view);
            return view;
        }

        /// <summary>
        /// Finds the current view for a person regardless of which grid cell contains them.
        /// </summary>
        public PersonView FindPersonView(PersonRuntimeData person)
        {
            if (person == null) return null;

            foreach (KeyValuePair<CellRuntimeData, CellView> pair in _cellViewMap)
            {
                if (pair.Key?.CurrentPerson == person)
                    return pair.Value?.CurrentPersonView;
            }

            return null;
        }
    }
}
