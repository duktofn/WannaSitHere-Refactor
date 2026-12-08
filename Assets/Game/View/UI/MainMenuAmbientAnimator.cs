using System.Collections.Generic;
using PrimeTween;
using UnityEngine;
using UnityEngine.UI;

namespace Game.View.UI
{
    /// <summary>
    /// Drives lightweight ambient idle motion and entrance pop-in on the MainMenu screen
    /// using PrimeTween. Caches resting poses so repeated show/hide transitions never drift.
    /// </summary>
    public class MainMenuAmbientAnimator : MonoBehaviour
    {
        [Header("Targets")]
        [SerializeField] private RectTransform _titleTransform;
        [SerializeField] private RectTransform _dioramaRoot;
        [SerializeField] private RectTransform[] _characterTransforms;
        [SerializeField] private RectTransform _playButtonTransform;
        [SerializeField] private Button _playButton;

        [Header("Entrance")]
        [SerializeField] private bool _playEntranceOnEnable = true;
        [SerializeField, Min(0f)] private float _entranceDuration = 0.4f;
        [SerializeField, Min(0f)] private float _entranceStagger = 0.06f;
        [SerializeField] private Ease _entranceEase = Ease.OutBack;

        [Header("Title Float")]
        [SerializeField] private float _titleFloatDistance = 8f;
        [SerializeField, Min(0.1f)] private float _titleFloatDuration = 2.2f;

        [Header("Character Idle")]
        [SerializeField] private float _characterBobDistance = 7f;
        [SerializeField, Min(0.1f)] private float _characterBobDuration = 1.55f;
        [SerializeField] private float _characterSwayAngle = 3.5f;
        [SerializeField, Min(0.1f)] private float _characterSwayDuration = 2.1f;

        [Header("Play Button Idle Pulse")]
        [SerializeField] private bool _pulsePlayButton = true;
        [SerializeField] private float _playPulseScale = 1.045f;
        [SerializeField, Min(0.1f)] private float _playPulseDuration = 0.95f;

        private readonly List<Tween> _activeTweens = new();
        private readonly Dictionary<RectTransform, PoseSnapshot> _restPoses = new();
        private Tween _playPulseTween;
        private bool _posesCached;

        private readonly struct PoseSnapshot
        {
            public readonly Vector2 AnchoredPosition;
            public readonly Vector3 LocalScale;
            public readonly Vector3 LocalEulerAngles;

            public PoseSnapshot(RectTransform rect)
            {
                AnchoredPosition = rect.anchoredPosition;
                LocalScale = rect.localScale;
                LocalEulerAngles = rect.localEulerAngles;
            }
        }

        private void Awake()
        {
            if (_playButton == null && _playButtonTransform != null)
            {
                _playButton = _playButtonTransform.GetComponent<Button>();
            }

            CacheRestPoses();
        }

        private void OnEnable()
        {
            CacheRestPoses();
            RestoreRestPoses();

            if (_playButton != null)
            {
                _playButton.onClick.AddListener(HandlePlayButtonClicked);
            }

            StartAnimations();
        }

        private void OnDisable()
        {
            if (_playButton != null)
            {
                _playButton.onClick.RemoveListener(HandlePlayButtonClicked);
            }

            StopAllAnimations();
            RestoreRestPoses();
        }

        private void CacheRestPoses()
        {
            if (_posesCached)
                return;

            CachePose(_titleTransform);
            CachePose(_dioramaRoot);
            CachePose(_playButtonTransform);

            if (_characterTransforms != null)
            {
                for (int i = 0; i < _characterTransforms.Length; i++)
                {
                    CachePose(_characterTransforms[i]);
                }
            }

            _posesCached = true;
        }

        private void CachePose(RectTransform rect)
        {
            if (rect == null || _restPoses.ContainsKey(rect))
                return;

            _restPoses.Add(rect, new PoseSnapshot(rect));
        }

        private void RestoreRestPoses()
        {
            foreach (KeyValuePair<RectTransform, PoseSnapshot> pair in _restPoses)
            {
                RectTransform rect = pair.Key;
                if (rect == null)
                    continue;

                PoseSnapshot pose = pair.Value;
                rect.anchoredPosition = pose.AnchoredPosition;
                rect.localScale = pose.LocalScale;
                rect.localEulerAngles = pose.LocalEulerAngles;
            }
        }

        private void StartAnimations()
        {
            StopAllAnimations();

            float idleDelay = 0f;
            if (_playEntranceOnEnable && _entranceDuration > 0f)
            {
                PlayEntrancePop(_titleTransform, 0f);
                PlayEntrancePop(_dioramaRoot, _entranceStagger);
                PlayEntrancePop(_playButtonTransform, _entranceStagger * 2f);
                idleDelay = _entranceDuration + (_entranceStagger * 2f);
            }

            StartTitleFloat(idleDelay);
            StartCharacterIdle(idleDelay);
            StartPlayButtonPulse(idleDelay);
        }

