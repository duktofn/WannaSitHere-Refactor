using System;
using UnityEngine;
using UnityEngine.Serialization;
using UnityEngine.UI;
using PrimeTween;
using Cysharp.Threading.Tasks;
using Game.Events;
using Game.View.Audio;

namespace Game.View.UI
{
    public enum TransitionStyle
    {
        IrisCircle = 0,
        DiamondWipe = 1,
        DiagonalSweep = 2,
        HorizontalCurtain = 3,
        VerticalBlinds = 4,
        StarWipe = 5,
        RadialClock = 6
    }

    public enum TransitionSelectionMode
    {
        RandomNoRepeat = 0,
        Cycle = 1,
        Fixed = 2
    }

    public class TransitionController : MonoBehaviour
    {
        [Header("UI References")]
        [SerializeField] private Canvas transitionCanvas;
        [SerializeField] private Image transitionImage;
        [SerializeField] private Camera targetCamera;

        [Header("Audio")]
        [SerializeField] private AudioPlayer audioPlayer;

        [Header("Transition Settings")]
        [Tooltip("Thời gian mở màn hình (giây)")]
        [FormerlySerializedAs("defaultDuration")]
        [SerializeField] private float openDuration = 0.8f;
        [Tooltip("Thời gian đóng màn hình (giây)")]
        [SerializeField] private float closeDuration = 0.5f;

        public float OpenDuration => openDuration;
        public float CloseDuration => closeDuration;
        [Tooltip("Bật nếu muốn dùng AnimationCurve để mở (mở hé -> dừng -> mở hẳn). Tắt nếu muốn dùng Open Ease thông thường.")]
        [SerializeField] private bool useOpenCurve = true;
        [Tooltip("Đường cong mở màn hình: 0 -> 0.35 (mở hé), 0.35 -> 0.55 (dừng lại), 0.55 -> 1.0 (mở bung hoàn toàn)")]
        [SerializeField] private AnimationCurve openCurve = new AnimationCurve(
            new Keyframe(0f, 0f, 0f, 2f),
            new Keyframe(0.35f, 0.35f, 0f, 0f),
            new Keyframe(0.55f, 0.35f, 0f, 0f),
            new Keyframe(1f, 1f, 2f, 0f)
        );
        [SerializeField] private Ease openEase = Ease.OutQuad;
        [SerializeField] private Ease closeEase = Ease.InQuad;
        [SerializeField] private float maxRadius = 1.25f;
        [Tooltip("Khoảng thời gian dừng lại (giữ màn hình đen) giữa tween đóng và tween mở.")]
        [SerializeField] private float delayBetweenTransitions = 0.2f;
        [SerializeField] private bool playOpenOnStart = false;

        public float DelayBetweenTransitions => delayBetweenTransitions;

        [Header("Transition Variety")]
        [Tooltip("Cách chọn hiệu ứng chuyển cảnh: RandomNoRepeat (ngẫu nhiên không lặp liền kề), Cycle (luân phiên), Fixed (cố định 1 kiểu).")]
        [SerializeField] private TransitionSelectionMode selectionMode = TransitionSelectionMode.RandomNoRepeat;
        [Tooltip("Kiểu chuyển cảnh cố định khi Selection Mode = Fixed.")]
        [SerializeField] private TransitionStyle fixedStyle = TransitionStyle.IrisCircle;
        [Tooltip("Danh sách kiểu chuyển cảnh cho RandomNoRepeat / Cycle. Để trống sẽ dùng toàn bộ các kiểu có sẵn.")]
        [SerializeField] private TransitionStyle[] stylePool = new[]
        {
            TransitionStyle.IrisCircle,
            TransitionStyle.DiamondWipe,
            TransitionStyle.DiagonalSweep,
            TransitionStyle.HorizontalCurtain,
            TransitionStyle.VerticalBlinds,
            TransitionStyle.StarWipe,
            TransitionStyle.RadialClock
        };
        [Tooltip("Số nan màn dọc cho kiểu VerticalBlinds.")]
        [Range(2, 16)]
        [SerializeField] private int verticalBlindCount = 6;

