using System.Collections.Generic;
using Game.Events;
using Game.View.Audio;
using PrimeTween;
using UnityEngine;

namespace Game.View.UI
{
    /// <summary>
    /// Coordinates the interactive wandering chick playground on the MainMenu:
    /// arena bounds, post-transition spawn presentation, scattered food targets,
    /// character bump collisions, and optional audio cues.
    /// </summary>
    public class MainMenuPlayground : MonoBehaviour
    {
        [Header("Arena")]
        [SerializeField] private RectTransform _arenaRect;
        [SerializeField, Min(0f)] private float _edgePadding = 46f;

        [Header("Actors & Food")]
        [SerializeField] private RectTransform[] _foodTargets;
        [SerializeField] private MainMenuWanderer[] _wanderers;

        [Header("Bump Interaction")]
        [SerializeField, Min(10f)] private float _bumpDistance = 76f;
        [SerializeField, Min(0.05f)] private float _bumpCooldown = 0.45f;
        [SerializeField, Min(0f)] private float _bumpKnockback = 42f;

        [Header("Food Spawn Animation")]
        [SerializeField] private bool _randomizeFoodOnEnable = true;
        [SerializeField, Min(10f)] private float _foodMinSpacing = 64f;
        [SerializeField, Min(0f)] private float _foodDropHeight = 55f;
        [SerializeField, Min(0.05f)] private float _foodDropDuration = 0.34f;
        [SerializeField, Min(0f)] private float _foodDropStagger = 0.045f;

        [Header("Chick Spawn Animation (In-Game Match)")]
        [SerializeField, Min(0f)] private float _chickSpawnStartDelay = 0.12f;
        [SerializeField, Min(0.05f)] private float _chickSpawnDuration = 0.32f;
        [SerializeField, Min(1f)] private float _chickSpawnPeakScale = 1.16f;
        [SerializeField, Min(0f)] private float _chickSpawnInterval = 0.11f;

        [Header("Transition & Audio (Optional)")]
        [SerializeField] private TransitionController _transitionController;
        [SerializeField] private AudioPlayer _audioPlayer;

        private readonly Dictionary<MainMenuWanderer, float> _lastBumpedTime = new();
        private readonly List<Tween> _foodTweens = new();
        private readonly List<Vector2> _placedFoodPositions = new();
        private Sequence _chickSpawnSequence;
        private bool _subscribedToTransition;
        private bool _pendingSpawnAfterTransition;

        public RectTransform ArenaRect => _arenaRect != null ? _arenaRect : transform as RectTransform;

        private void Awake()
        {
            if (_arenaRect == null)
            {
                _arenaRect = transform as RectTransform;
            }

            ResolveOptionalServices();
        }

        private void OnEnable()
        {
            ResolveOptionalServices();
            SubscribeToTransition();

            bool waitForTransition = _transitionController != null &&
                (_transitionController.IsTransitioning ||
                 _transitionController.IsCovered ||
                 _transitionController.WillPlayOpenOnStart);

            if (waitForTransition)
            {
                _pendingSpawnAfterTransition = true;
                HideAllForSpawn();
            }
            else
            {
                _pendingSpawnAfterTransition = false;
                PlaySpawnSequence();
            }
        }

        private void OnDisable()
        {
            UnsubscribeFromTransition();
            _pendingSpawnAfterTransition = false;
            StopSpawnAnimations(restoreVisible: true);
            _lastBumpedTime.Clear();
        }

        private void ResolveOptionalServices()
        {
            if (_audioPlayer == null)
            {
                _audioPlayer = FindFirstObjectByType<AudioPlayer>();
            }

            if (_transitionController == null)
            {
                _transitionController = FindFirstObjectByType<TransitionController>();
            }
        }

        private void SubscribeToTransition()
        {
            if (_transitionController == null || _subscribedToTransition)
                return;

            _transitionController.OnOpenCompleted += HandleTransitionOpenCompleted;
            _subscribedToTransition = true;
        }

        private void UnsubscribeFromTransition()
        {
            if (_transitionController == null || !_subscribedToTransition)
                return;

            _transitionController.OnOpenCompleted -= HandleTransitionOpenCompleted;
            _subscribedToTransition = false;
        }

        private void HandleTransitionOpenCompleted()
        {
            if (!isActiveAndEnabled || !_pendingSpawnAfterTransition)
                return;

            _pendingSpawnAfterTransition = false;
            PlaySpawnSequence();
        }

        private void HideAllForSpawn()
        {
            StopSpawnAnimations(restoreVisible: false);

            if (_foodTargets != null)
            {
                for (int i = 0; i < _foodTargets.Length; i++)
                {
                    if (_foodTargets[i] != null)
                    {
                        _foodTargets[i].localScale = Vector3.zero;
                    }
                }
            }

            if (_wanderers != null)
            {
                for (int i = 0; i < _wanderers.Length; i++)
                {
                    _wanderers[i]?.PrepareForSpawn();
                }
            }
        }

