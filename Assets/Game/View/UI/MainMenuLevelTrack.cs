using System;
using Game.Events;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Game.View.UI
{
    /// <summary>
    /// Displays a compact level progression strip (e.g. N-1, N, N+1, N+2) on the MainMenu.
    /// Listens directly to the existing IntEventChannelSO level-changed channel.
    /// </summary>
    public class MainMenuLevelTrack : MonoBehaviour
    {
        [Serializable]
        public struct LevelNodeSlot
        {
            public RectTransform root;
            public Image background;
            public TextMeshProUGUI numberText;
            public GameObject completedCheck;
            public GameObject currentHighlight;
        }

        [Header("Events")]
        [SerializeField] private IntEventChannelSO _onLevelChangedEvent;

        [Header("Nodes")]
        [SerializeField] private LevelNodeSlot[] _nodes;
        [SerializeField, Min(0)] private int _maxLevel = 50;

        [Header("Visual Style")]
        [SerializeField] private Color _completedColor = new Color(0.61f, 0.77f, 0.37f, 1f);
        [SerializeField] private Color _currentColor = new Color(1f, 0.72f, 0.24f, 1f);
        [SerializeField] private Color _upcomingColor = new Color(0.93f, 0.89f, 0.83f, 1f);
        [SerializeField] private Color _completedTextColor = Color.white;
        [SerializeField] private Color _currentTextColor = new Color(0.29f, 0.18f, 0.11f, 1f);
        [SerializeField] private Color _upcomingTextColor = new Color(0.54f, 0.45f, 0.37f, 1f);
        [SerializeField] private float _currentNodeScale = 1.18f;
        [SerializeField] private float _otherNodeScale = 0.92f;

        private readonly EventListener _listener = new();
        private int _currentLevel = 1;

        private void OnEnable()
        {
            _listener.Listen<int>(_onLevelChangedEvent, UpdateTrack);
            UpdateTrack(_currentLevel);
        }

        private void OnDisable()
        {
            _listener.UnbindAll();
        }

        public void UpdateTrack(int currentLevel)
        {
            _currentLevel = Mathf.Max(1, currentLevel);

            if (_nodes == null || _nodes.Length == 0)
                return;

            // Show N-1, N, N+1, N+2... clamped so Level 1 starts at 1 instead of 0.
            int startLevel = Mathf.Max(1, _currentLevel - 1);
            if (_maxLevel > 0 && _nodes.Length <= _maxLevel)
            {
                int maxStart = _maxLevel - _nodes.Length + 1;
                startLevel = Mathf.Min(startLevel, Mathf.Max(1, maxStart));
            }

            for (int i = 0; i < _nodes.Length; i++)
            {
                LevelNodeSlot slot = _nodes[i];
                int nodeLevel = startLevel + i;
                bool visible = _maxLevel <= 0 || nodeLevel <= _maxLevel;

                if (slot.root != null)
                {
                    slot.root.gameObject.SetActive(visible);
                }

                if (!visible)
                    continue;

                bool isCompleted = nodeLevel < _currentLevel;
                bool isCurrent = nodeLevel == _currentLevel;

                if (slot.background != null)
                {
                    slot.background.color = isCurrent
                        ? _currentColor
                        : (isCompleted ? _completedColor : _upcomingColor);
                }

                if (slot.numberText != null)
                {
                    slot.numberText.text = nodeLevel.ToString();
                    slot.numberText.color = isCurrent
                        ? _currentTextColor
                        : (isCompleted ? _completedTextColor : _upcomingTextColor);
                }

                if (slot.completedCheck != null)
                {
                    slot.completedCheck.SetActive(isCompleted);
                }

                if (slot.currentHighlight != null)
                {
                    slot.currentHighlight.SetActive(isCurrent);
                }

                if (slot.root != null)
                {
                    float scale = isCurrent ? _currentNodeScale : _otherNodeScale;
                    slot.root.localScale = new Vector3(scale, scale, 1f);
                }
            }
        }
    }
}