        public TransitionStyle CurrentStyle => _activeStyle;
        public bool IsTransitioning => _isTransitioning;
        public bool IsCovered => _isCovered;
        public bool WillPlayOpenOnStart => playOpenOnStart && !_hasStartedOpenOnStart;
        public event Action OnOpenCompleted;
        public TransitionSelectionMode SelectionMode
        {
            get => selectionMode;
            set => selectionMode = value;
        }
        public TransitionStyle FixedStyle
        {
            get => fixedStyle;
            set => fixedStyle = value;
        }

        [Header("Debug / Testing")]
        [Tooltip("Kéo đối tượng muốn làm tâm vào đây để test. Để trống sẽ tự động lấy chính giữa màn hình.")]
        [SerializeField] private Transform testTarget;

        private Material _materialInstance;
        private RectTransform _imageRectTransform;
        private RectTransform _canvasRectTransform;
        private Tween _currentTween;

        private TransitionStyle _activeStyle = TransitionStyle.IrisCircle;
        private TransitionStyle _lastPickedStyle;
        private bool _hasPickedStyle;
        private bool _hasActiveCloseStyle;
        private int _cycleIndex = -1;
        private bool _isTransitioning;
        private bool _isCovered;
        private bool _hasStartedOpenOnStart;

        private static readonly TransitionStyle[] AllStyles =
        {
            TransitionStyle.IrisCircle,
            TransitionStyle.DiamondWipe,
            TransitionStyle.DiagonalSweep,
            TransitionStyle.HorizontalCurtain,
            TransitionStyle.VerticalBlinds,
            TransitionStyle.StarWipe,
            TransitionStyle.RadialClock
        };

        private static readonly int RadiusProperty = Shader.PropertyToID("_Radius");
        private static readonly int CenterXProperty = Shader.PropertyToID("_CenterX");
        private static readonly int CenterYProperty = Shader.PropertyToID("_CenterY");
        private static readonly int TransitionTypeProperty = Shader.PropertyToID("_TransitionType");
        private static readonly int ProgressProperty = Shader.PropertyToID("_Progress");
        private static readonly int ScreenBoundsProperty = Shader.PropertyToID("_ScreenBounds");
        private static readonly int BlindCountProperty = Shader.PropertyToID("_BlindCount");

        private void Awake()
        {
            ResolveReferences();
            InitMaterial();

            if (!playOpenOnStart && transitionCanvas != null)
            {
                transitionCanvas.gameObject.SetActive(false);
            }

            _isCovered = playOpenOnStart;
        }

        private void Start()
        {
            if (playOpenOnStart)
            {
                _hasStartedOpenOnStart = true;
                OpenAsync().Forget();
            }
        }

        private void OnDestroy()
        {
            _currentTween.Stop();
            if (_materialInstance != null)
            {
                Destroy(_materialInstance);
            }
        }

#if UNITY_EDITOR
        private void OnValidate()
        {
            ResolveReferences();
        }
#endif