        public void PlaySpawnSequence()
        {
            StopSpawnAnimations(restoreVisible: false);

            if (_randomizeFoodOnEnable)
            {
                RandomizeAndDropFood();
            }
            else if (_foodTargets != null)
            {
                for (int i = 0; i < _foodTargets.Length; i++)
                {
                    if (_foodTargets[i] != null)
                    {
                        _foodTargets[i].localScale = Vector3.one;
                    }
                }
            }

            SpawnWanderers();
        }

        public void RandomizeAndDropFood()
        {
            StopFoodTweens(restoreScale: false);

            if (_foodTargets == null || _foodTargets.Length == 0)
                return;

            _placedFoodPositions.Clear();
            Rect bounds = GetClampedBounds();
            float minSqrSpacing = _foodMinSpacing * _foodMinSpacing;
            int visibleIndex = 0;

            for (int i = 0; i < _foodTargets.Length; i++)
            {
                RectTransform food = _foodTargets[i];
                if (food == null || !food.gameObject.activeInHierarchy)
                    continue;

                Vector2 targetPos = FindSpacedPoint(bounds, _placedFoodPositions, minSqrSpacing);
                _placedFoodPositions.Add(targetPos);

                float delay = visibleIndex * _foodDropStagger;
                visibleIndex++;

                food.anchoredPosition = new Vector2(targetPos.x, targetPos.y + _foodDropHeight);
                food.localScale = Vector3.zero;

                if (_foodDropHeight > 0.01f)
                {
                    _foodTweens.Add(Tween.UIAnchoredPositionY(
                        food,
                        endValue: targetPos.y,
                        duration: _foodDropDuration,
                        ease: Ease.OutBounce,
                        startDelay: delay));
                }
                else
                {
                    food.anchoredPosition = targetPos;
                }

                _foodTweens.Add(Tween.Scale(
                    food,
                    endValue: Vector3.one,
                    duration: _foodDropDuration * 0.85f,
                    ease: Ease.OutBack,
                    startDelay: delay));
            }
        }

        private void SpawnWanderers()
        {
            if (_wanderers == null || _wanderers.Length == 0)
                return;

            float duration = Mathf.Max(0.05f, _chickSpawnDuration);
            float growDuration = duration * 0.7f;
            float settleDuration = duration - growDuration;
            float peak = Mathf.Max(1f, _chickSpawnPeakScale);

            _chickSpawnSequence = Sequence.Create(useUnscaledTime: true);
            int spawnIndex = 0;

            for (int i = 0; i < _wanderers.Length; i++)
            {
                MainMenuWanderer wanderer = _wanderers[i];
                if (wanderer == null || !wanderer.gameObject.activeInHierarchy)
                    continue;

                wanderer.PrepareForSpawn();
                RectTransform target = wanderer.RootRectTransform;
                if (target == null)
                    continue;

                float delay = _chickSpawnStartDelay + (spawnIndex * _chickSpawnInterval);
                int currentIdx = spawnIndex++;
                float spawnPitch = Mathf.Min(1.36f, 1f + currentIdx * 0.045f);

                _ = _chickSpawnSequence.InsertCallback(delay, () => PlayAudio(AudioCueId.PersonSpawn, spawnPitch));
                _ = _chickSpawnSequence.Insert(delay, Tween.Scale(
                    target,
                    Vector3.zero,
                    Vector3.one * peak,
                    growDuration,
                    Ease.OutCubic));
                _ = _chickSpawnSequence.Insert(delay + growDuration, Tween.Scale(
                    target,
                    Vector3.one * peak,
                    Vector3.one,
                    settleDuration,
                    Ease.InOutSine));
            }

            if (spawnIndex > 0)
            {
                _ = _chickSpawnSequence.OnComplete(this, self => self.FinishWandererSpawns());
            }
            else
            {
                _chickSpawnSequence.Stop();
            }
        }

        private void FinishWandererSpawns()
        {
            if (_wanderers == null)
                return;

            for (int i = 0; i < _wanderers.Length; i++)
            {
                if (_wanderers[i] != null && _wanderers[i].gameObject.activeInHierarchy)
                {
                    _wanderers[i].CompleteSpawn();
                }
            }
        }

        public Vector2 GetRandomPointInArena()
        {
            Rect rect = GetClampedBounds();
            return new Vector2(
                Random.Range(rect.xMin, rect.xMax),
                Random.Range(rect.yMin, rect.yMax));
        }

        public RectTransform GetRandomFoodTarget(RectTransform exclude = null)
        {
            if (_foodTargets == null || _foodTargets.Length == 0)
                return null;

            int validCount = 0;
            for (int i = 0; i < _foodTargets.Length; i++)
            {
                RectTransform candidate = _foodTargets[i];
                if (candidate != null && candidate.gameObject.activeInHierarchy && candidate != exclude)
                {
                    validCount++;
                }
            }

            if (validCount == 0)
            {
                return exclude != null && exclude.gameObject.activeInHierarchy ? exclude : null;
            }

            int pick = Random.Range(0, validCount);
            int seen = 0;
            for (int i = 0; i < _foodTargets.Length; i++)
            {
                RectTransform candidate = _foodTargets[i];
                if (candidate == null || !candidate.gameObject.activeInHierarchy || candidate == exclude)
                    continue;

                if (seen == pick)
                    return candidate;

                seen++;
            }

            return null;
        }

