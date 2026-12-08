using Game.Events;
using PrimeTween;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Game.View.UI
{
    /// <summary>
    /// Interactive wandering chick on the MainMenu playground.
    /// Wanders freely (normal), seeks nearby food and celebrates (happy), and gets annoyed
    /// when tapped, dragged, or bumped by another chick (angry), matching PersonDragManager /
    /// PersonMover / PersonView drag-and-drop feel.
    /// </summary>
    public class MainMenuWanderer : MonoBehaviour,
        IPointerDownHandler,
        IBeginDragHandler,
        IDragHandler,
        IEndDragHandler,
        IPointerClickHandler
    {
        private enum WanderState
        {
            Idle,
            Wandering,
            SeekingFood,
            HappyAtFood,
            Dragging,
            Placing,
            Angry
        }

        [Header("References")]
        [SerializeField] private MainMenuPlayground _playground;
        [SerializeField] private RectTransform _visualRoot;
        [SerializeField] private Image _bodyImage;
        [SerializeField] private Image _faceImage;

        [Header("Face Sprites")]
        [SerializeField] private Sprite _normalFace;
        [SerializeField] private Sprite _happyFace;
        [SerializeField] private Sprite _angryFace;

        [Header("Wandering")]
        [SerializeField, Min(10f)] private float _moveSpeed = 82f;
        [SerializeField, Range(0f, 1f)] private float _foodSeekChance = 0.55f;
        [SerializeField, Min(10f)] private float _foodArrivalDistance = 34f;
        [SerializeField, Min(0.1f)] private float _idleMinDuration = 0.6f;
        [SerializeField, Min(0.2f)] private float _idleMaxDuration = 1.6f;
        [SerializeField, Min(0f)] private float _waddleHopHeight = 7f;
        [SerializeField, Min(1f)] private float _waddleFrequency = 11f;

        [Header("Drag & Drop Feel (In-Game Match)")]
        [SerializeField, Range(1f, 1.5f)] private float _pickupScale = 1.25f;
        [SerializeField, Min(0.01f)] private float _scaleDuration = 0.25f;
        [SerializeField] private Ease _scaleEase = Ease.InSine;
        [SerializeField, Min(0.01f)] private float _dragFollowDuration = 0.15f;
        [SerializeField] private Ease _dragFollowEase = Ease.OutSine;
        [SerializeField, Min(0.01f)] private float _dropSettleDuration = 0.14f;
        [SerializeField, Range(0f, 30f)] private float _dragTiltAngle = 14f;
        [SerializeField, Min(0f)] private float _dragTiltPerSpeed = 0.025f;
        [SerializeField, Range(0f, 15f)] private float _dragSwayAngle = 3f;
        [SerializeField, Min(0f)] private float _dragSwayFrequency = 2.5f;
        [SerializeField, Min(0.01f)] private float _dragSmoothTime = 0.08f;

        [Header("Landing & Angry Feedback (In-Game Match)")]
        [SerializeField, Min(0f)] private float _landingFeedbackDuration = 0.1f;
        [SerializeField, Range(0f, 0.9f)] private float _landingStretch = 0.18f;
        [SerializeField, Range(0f, 0.9f)] private float _landingSquash = 0.16f;
        [SerializeField, Min(0f)] private float _angryShakeDuration = 0.36f;
        [SerializeField, Min(0f)] private float _angryShakeDistance = 7f;
        [SerializeField, Range(0f, 30f)] private float _angryShakeAngle = 10f;
        [SerializeField, Min(1)] private int _angryShakeCycles = 3;

        [Header("Reactions")]
        [SerializeField, Min(0.3f)] private float _happyDuration = 2.8f;
        [SerializeField, Min(0.3f)] private float _angryDuration = 2.2f;

        private RectTransform _rectTransform;
        private WanderState _state = WanderState.Idle;
        private Vector2 _targetPosition;
        private RectTransform _targetFood;
        private RectTransform _lastVisitedFood;
        private float _stateTimer;
        private float _waddlePhase;
        private float _facingSign = 1f;
        private bool _wasDragged;
        private bool _isSpawning;

        private Vector2 _dragGrabOffset;
        private Vector2 _dragTargetPosition;
        private Vector2 _previousDragPosition;
        private float _dragElapsed;
        private float _dragAngle;
        private float _dragAngularVelocity;
        private float _activeLandingDuration;
        private float _activeAngryShakeDuration;

        private Tween _scaleTween;
        private Tween _dragMoveTween;
        private Tween _dropSettleTween;
        private Tween _dropRotateTween;
        private Tween _reactionTween;
        private Tween _knockbackTween;

        public Vector2 AnchoredPosition => _rectTransform != null ? _rectTransform.anchoredPosition : Vector2.zero;
        public RectTransform RootRectTransform => _rectTransform != null ? _rectTransform : transform as RectTransform;

        private void Awake()
        {
            _rectTransform = transform as RectTransform;
            if (_playground == null)
            {
                _playground = GetComponentInParent<MainMenuPlayground>();
            }

            if (_bodyImage == null && _visualRoot != null)
            {
                Image[] images = _visualRoot.GetComponentsInChildren<Image>(true);
                for (int i = 0; i < images.Length; i++)
                {
                    if (images[i] != _faceImage)
                    {
                        _bodyImage = images[i];
                        break;
                    }
                }
            }
        }

        private void OnEnable()
        {
            _wasDragged = false;
            ResetVisualPose();
            ResetRootRotation();
            SetFace(_normalFace);

            if (!_isSpawning)
            {
                EnterIdle(Random.Range(0.25f, 1.1f));
            }
        }

        private void OnDisable()
        {
            StopAllMotionTweens();
            ResetVisualPose();
            ResetRootRotation();
            SetFace(_normalFace);
            _state = WanderState.Idle;
            _wasDragged = false;
            _isSpawning = false;
            if (_rectTransform != null)
            {
                _rectTransform.localScale = Vector3.one;
            }
        }

        public void PrepareForSpawn()
        {
            _isSpawning = true;
            _wasDragged = false;
            _state = WanderState.Idle;
            StopAllMotionTweens();
            ResetVisualPose();
            ResetRootRotation();
            SetFace(_normalFace);

            if (_rectTransform != null)
            {
                _rectTransform.localScale = Vector3.zero;
            }
        }

        public void CompleteSpawn()
        {
            _isSpawning = false;
            if (_rectTransform != null)
            {
                _rectTransform.localScale = Vector3.one;
            }

            ResetVisualPose();
            ResetRootRotation();
            SetFace(_normalFace);
            EnterIdle(Random.Range(0.25f, 0.95f));
        }

        private void Update()
        {
            if (_isSpawning || _rectTransform == null || _playground == null)
                return;

            float dt = Time.deltaTime;
            switch (_state)
            {
                case WanderState.Idle:
                    _stateTimer -= dt;
                    if (_stateTimer <= 0f)
                    {
                        ChooseNextDestination();
                    }
                    break;

                case WanderState.Wandering:
                    StepMovement(dt, seekingFood: false);
                    break;

                case WanderState.SeekingFood:
                    if (_targetFood == null || !_targetFood.gameObject.activeInHierarchy)
                    {
                        EnterIdle(Random.Range(_idleMinDuration, _idleMaxDuration));
                        break;
                    }

                    _targetPosition = _playground.ClampToArena(_targetFood.anchoredPosition);
                    StepMovement(dt, seekingFood: true);
                    break;

                case WanderState.HappyAtFood:
                case WanderState.Angry:
                    _stateTimer -= dt;
                    if (_stateTimer <= 0f)
                    {
                        StopReactionTweens();
                        ResetVisualPose();
                        SetFace(_normalFace);
                        EnterIdle(Random.Range(0.35f, 0.9f));
                    }
                    break;

                case WanderState.Dragging:
                case WanderState.Placing:
                    break;
            }
        }

        private void LateUpdate()
        {
            if (_state != WanderState.Dragging || _rectTransform == null || Time.deltaTime <= 0f)
                return;

            Vector2 currentPos = _rectTransform.anchoredPosition;
            Vector2 velocity = (currentPos - _previousDragPosition) / Time.deltaTime;
            _previousDragPosition = currentPos;
            _dragElapsed += Time.deltaTime;

            float tilt = Mathf.Clamp(-velocity.x * _dragTiltPerSpeed, -_dragTiltAngle, _dragTiltAngle);
            float sway = Mathf.Sin(_dragElapsed * 2f * Mathf.PI * _dragSwayFrequency)
                * _dragSwayAngle * Mathf.Clamp01(velocity.magnitude / 120f);
            _dragAngle = Mathf.SmoothDampAngle(_dragAngle, tilt + sway, ref _dragAngularVelocity, _dragSmoothTime);

            // Apply drag tilt/sway on unflipped root so facing left never mirrors rotation.
            _rectTransform.localEulerAngles = new Vector3(0f, 0f, _dragAngle);

            _playground?.NotifyDraggedOrDropped(this, isDrop: false);
        }

        public void OnPointerDown(PointerEventData eventData)
        {
            if (_isSpawning)
                return;

            _wasDragged = false;
        }

        public void OnBeginDrag(PointerEventData eventData)
        {
            if (_isSpawning || _rectTransform == null || _playground == null)
                return;

            _wasDragged = true;
            _state = WanderState.Dragging;
            StopAllMotionTweens();
            ResetVisualPose();
            ResetRootRotation();
            transform.SetAsLastSibling();

            _previousDragPosition = _rectTransform.anchoredPosition;
            _dragTargetPosition = _rectTransform.anchoredPosition;
            _dragGrabOffset = Vector2.zero;

            RectTransform arena = _playground.ArenaRect;
            if (arena != null && RectTransformUtility.ScreenPointToLocalPointInRectangle(
                    arena,
                    eventData.position,
                    eventData.pressEventCamera,
                    out Vector2 pointerLocal))
            {
                _dragGrabOffset = _rectTransform.anchoredPosition - pointerLocal;
            }

            _dragElapsed = 0f;
            _dragAngle = 0f;
            _dragAngularVelocity = 0f;

            Vector3 targetScale = Vector3.one * _pickupScale;
            if ((_rectTransform.localScale - targetScale).sqrMagnitude > 0.0001f)
            {
                _scaleTween = Tween.Scale(_rectTransform, targetScale, _scaleDuration, _scaleEase);
            }

            _playground.PlayAudio(AudioCueId.PersonPickup);
        }

        public void OnDrag(PointerEventData eventData)
        {
            if (_isSpawning || _state != WanderState.Dragging || _playground == null || _rectTransform == null)
                return;

            RectTransform arena = _playground.ArenaRect;
            if (arena == null)
                return;

            if (RectTransformUtility.ScreenPointToLocalPointInRectangle(
                    arena,
                    eventData.position,
                    eventData.pressEventCamera,
                    out Vector2 localPoint))
            {
                _dragTargetPosition = _playground.ClampToArena(localPoint + _dragGrabOffset);
                _dragMoveTween.Stop();
                if ((_rectTransform.anchoredPosition - _dragTargetPosition).sqrMagnitude > 0.01f)
                {
                    _dragMoveTween = Tween.UIAnchoredPosition(
                        _rectTransform,
                        _dragTargetPosition,
                        _dragFollowDuration,
                        _dragFollowEase);
                }
            }
        }

        public void OnEndDrag(PointerEventData eventData)
        {
            if (_state != WanderState.Dragging || _rectTransform == null)
                return;

            _state = WanderState.Placing;
            _dragMoveTween.Stop();
            _dropSettleTween.Stop();
            _dropRotateTween.Stop();

            _scaleTween.Stop();
            if ((_rectTransform.localScale - Vector3.one).sqrMagnitude > 0.0001f)
            {
                _scaleTween = Tween.Scale(_rectTransform, Vector3.one, _scaleDuration, _scaleEase);
            }

            if (Mathf.Abs(_dragAngle) > 0.05f)
            {
                _dropRotateTween = Tween.LocalRotation(
                    _rectTransform,
                    Quaternion.identity,
                    _dropSettleDuration,
                    _dragFollowEase);
            }
            else
            {
                ResetRootRotation();
            }

            Vector2 settleTarget = _playground != null
                ? _playground.ClampToArena(_dragTargetPosition)
                : _rectTransform.anchoredPosition;

            if ((_rectTransform.anchoredPosition - settleTarget).sqrMagnitude > 0.01f)
            {
                _dropSettleTween = Tween.UIAnchoredPosition(
                        _rectTransform,
                        settleTarget,
                        _dropSettleDuration,
                        _dragFollowEase)
                    .OnComplete(this, self => self.OnDropSettled());
            }
            else
            {
                _dropSettleTween = Tween.Delay(this, _dropSettleDuration * 0.5f, self => self.OnDropSettled());
            }
        }

        private void OnDropSettled()
        {
            if (!isActiveAndEnabled || _state != WanderState.Placing)
                return;

            ResetRootRotation();
            _playground?.PlayAudio(AudioCueId.PersonDrop);
            _playground?.NotifyDraggedOrDropped(this, isDrop: true);
            TriggerAngry(playAudio: true, withLanding: true);
        }

        public void OnPointerClick(PointerEventData eventData)
        {
            if (_isSpawning)
                return;

            if (_wasDragged)
            {
                _wasDragged = false;
                return;
            }

            TriggerAngry(playAudio: true, withLanding: false);
        }

        public void OnBumped(Vector2 knockbackTarget)
        {
            if (_isSpawning || _state == WanderState.Dragging || _state == WanderState.Placing || _rectTransform == null)
                return;

            TriggerAngry(playAudio: true, withLanding: false);

            if ((_rectTransform.anchoredPosition - knockbackTarget).sqrMagnitude > 0.01f)
            {
                _knockbackTween = Tween.UIAnchoredPosition(
                    _rectTransform,
                    knockbackTarget,
                    duration: 0.2f,
                    ease: Ease.OutCubic);
            }
        }

        private void EnterIdle(float duration)
        {
            _state = WanderState.Idle;
            _stateTimer = duration;
            _targetFood = null;
            ResetVisualPose();
            ResetRootRotation();
            SetFace(_normalFace);
        }

        private void ChooseNextDestination()
        {
            if (_playground == null)
                return;

            bool shouldSeekFood = Random.value < _foodSeekChance;
            if (shouldSeekFood)
            {
                RectTransform food = _playground.GetRandomFoodTarget(_lastVisitedFood);
                if (food != null)
                {
                    _targetFood = food;
                    _targetPosition = _playground.ClampToArena(food.anchoredPosition);
                    _state = WanderState.SeekingFood;
                    SetFace(_normalFace);
                    return;
                }
            }

            _targetFood = null;
            _targetPosition = _playground.GetRandomPointInArena();
            _state = WanderState.Wandering;
            SetFace(_normalFace);
        }

        private void StepMovement(float dt, bool seekingFood)
        {
            Vector2 current = _rectTransform.anchoredPosition;
            Vector2 toTarget = _targetPosition - current;
            float arrivalDist = seekingFood ? _foodArrivalDistance : 10f;

            if (toTarget.sqrMagnitude <= arrivalDist * arrivalDist)
            {
                if (seekingFood)
                {
                    EnterHappyAtFood();
                }
                else
                {
                    EnterIdle(Random.Range(_idleMinDuration, _idleMaxDuration));
                }
                return;
            }

            Vector2 dir = toTarget.normalized;
            float step = _moveSpeed * dt;
            Vector2 nextPos = current + dir * Mathf.Min(step, toTarget.magnitude);
            _rectTransform.anchoredPosition = _playground.ClampToArena(nextPos);

            if (Mathf.Abs(dir.x) > 0.05f)
            {
                _facingSign = dir.x >= 0f ? 1f : -1f;
            }

            _waddlePhase += dt * _waddleFrequency;
            if (_visualRoot != null)
            {
                float hopY = Mathf.Abs(Mathf.Sin(_waddlePhase)) * _waddleHopHeight;
                float tiltZ = Mathf.Sin(_waddlePhase) * 4.5f;
                _visualRoot.anchoredPosition = new Vector2(0f, hopY);
                _visualRoot.localScale = new Vector3(_facingSign, 1f, 1f);
                _visualRoot.localEulerAngles = new Vector3(0f, 0f, tiltZ);
            }
        }

        private void EnterHappyAtFood()
        {
            _lastVisitedFood = _targetFood;
            _state = WanderState.HappyAtFood;
            _stateTimer = _happyDuration;
            StopReactionTweens();
            ResetVisualPose();
            SetFace(_happyFace);

            if (_visualRoot != null)
            {
                _reactionTween = Tween.UIAnchoredPositionY(
                    _visualRoot,
                    endValue: 13f,
                    duration: 0.24f,
                    ease: Ease.OutQuad,
                    cycles: -1,
                    cycleMode: CycleMode.Yoyo);
            }
        }

        private void TriggerAngry(bool playAudio, bool withLanding)
        {
            _state = WanderState.Angry;
            _stateTimer = _angryDuration;
            _targetFood = null;

            StopReactionTweens();
            ResetVisualPose();
            SetFace(_angryFace);

            if (playAudio)
            {
                _playground?.PlayAudio(AudioCueId.PersonAngry);
            }

            _activeLandingDuration = withLanding ? Mathf.Max(0f, _landingFeedbackDuration) : 0f;
            _activeAngryShakeDuration = Mathf.Max(0f, _angryShakeDuration);
            float totalDuration = _activeLandingDuration + _activeAngryShakeDuration;

            if (_visualRoot != null && totalDuration > 0f)
            {
                _reactionTween = Tween.Custom(
                    target: this,
                    startValue: 0f,
                    endValue: totalDuration,
                    duration: totalDuration,
                    onValueChange: (self, elapsed) => self.UpdateAngryFeedback(elapsed),
                    ease: Ease.Linear);
            }
        }

        private void UpdateAngryFeedback(float elapsed)
        {
            if (_visualRoot == null)
                return;

            Vector2 offset = Vector2.zero;
            Vector3 scale = new Vector3(_facingSign, 1f, 1f);
            float angle = 0f;

            if (elapsed < _activeLandingDuration && _activeLandingDuration > 0f)
            {
                float squash = Mathf.Sin(Mathf.PI * elapsed / _activeLandingDuration);
                scale = new Vector3(
                    _facingSign * (1f + _landingStretch * squash),
                    1f - _landingSquash * squash,
                    1f);
            }
            else if (_activeAngryShakeDuration > 0f)
            {
                float progress = Mathf.Clamp01((elapsed - _activeLandingDuration) / _activeAngryShakeDuration);
                float shake = Mathf.Sin(2f * Mathf.PI * _angryShakeCycles * progress) * (1f - progress);
                offset.x = _angryShakeDistance * shake;
                angle = _angryShakeAngle * shake;
            }

            _visualRoot.anchoredPosition = offset;
            _visualRoot.localScale = scale;
            _visualRoot.localEulerAngles = new Vector3(0f, 0f, angle);
        }

        private void SetFace(Sprite faceSprite)
        {
            if (_faceImage != null && faceSprite != null)
            {
                _faceImage.sprite = faceSprite;
                SyncFaceRectToBody();
            }
        }

        private void SyncFaceRectToBody()
        {
            if (_faceImage == null || _faceImage.sprite == null || _bodyImage == null || _bodyImage.sprite == null)
                return;

            Rect bodyRect = _bodyImage.sprite.rect;
            Rect faceRect = _faceImage.sprite.rect;
            if (bodyRect.width <= 0f || bodyRect.height <= 0f || faceRect.width <= 0f || faceRect.height <= 0f)
                return;

            Vector2 bodyUiSize = _bodyImage.rectTransform.rect.size;
            if (bodyUiSize.x <= 0f || bodyUiSize.y <= 0f)
            {
                bodyUiSize = _bodyImage.rectTransform.sizeDelta;
            }

            if (bodyUiSize.x <= 0f || bodyUiSize.y <= 0f)
                return;

            float pxToUi = Mathf.Min(bodyUiSize.x / bodyRect.width, bodyUiSize.y / bodyRect.height);
            RectTransform faceRt = _faceImage.rectTransform;
            faceRt.sizeDelta = new Vector2(faceRect.width * pxToUi, faceRect.height * pxToUi);
            faceRt.anchoredPosition = (faceRect.center - bodyRect.center) * pxToUi;
        }

        private void ResetVisualPose()
        {
            if (_visualRoot == null)
                return;

            _visualRoot.anchoredPosition = Vector2.zero;
            _visualRoot.localScale = new Vector3(_facingSign, 1f, 1f);
            _visualRoot.localEulerAngles = Vector3.zero;
        }

        private void ResetRootRotation()
        {
            if (_rectTransform != null)
            {
                _rectTransform.localRotation = Quaternion.identity;
            }
        }

        private void StopReactionTweens()
        {
            _reactionTween.Stop();
            _knockbackTween.Stop();
        }

        private void StopAllMotionTweens()
        {
            _scaleTween.Stop();
            _dragMoveTween.Stop();
            _dropSettleTween.Stop();
            _dropRotateTween.Stop();
            StopReactionTweens();
        }
    }
}