        /// <summary>
        /// Tự động tìm và liên kết các thành phần nếu chưa kéo thả vào Inspector
        /// </summary>
        public void ResolveReferences()
        {
            if (targetCamera == null)
            {
                targetCamera = Camera.main;
            }

            if (transitionCanvas == null)
            {
                transitionCanvas = GetComponentInChildren<Canvas>(true);
                if (transitionCanvas == null)
                {
                    var allCanvases = FindObjectsByType<Canvas>(FindObjectsInactive.Include, FindObjectsSortMode.None);
                    foreach (var c in allCanvases)
                    {
                        if (c.name.IndexOf("transition", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            transitionCanvas = c;
                            break;
                        }
                    }
                }
            }

            if (transitionCanvas != null)
            {
                _canvasRectTransform = transitionCanvas.GetComponent<RectTransform>();

                if (transitionImage == null)
                {
                    transitionImage = transitionCanvas.GetComponentInChildren<Image>(true);
                }
            }

            if (transitionImage != null)
            {
                _imageRectTransform = transitionImage.rectTransform;
            }
        }

        private void InitMaterial()
        {
            if (transitionImage != null && transitionImage.material != null)
            {
                // Tạo Material clone riêng để không can thiệp trực tiếp vào file asset gốc
                _materialInstance = new Material(transitionImage.material);
                transitionImage.material = _materialInstance;
            }
        }

        private Material GetActiveMaterial()
        {
            if (Application.isPlaying)
            {
                if (_materialInstance == null) InitMaterial();
                return _materialInstance;
            }
            return transitionImage != null ? transitionImage.material : null;
        }

        // ─────────────────────────────────────────────────────────────
        // Public API
        // ─────────────────────────────────────────────────────────────

        public void OpenBlackScreen() => OpenAsync(testTarget).Forget();
        public void CloseBlackScreen() => CloseAsync(testTarget).Forget();

        private Easing GetDefaultOpenEasing()
        {
            if (useOpenCurve && openCurve != null && openCurve.length >= 2)
            {
                return Easing.Curve(openCurve);
            }
            return Easing.Standard(openEase);
        }

        private static bool UsesLinearEasing(TransitionStyle style)
        {
            return style == TransitionStyle.HorizontalCurtain
                || style == TransitionStyle.VerticalBlinds
                || style == TransitionStyle.RadialClock;
        }

        private Easing GetDefaultEasingForStyle(TransitionStyle style, bool isOpening)
        {
            if (UsesLinearEasing(style))
            {
                return Easing.Standard(Ease.Linear);
            }
            return isOpening ? GetDefaultOpenEasing() : Easing.Standard(closeEase);
        }

        /// <summary>
        /// Mở màn hình (vòng tròn mở rộng từ 0 -> maxRadius hé lộ game)
        /// </summary>
        public async UniTask OpenAsync(Transform target = null, float? duration = null, Easing? easing = null)
        {
            await OpenAsyncInternal(target, duration, easing, true);
        }

        private async UniTask OpenAsyncInternal(Transform target, float? duration, Easing? easing, bool playAudio)
        {
            if (playAudio)
                audioPlayer?.Play(AudioCueId.Transition);

            Vector2 uvCenter = target != null ? CalculateCenterUV(target.position) : CalculateCenterUV();
            await PlayTransitionAsync(0f, 1f, uvCenter, duration ?? openDuration, easing, false, true);
        }

        public async UniTask OpenAsync(Vector3 worldPosition, float? duration = null, Easing? easing = null)
        {
            await OpenAsyncInternal(worldPosition, duration, easing, true);
        }

        private async UniTask OpenAsyncInternal(Vector3 worldPosition, float? duration, Easing? easing, bool playAudio)
        {
            if (playAudio)
                audioPlayer?.Play(AudioCueId.Transition);

            Vector2 uvCenter = CalculateCenterUV(worldPosition);
            await PlayTransitionAsync(0f, 1f, uvCenter, duration ?? openDuration, easing, false, true);
        }

        /// <summary>
        /// Đóng màn hình (thu hẹp từ 1 -> 0 che đen game)
        /// </summary>
        public async UniTask CloseAsync(Transform target = null, float? duration = null, Easing? easing = null)
        {
            await CloseAsyncInternal(target, duration, easing, true);
        }

        private async UniTask CloseAsyncInternal(Transform target, float? duration, Easing? easing, bool playAudio)
        {
            if (playAudio)
                audioPlayer?.Play(AudioCueId.Transition);

            Vector2 uvCenter = target != null ? CalculateCenterUV(target.position) : CalculateCenterUV();
            await PlayTransitionAsync(1f, 0f, uvCenter, duration ?? closeDuration, easing, true, false);
        }

        public async UniTask CloseAsync(Vector3 worldPosition, float? duration = null, Easing? easing = null)
        {
            await CloseAsyncInternal(worldPosition, duration, easing, true);
        }

        private async UniTask CloseAsyncInternal(Vector3 worldPosition, float? duration, Easing? easing, bool playAudio)
        {
            if (playAudio)
                audioPlayer?.Play(AudioCueId.Transition);

            Vector2 uvCenter = CalculateCenterUV(worldPosition);
            await PlayTransitionAsync(1f, 0f, uvCenter, duration ?? closeDuration, easing, true, false);
        }

        /// <summary>
        /// Thực hiện trọn vẹn chu kỳ: Đóng màn hình -> Chờ delay -> Gọi action -> Mở màn hình
        /// </summary>
        public async UniTask DoTransitionAsync(Action onCovered = null, Transform target = null, float? closeDurationOverride = null, float? openDurationOverride = null, float? delayBetween = null)
        {
            await CloseAsyncInternal(target, closeDurationOverride, null, true);

            onCovered?.Invoke();

            float wait = delayBetween ?? delayBetweenTransitions;
            if (wait > 0f)
            {
                await UniTask.Delay(TimeSpan.FromSeconds(wait));
            }

            await OpenAsyncInternal(target, openDurationOverride, null, false);
        }

        public async UniTask DoTransitionAsync(Func<UniTask> onCovered, Transform target = null, float? closeDurationOverride = null, float? openDurationOverride = null, float? delayBetween = null)
        {
            await CloseAsyncInternal(target, closeDurationOverride, null, true);

            if (onCovered != null)
            {
                await onCovered();
            }

            float wait = delayBetween ?? delayBetweenTransitions;
            if (wait > 0f)
            {
                await UniTask.Delay(TimeSpan.FromSeconds(wait));
            }

            await OpenAsyncInternal(target, openDurationOverride, null, false);
        }

        // ─────────────────────────────────────────────────────────────
        // Core Animation & Math
        // ─────────────────────────────────────────────────────────────

        private TransitionStyle SelectStyleForTransition(bool isOpening)
        {
            if (isOpening && _hasActiveCloseStyle)
            {
                _hasActiveCloseStyle = false;
                return _activeStyle;
            }

            _activeStyle = PickNextStyle();
            _hasActiveCloseStyle = !isOpening;
            return _activeStyle;
        }

        private TransitionStyle PickNextStyle()
        {
            if (selectionMode == TransitionSelectionMode.Fixed)
            {
                return RememberStyle(fixedStyle);
            }

            TransitionStyle[] pool = (stylePool != null && stylePool.Length > 0) ? stylePool : AllStyles;
            if (pool.Length == 1)
            {
                return RememberStyle(pool[0]);
            }

            if (selectionMode == TransitionSelectionMode.Cycle)
            {
                _cycleIndex = (_cycleIndex + 1) % pool.Length;
                return RememberStyle(pool[_cycleIndex]);
            }

            // RandomNoRepeat: avoid repeating the immediately preceding style when pool has > 1 distinct styles
            if (_hasPickedStyle)
            {
                int candidateCount = 0;
                for (int i = 0; i < pool.Length; i++)
                {
                    if (pool[i] != _lastPickedStyle)
                        candidateCount++;
                }

                if (candidateCount > 0)
                {
                    int targetIndex = UnityEngine.Random.Range(0, candidateCount);
                    for (int i = 0; i < pool.Length; i++)
                    {
                        if (pool[i] == _lastPickedStyle)
                            continue;

                        if (targetIndex == 0)
                            return RememberStyle(pool[i]);

                        targetIndex--;
                    }
                }
            }

            return RememberStyle(pool[UnityEngine.Random.Range(0, pool.Length)]);
        }

        private TransitionStyle RememberStyle(TransitionStyle style)
        {
            _lastPickedStyle = style;
            _hasPickedStyle = true;
            return style;
        }

        private void ApplyStyleProperties(Material mat, TransitionStyle style)
        {
            if (mat == null) return;
            mat.SetFloat(TransitionTypeProperty, (float)style);
            mat.SetFloat(BlindCountProperty, Mathf.Clamp(verticalBlindCount, 2, 16));
        }

        private void ApplyTransitionProgress(Material mat, float progress)
        {
            if (mat == null) return;
            float clamped = Mathf.Clamp01(progress);
            mat.SetFloat(ProgressProperty, clamped);
            mat.SetFloat(RadiusProperty, clamped * maxRadius);
        }

        private async UniTask PlayTransitionAsync(float startProgress, float endProgress, Vector2 centerUV, float duration, Easing? easingOverride, bool blockRaycastsAfter, bool isOpening)
        {
            _currentTween.Stop();
            _isTransitioning = true;
            if (!isOpening)
            {
                _isCovered = true;
            }

            try
            {
                ResolveReferences();

                if (transitionCanvas != null)
                {
                    transitionCanvas.gameObject.SetActive(true);
                }

                if (transitionImage != null)
                {
                    transitionImage.gameObject.SetActive(true);
                    transitionImage.raycastTarget = true; // Chặn input khi đang chuyển cảnh
                }

                TransitionStyle style = SelectStyleForTransition(isOpening);
                Easing activeEasing = easingOverride ?? GetDefaultEasingForStyle(style, isOpening);
                ApplyCenterAndSize(centerUV);

                Material mat = GetActiveMaterial();
                if (mat != null)
                {
                    ApplyStyleProperties(mat, style);
                    ApplyTransitionProgress(mat, startProgress);

                    _currentTween = Tween.Custom(startProgress, endProgress, duration: duration, ease: activeEasing, onValueChange: val =>
                    {
                        if (mat != null)
                        {
                            ApplyTransitionProgress(mat, val);
                        }
                    });

                    await _currentTween;
                }

                // Nếu đã mở hoàn toàn, tắt raycast để người chơi tương tác với game
                if (!blockRaycastsAfter)
                {
                    if (transitionImage != null)
                    {
                        transitionImage.raycastTarget = false;
                    }
                    if (transitionCanvas != null)
                    {
                        transitionCanvas.gameObject.SetActive(false);
                    }
                }

                if (isOpening)
                {
                    _isCovered = false;
                    _isTransitioning = false;
                    OnOpenCompleted?.Invoke();
                }
            }
            finally
            {
                _isTransitioning = false;
            }
        }

        private Vector2 CalculateCenterUV()
        {
            return new Vector2(0.5f, 0.5f);
        }

        private Vector2 CalculateCenterUV(Vector3 worldPos)
        {
            if (targetCamera == null)
            {
                targetCamera = Camera.main;
            }

            Vector3 screenPos = targetCamera != null
                ? targetCamera.WorldToScreenPoint(worldPos)
                : new Vector3(Screen.width * 0.5f, Screen.height * 0.5f, 0f);

            return CalculateCenterUVFromScreen(screenPos);
        }

        public Vector2 CalculateCenterUVFromScreen(Vector2 screenPos)
        {
            if (_canvasRectTransform == null)
            {
                ResolveReferences();
            }

            float screenWidth = Screen.width;
            float screenHeight = Screen.height;

            Rect canvasRect = _canvasRectTransform != null ? _canvasRectTransform.rect : new Rect(0, 0, screenWidth, screenHeight);
            float canvasWidth = canvasRect.width;
            float canvasHeight = canvasRect.height;

            Vector2 canvasPos = new Vector2(
                (screenPos.x / screenWidth) * canvasWidth,
                (screenPos.y / screenHeight) * canvasHeight
            );

            float squareValue;
            if (canvasWidth > canvasHeight)
            {
                // Landscape
                squareValue = canvasWidth;
                canvasPos.y += (canvasWidth - canvasHeight) * 0.5f;
            }
            else
            {
                // Portrait
                squareValue = canvasHeight;
                canvasPos.x += (canvasHeight - canvasWidth) * 0.5f;
            }

            return canvasPos / squareValue;
        }

        private void ApplyCenterAndSize(Vector2 centerUV)
        {
            if (_canvasRectTransform == null) return;

            Rect canvasRect = _canvasRectTransform.rect;
            float canvasWidth = Mathf.Max(canvasRect.width, 1f);
            float canvasHeight = Mathf.Max(canvasRect.height, 1f);
            float squareValue = Mathf.Max(canvasWidth, canvasHeight);

            if (_imageRectTransform != null)
            {
                _imageRectTransform.sizeDelta = new Vector2(squareValue, squareValue);
            }

            float halfVisibleX = 0.5f * (canvasWidth / squareValue);
            float halfVisibleY = 0.5f * (canvasHeight / squareValue);
            Vector4 screenBounds = new Vector4(
                0.5f - halfVisibleX,
                0.5f - halfVisibleY,
                0.5f + halfVisibleX,
                0.5f + halfVisibleY
            );

            Material mat = GetActiveMaterial();
            if (mat != null)
            {
                mat.SetFloat(CenterXProperty, centerUV.x);
                mat.SetFloat(CenterYProperty, centerUV.y);
                mat.SetVector(ScreenBoundsProperty, screenBounds);
            }
        }

        private void OnDisable()
        {
#if UNITY_EDITOR
            if (_isEditorAnimating)
            {
                UnityEditor.EditorApplication.update -= OnEditorUpdate;
                _isEditorAnimating = false;
            }
#endif
        }

        // ─────────────────────────────────────────────────────────────
        // Context Menu Testing (Chỉ gồm Tween Mở và Tween Đóng)
        // ─────────────────────────────────────────────────────────────

#if UNITY_EDITOR
        private float _editorAnimStartTime;
        private float _editorAnimDuration;
        private float _editorAnimStartProgress;
        private float _editorAnimEndProgress;
        private bool _isEditorAnimating;
        private bool _isEditorOpening;

        private Action _editorAnimOnComplete;

        [ContextMenu("Chạy Trọn Vẹn (Đóng -> Chờ -> Mở)")]
        public void TweenFullTransition()
        {
            if (Application.isPlaying)
            {
                DoTransitionAsync(target: testTarget).Forget();
            }
            else
            {
                StartEditorAnimation(1f, 0f, closeDuration, isOpening: false, onComplete: () =>
                {
                    EditorDelayThenOpen().Forget();
                });
            }
        }

        private async UniTaskVoid EditorDelayThenOpen()
        {
            float wait = delayBetweenTransitions > 0f ? delayBetweenTransitions : 0.2f;
            await UniTask.Delay(TimeSpan.FromSeconds(wait));
            StartEditorAnimation(0f, 1f, openDuration, isOpening: true);
        }

        [ContextMenu("Tween Mở (Open)")]
        public void TweenOpen()
        {
            if (Application.isPlaying)
            {
                OpenAsync(testTarget).Forget();
            }
            else
            {
                StartEditorAnimation(0f, 1f, openDuration, isOpening: true);
            }
        }

        [ContextMenu("Tween Đóng (Close)")]
        public void TweenClose()
        {
            if (Application.isPlaying)
            {
                CloseAsync(testTarget).Forget();
            }
            else
            {
                StartEditorAnimation(1f, 0f, closeDuration, isOpening: false);
            }
        }

        private void StartEditorAnimation(float startProgress, float endProgress, float duration, bool isOpening, Action onComplete = null)
        {
            ResolveReferences();
            if (transitionCanvas != null) transitionCanvas.gameObject.SetActive(true);
            if (transitionImage != null)
            {
                transitionImage.gameObject.SetActive(true);
                Vector2 uvCenter = testTarget != null ? CalculateCenterUV(testTarget.position) : CalculateCenterUV();
                TransitionStyle style = SelectStyleForTransition(isOpening);
                ApplyCenterAndSize(uvCenter);
                Material mat = GetActiveMaterial();
                ApplyStyleProperties(mat, style);
                ApplyTransitionProgress(mat, startProgress);
            }

            _editorAnimStartProgress = startProgress;
            _editorAnimEndProgress = endProgress;
            _editorAnimDuration = duration > 0f ? duration : 0.8f;
            _editorAnimStartTime = (float)UnityEditor.EditorApplication.timeSinceStartup;
            _isEditorOpening = isOpening;
            _editorAnimOnComplete = onComplete;

            if (!_isEditorAnimating)
            {
                _isEditorAnimating = true;
                UnityEditor.EditorApplication.update += OnEditorUpdate;
            }
        }

        private void OnEditorUpdate()
        {
            float elapsed = (float)UnityEditor.EditorApplication.timeSinceStartup - _editorAnimStartTime;
            float t = Mathf.Clamp01(elapsed / _editorAnimDuration);

            float progress;
            if (UsesLinearEasing(_activeStyle))
            {
                progress = Mathf.Lerp(_editorAnimStartProgress, _editorAnimEndProgress, t);
            }
            else if (_isEditorOpening && useOpenCurve && openCurve != null && openCurve.length >= 2)
            {
                float curveVal = openCurve.Evaluate(t);
                progress = Mathf.LerpUnclamped(_editorAnimStartProgress, _editorAnimEndProgress, curveVal);
            }
            else
            {
                float smoothT = t * t * (3f - 2f * t);
                progress = Mathf.Lerp(_editorAnimStartProgress, _editorAnimEndProgress, smoothT);
            }

            if (transitionImage != null && transitionImage.material != null)
            {
                ApplyTransitionProgress(transitionImage.material, progress);
                UnityEditor.EditorUtility.SetDirty(transitionImage);
            }

            UnityEditor.SceneView.RepaintAll();

            if (t >= 1f)
            {
                UnityEditor.EditorApplication.update -= OnEditorUpdate;
                _isEditorAnimating = false;

                if (_editorAnimEndProgress > 0f)
                {
                    if (transitionImage != null) transitionImage.raycastTarget = false;
                    if (transitionCanvas != null) transitionCanvas.gameObject.SetActive(false);
                }

                var callback = _editorAnimOnComplete;
                _editorAnimOnComplete = null;
                callback?.Invoke();
            }
        }
#endif
    }
}
