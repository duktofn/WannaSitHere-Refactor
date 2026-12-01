using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using UnityEngine.UI;
using Cysharp.Threading.Tasks;

namespace Game.Events
{
    public class ButtonEventRaiser : MonoBehaviour
    {
        [Header("Event Channels")]
        [SerializeField] private List<EventChannelSO> eventChannels;

        [Header("Timing")]
        [SerializeField] private float delay;

        [Header("Button Setting")]
        [SerializeField] private bool isPressedOnce;
        [SerializeField] private Button button;

        private bool _oneShotConsumed;
        private CancellationTokenSource _pendingDelayCancellation;

        private void Awake()
        {
            button = GetComponent<Button>();
            var colors = button.colors;
            colors.disabledColor = colors.normalColor; 
            button.colors = colors;
        }

        private void OnEnable()
        {
            ResetOneShot();
        }

        private void OnDisable()
        {
            CancellationTokenSource cancellation = _pendingDelayCancellation;
            _pendingDelayCancellation = null;
            cancellation?.Cancel();
        }

        public void RaiseAll()
        {
            if (!isActiveAndEnabled || _oneShotConsumed || _pendingDelayCancellation != null)
                return;

            if (isPressedOnce)
            {
                _oneShotConsumed = true;
                button.interactable = false;
            }

            if (delay > 0f)
            {
                _pendingDelayCancellation = new CancellationTokenSource();
                RaiseAllWithDelay(_pendingDelayCancellation).Forget();
            }
            else
            {
                RaiseImmediately();
            }
        }

        public void ResetOneShot()
        {
            if (_oneShotConsumed && button != null)
            {
                _oneShotConsumed = false;
                button.interactable = true;
            }
        }

        public void RaiseImmediately()
        {
            foreach (var channel in eventChannels)
            {
                channel?.Raise();
            }
        }

        private async UniTaskVoid RaiseAllWithDelay(CancellationTokenSource cancellation)
        {
            try
            {
                await UniTask.Delay((int)(delay * 1000), cancellationToken: cancellation.Token);
                RaiseImmediately();
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
            }
            finally
            {
                if (_pendingDelayCancellation == cancellation)
                    _pendingDelayCancellation = null;
                cancellation.Dispose();
            }
        }
    }
}