        public Vector2 ClampToArena(Vector2 localPos)
        {
            Rect rect = GetClampedBounds();
            return new Vector2(
                Mathf.Clamp(localPos.x, rect.xMin, rect.xMax),
                Mathf.Clamp(localPos.y, rect.yMin, rect.yMax));
        }

        public void NotifyDraggedOrDropped(MainMenuWanderer source, bool isDrop)
        {
            if (source == null || _wanderers == null)
                return;

            Vector2 sourcePos = source.AnchoredPosition;
            float sqrThreshold = _bumpDistance * _bumpDistance;
            float now = Time.unscaledTime;

            for (int i = 0; i < _wanderers.Length; i++)
            {
                MainMenuWanderer other = _wanderers[i];
                if (other == null || other == source || !other.isActiveAndEnabled)
                    continue;

                Vector2 delta = other.AnchoredPosition - sourcePos;
                if (delta.sqrMagnitude > sqrThreshold)
                    continue;

                if (!isDrop && _lastBumpedTime.TryGetValue(other, out float lastTime) && now - lastTime < _bumpCooldown)
                    continue;

                _lastBumpedTime[other] = now;

                Vector2 dir = delta.sqrMagnitude > 0.01f ? delta.normalized : Random.insideUnitCircle.normalized;
                Vector2 knockbackPos = ClampToArena(other.AnchoredPosition + dir * _bumpKnockback);
                other.OnBumped(knockbackPos);
            }
        }

        public void PlayAudio(AudioCueId cue)
        {
            if (_audioPlayer == null)
            {
                _audioPlayer = FindFirstObjectByType<AudioPlayer>();
            }

            _audioPlayer?.Play(cue);
        }

        public void PlayAudio(AudioCueId cue, float pitchMultiplier)
        {
            if (_audioPlayer == null)
            {
                _audioPlayer = FindFirstObjectByType<AudioPlayer>();
            }

            _audioPlayer?.Play(cue, pitchMultiplier);
        }

        private static Vector2 FindSpacedPoint(Rect bounds, List<Vector2> existing, float minSqrSpacing)
        {
            Vector2 bestCandidate = new Vector2(
                Random.Range(bounds.xMin, bounds.xMax),
                Random.Range(bounds.yMin, bounds.yMax));
            float bestMinSqrDist = -1f;

            const int maxAttempts = 30;
            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                Vector2 candidate = new Vector2(
                    Random.Range(bounds.xMin, bounds.xMax),
                    Random.Range(bounds.yMin, bounds.yMax));

                float nearestSqrDist = float.MaxValue;
                for (int j = 0; j < existing.Count; j++)
                {
                    float sqrDist = (candidate - existing[j]).sqrMagnitude;
                    if (sqrDist < nearestSqrDist)
                    {
                        nearestSqrDist = sqrDist;
                    }
                }

                if (existing.Count == 0 || nearestSqrDist >= minSqrSpacing)
                {
                    return candidate;
                }

                if (nearestSqrDist > bestMinSqrDist)
                {
                    bestMinSqrDist = nearestSqrDist;
                    bestCandidate = candidate;
                }
            }

            return bestCandidate;
        }

        private void StopSpawnAnimations(bool restoreVisible)
        {
            _chickSpawnSequence.Stop();
            StopFoodTweens(restoreScale: restoreVisible);

            if (restoreVisible && _wanderers != null)
            {
                for (int i = 0; i < _wanderers.Length; i++)
                {
                    if (_wanderers[i] != null && _wanderers[i].RootRectTransform != null)
                    {
                        _wanderers[i].RootRectTransform.localScale = Vector3.one;
                    }
                }
            }
        }

        private void StopFoodTweens(bool restoreScale)
        {
            for (int i = 0; i < _foodTweens.Count; i++)
            {
                _foodTweens[i].Stop();
            }

            _foodTweens.Clear();

            if (restoreScale && _foodTargets != null)
            {
                for (int i = 0; i < _foodTargets.Length; i++)
                {
                    if (_foodTargets[i] != null)
                    {
                        _foodTargets[i].localScale = Vector3.one;
                    }
                }
            }
        }

        private Rect GetClampedBounds()
        {
            RectTransform arena = ArenaRect;
            if (arena == null)
            {
                return new Rect(-160f, -180f, 320f, 360f);
            }

            Rect rect = arena.rect;
            float padX = Mathf.Min(_edgePadding, rect.width * 0.45f);
            float padY = Mathf.Min(_edgePadding, rect.height * 0.45f);
            return new Rect(
                rect.xMin + padX,
                rect.yMin + padY,
                Mathf.Max(1f, rect.width - padX * 2f),
                Mathf.Max(1f, rect.height - padY * 2f));
        }
    }
}