        private void PlayEntrancePop(RectTransform rect, float delay)
        {
            if (rect == null || !_restPoses.TryGetValue(rect, out PoseSnapshot pose))
                return;

            rect.localScale = pose.LocalScale * 0.82f;
            Tween tween = Tween.Scale(
                rect,
                endValue: pose.LocalScale,
                duration: _entranceDuration,
                ease: _entranceEase,
                startDelay: delay);
            _activeTweens.Add(tween);
        }

        private void StartTitleFloat(float startDelay)
        {
            if (_titleTransform == null || Mathf.Approximately(_titleFloatDistance, 0f))
                return;

            if (!_restPoses.TryGetValue(_titleTransform, out PoseSnapshot pose))
                return;

            Tween tween = Tween.UIAnchoredPositionY(
                _titleTransform,
                endValue: pose.AnchoredPosition.y + _titleFloatDistance,
                duration: _titleFloatDuration,
                ease: Ease.InOutSine,
                cycles: -1,
                cycleMode: CycleMode.Yoyo,
                startDelay: startDelay);
            _activeTweens.Add(tween);
        }

        private void StartCharacterIdle(float startDelay)
        {
            if (_characterTransforms == null || _characterTransforms.Length == 0)
                return;

            for (int i = 0; i < _characterTransforms.Length; i++)
            {
                RectTransform character = _characterTransforms[i];
                if (character == null || !_restPoses.TryGetValue(character, out PoseSnapshot pose))
                    continue;

                float phaseDelay = startDelay + (i * 0.24f);
                float durationVariance = 1f + (i % 3) * 0.12f;

                if (!Mathf.Approximately(_characterBobDistance, 0f))
                {
                    Tween bobTween = Tween.UIAnchoredPositionY(
                        character,
                        endValue: pose.AnchoredPosition.y + _characterBobDistance,
                        duration: _characterBobDuration * durationVariance,
                        ease: Ease.InOutSine,
                        cycles: -1,
                        cycleMode: CycleMode.Yoyo,
                        startDelay: phaseDelay);
                    _activeTweens.Add(bobTween);
                }

                if (!Mathf.Approximately(_characterSwayAngle, 0f))
                {
                    float direction = (i % 2 == 0) ? 1f : -1f;
                    Vector3 fromEuler = new Vector3(
                        pose.LocalEulerAngles.x,
                        pose.LocalEulerAngles.y,
                        pose.LocalEulerAngles.z - (_characterSwayAngle * direction));
                    Vector3 toEuler = new Vector3(
                        pose.LocalEulerAngles.x,
                        pose.LocalEulerAngles.y,
                        pose.LocalEulerAngles.z + (_characterSwayAngle * direction));

                    character.localEulerAngles = fromEuler;
                    Tween swayTween = Tween.LocalEulerAngles(
                        character,
                        startValue: fromEuler,
                        endValue: toEuler,
                        duration: _characterSwayDuration * durationVariance,
                        ease: Ease.InOutSine,
                        cycles: -1,
                        cycleMode: CycleMode.Yoyo,
                        startDelay: phaseDelay);
                    _activeTweens.Add(swayTween);
                }
            }
        }

        private void StartPlayButtonPulse(float startDelay)
        {
            if (!_pulsePlayButton || _playButtonTransform == null)
                return;

            if (!_restPoses.TryGetValue(_playButtonTransform, out PoseSnapshot pose))
                return;

            _playPulseTween.Stop();
            _playPulseTween = Tween.Scale(
                _playButtonTransform,
                endValue: pose.LocalScale * _playPulseScale,
                duration: _playPulseDuration,
                ease: Ease.InOutSine,
                cycles: -1,
                cycleMode: CycleMode.Yoyo,
                startDelay: startDelay);
        }

        private void HandlePlayButtonClicked()
        {
            // Yield immediately to ButtonPunchShake so scale animations never fight.
            _playPulseTween.Stop();
            if (_playButtonTransform != null && _restPoses.TryGetValue(_playButtonTransform, out PoseSnapshot pose))
            {
                _playButtonTransform.localScale = pose.LocalScale;
            }
        }

        private void StopAllAnimations()
        {
            _playPulseTween.Stop();

            for (int i = 0; i < _activeTweens.Count; i++)
            {
                _activeTweens[i].Stop();
            }

            _activeTweens.Clear();
        }
    }
}
