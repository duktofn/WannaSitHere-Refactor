using System;
using System.Collections.Generic;
using Game.Events;
using PrimeTween;
using UnityEngine;
using UnityEngine.UI;

namespace Game.View.UI
{
    /// <summary>
    /// Animates active/inactive visual states on the MainMenu bottom navigation tabs
    /// by listening to the same panel-change VoidEventChannelSO channels as PanelController.
    /// </summary>
    public class MainMenuTabBarView : MonoBehaviour
    {
        [Serializable]
        public struct TabVisual
        {
            public RectTransform root;
            public RectTransform icon;
            public Image background;
            public Image iconImage;
            public GameObject activeIndicator;
        }

        [Header("Tabs")]
        [SerializeField] private TabVisual _shopTab;
        [SerializeField] private TabVisual _homeTab;
        [SerializeField] private TabVisual _loginTab;

        [Header("Events")]
        [SerializeField] private VoidEventChannelSO _onShopPanelChange;
        [SerializeField] private VoidEventChannelSO _onMainPanelChange;
        [SerializeField] private VoidEventChannelSO _onLoginPanelChange;

        [Header("Visual Style")]
        [SerializeField] private float _activeScale = 1f;
        [SerializeField] private float _inactiveScale = 1f;
        [SerializeField] private float _activeIconLift = 5f;
        [SerializeField] private Color _activeBackgroundColor = new Color(1f, 0.90f, 0.64f, 1f);
        [SerializeField] private Color _inactiveBackgroundColor = new Color(0.90f, 0.87f, 0.82f, 1f);
        [SerializeField] private Color _activeIconColor = Color.white;
        [SerializeField] private Color _inactiveIconColor = new Color(0.76f, 0.72f, 0.68f, 1f);
        [SerializeField, Min(0f)] private float _transitionDuration = 0.22f;
        [SerializeField] private Ease _transitionEase = Ease.OutBack;

        private readonly EventListener _listener = new();
        private readonly List<Tween> _activeTweens = new();
        private readonly Dictionary<RectTransform, Vector2> _restIconPositions = new();
        private PanelType _currentPanel = PanelType.Main;
        private bool _posesCached;

        private void Awake()
        {
            CacheIconPoses();
        }

        private void Start()
        {
            ApplySelection(_currentPanel, animate: false);
        }

        private void OnEnable()
        {
            CacheIconPoses();
            _listener.Listen(_onShopPanelChange, SelectShopTab);
            _listener.Listen(_onMainPanelChange, SelectHomeTab);
            _listener.Listen(_onLoginPanelChange, SelectLoginTab);
            ApplySelection(_currentPanel, animate: false);
        }

        private void OnDisable()
        {
            _listener.UnbindAll();
            StopActiveTweens();
        }

        public void SetSelectedPanel(PanelType panel, bool animate = true)
        {
            if (animate && _currentPanel == panel)
                return;

            _currentPanel = panel;
            ApplySelection(panel, animate);
        }

        private void SelectShopTab() => SetSelectedPanel(PanelType.Shop, animate: true);
        private void SelectHomeTab() => SetSelectedPanel(PanelType.Main, animate: true);
        private void SelectLoginTab() => SetSelectedPanel(PanelType.Login, animate: true);

        private void CacheIconPoses()
        {
            if (_posesCached)
                return;

            CacheIconPose(_shopTab.icon);
            CacheIconPose(_homeTab.icon);
            CacheIconPose(_loginTab.icon);
            _posesCached = true;
        }

        private void CacheIconPose(RectTransform icon)
        {
            if (icon == null || _restIconPositions.ContainsKey(icon))
                return;

            _restIconPositions.Add(icon, icon.anchoredPosition);
        }

        private void ApplySelection(PanelType activePanel, bool animate)
        {
            StopActiveTweens();
            ApplyTabVisual(_shopTab, activePanel == PanelType.Shop, animate);
            ApplyTabVisual(_homeTab, activePanel == PanelType.Main, animate);
            ApplyTabVisual(_loginTab, activePanel == PanelType.Login, animate);
        }

        private void ApplyTabVisual(TabVisual tab, bool isActive, bool animate)
        {
            float targetScale = isActive ? _activeScale : _inactiveScale;
            Color targetBgColor = isActive ? _activeBackgroundColor : _inactiveBackgroundColor;
            Color targetIconColor = isActive ? _activeIconColor : _inactiveIconColor;

            if (tab.activeIndicator != null)
            {
                tab.activeIndicator.SetActive(isActive);
            }

            bool useTween = animate && _transitionDuration > 0f;

            if (tab.root != null)
            {
                Vector3 endScale = new Vector3(targetScale, targetScale, 1f);
                if (useTween && (tab.root.localScale - endScale).sqrMagnitude > 0.000001f)
                {
                    _activeTweens.Add(Tween.Scale(tab.root, endScale, _transitionDuration, _transitionEase));
                }
                else
                {
                    tab.root.localScale = endScale;
                }
            }

            if (tab.icon != null && _restIconPositions.TryGetValue(tab.icon, out Vector2 restPos))
            {
                float targetY = restPos.y + (isActive ? _activeIconLift : 0f);
                if (useTween && Mathf.Abs(tab.icon.anchoredPosition.y - targetY) > 0.01f)
                {
                    _activeTweens.Add(Tween.UIAnchoredPositionY(tab.icon, targetY, _transitionDuration, Ease.OutCubic));
                }
                else
                {
                    tab.icon.anchoredPosition = new Vector2(restPos.x, targetY);
                }
            }

            if (tab.background != null)
            {
                if (useTween && !ColorsApproximatelyEqual(tab.background.color, targetBgColor))
                {
                    _activeTweens.Add(Tween.Color(tab.background, targetBgColor, _transitionDuration, Ease.OutCubic));
                }
                else
                {
                    tab.background.color = targetBgColor;
                }
            }

            if (tab.iconImage != null)
            {
                if (useTween && !ColorsApproximatelyEqual(tab.iconImage.color, targetIconColor))
                {
                    _activeTweens.Add(Tween.Color(tab.iconImage, targetIconColor, _transitionDuration, Ease.OutCubic));
                }
                else
                {
                    tab.iconImage.color = targetIconColor;
                }
            }
        }

        private static bool ColorsApproximatelyEqual(Color a, Color b)
        {
            return Mathf.Abs(a.r - b.r) < 0.001f
                && Mathf.Abs(a.g - b.g) < 0.001f
                && Mathf.Abs(a.b - b.b) < 0.001f
                && Mathf.Abs(a.a - b.a) < 0.001f;
        }

        private void StopActiveTweens()
        {
            for (int i = 0; i < _activeTweens.Count; i++)
            {
                _activeTweens[i].Stop();
            }

            _activeTweens.Clear();
        }
    }
}
