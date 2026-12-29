using System;
using System.Text;
using System.Threading.Tasks;
using NativeWebSocket;
using UnityEngine;

namespace PipeLab.Integration
{
    /// <summary>
    /// Project event socket with backoff reconnect. Call <see cref="Tick"/> every
    /// frame from the main thread; all callbacks are raised on the main thread.
    /// </summary>
    internal sealed class PipeLabLiveSocket
    {
        private const float ConnectTimeout = 10f;
        private const float MinimumRetryDelay = 1f;
        private const float MaximumRetryDelay = 30f;
        private const float StableAfter = 5f;

        private WebSocket socket;
        private string url;
        private bool open;
        private float connectStartedAt;
        private float openedAt;
        private float nextAttemptAt;
        private float retryDelay = MinimumRetryDelay;

        public bool IsOpen => open;
        public event Action<string> MessageReceived;
        public event Action<bool> OpenChanged;

        public void Start(string socketUrl)
        {
            if (url == socketUrl) return;
            Stop();
            url = socketUrl;
            retryDelay = MinimumRetryDelay;
            nextAttemptAt = 0f;
        }

        public void Stop()
        {
            url = null;
            Drop();
        }

        /// <summary>Best effort: dropped when the socket is not open.</summary>
        public async void Send(string text)
        {
            if (!open || socket == null) return;
            try { await socket.SendText(text); }
            catch (Exception exception) { Debug.LogWarning("[PipeLab] Could not send: " + exception.Message); }
        }

        public void Tick()
        {
            float now = Time.realtimeSinceStartup;
            if (socket != null)
            {
                if (!open && now - connectStartedAt > ConnectTimeout) ScheduleRetry();
#if !UNITY_WEBGL || UNITY_EDITOR
                else if (open) socket.DispatchMessageQueue();
#endif
                return;
            }
            if (url != null && now >= nextAttemptAt) Connect(now);
        }

        private async void Connect(float now)
        {
            WebSocket created = null;
            try
            {
                created = new WebSocket(url);
                socket = created;
                connectStartedAt = now;
                // A replaced socket can still raise late callbacks, so each one checks it is current.
                created.OnOpen += () =>
                {
                    if (socket != created) return;
                    openedAt = Time.realtimeSinceStartup;
                    SetOpen(true);
                };
                created.OnMessage += bytes =>
                {
                    if (socket == created) MessageReceived?.Invoke(Encoding.UTF8.GetString(bytes));
                };
                created.OnClose += _ =>
                {
                    if (socket == created) ScheduleRetry();
                };
                await created.Connect();
            }
            catch (Exception exception)
            {
                Debug.LogWarning("[PipeLab] Live connection error: " + exception.Message);
                if (socket == created) ScheduleRetry();
            }
        }

        private void ScheduleRetry()
        {
            float now = Time.realtimeSinceStartup;
            if (open && now - openedAt > StableAfter) retryDelay = MinimumRetryDelay;
            nextAttemptAt = now + retryDelay * UnityEngine.Random.Range(0.8f, 1.2f);
            retryDelay = Mathf.Min(retryDelay * 2f, MaximumRetryDelay);
            Drop();
        }

        private void Drop()
        {
            WebSocket old = socket;
            socket = null;
            if (old != null) CloseQuietly(old);
            SetOpen(false);
        }

        private void SetOpen(bool value)
        {
            if (open == value) return;
            open = value;
            OpenChanged?.Invoke(value);
        }

        private static async void CloseQuietly(WebSocket old)
        {
            try
            {
                if (old.State == WebSocketState.Open)
                    await Task.WhenAny(old.Close(), Task.Delay(1000));
            }
            catch (Exception) { /* The connection is already gone. */ }
            try { old.CancelConnection(); }
            catch (Exception) { /* Nothing left to cancel. */ }
        }
    }
}
