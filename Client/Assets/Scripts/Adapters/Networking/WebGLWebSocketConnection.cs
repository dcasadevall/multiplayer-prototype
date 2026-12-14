#if UNITY_WEBGL && !UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Shared.Networking.WebSockets;

namespace Adapters.Networking
{
    /// <summary>
    /// <see cref="IWebSocketConnection"/> backed by the browser's WebSocket via
    /// <c>Assets/Plugins/WebGL/WebSocketBridge.jslib</c>. WebGL is single threaded, so
    /// everything here is polled from the main thread; nothing blocks.
    /// </summary>
    public sealed class WebGLWebSocketConnection : IWebSocketConnection
    {
        private const int StateConnecting = 0;
        private const int StateOpen = 1;
        private const int StateClosed = 2;
        private const int MaxFrameSize = 1024 * 1024;

        [DllImport("__Internal")] private static extern int WebSocketBridgeConnect(string url);
        [DllImport("__Internal")] private static extern int WebSocketBridgeGetState(int handle);
        [DllImport("__Internal")] private static extern int WebSocketBridgeSend(int handle, byte[] data, int length);
        [DllImport("__Internal")] private static extern int WebSocketBridgePeekSize(int handle);
        [DllImport("__Internal")] private static extern int WebSocketBridgeReceive(int handle, byte[] buffer, int bufferLength);
        [DllImport("__Internal")] private static extern int WebSocketBridgePendingSend(int handle);
        [DllImport("__Internal")] private static extern IntPtr WebSocketBridgeGetCloseReason(int handle);
        [DllImport("__Internal")] private static extern void WebSocketBridgeClose(int handle);

        private readonly int _handle;
        private byte[] _receiveBuffer = new byte[16 * 1024];
        private bool _disposed;
        private string? _closeReason;

        private WebGLWebSocketConnection(int handle) => _handle = handle;

        public bool IsOpen => !_disposed && WebSocketBridgeGetState(_handle) == StateOpen;

        public string? CloseReason
        {
            get
            {
                if (_closeReason != null) return _closeReason;
                if (_disposed || WebSocketBridgeGetState(_handle) != StateClosed) return null;
                var ptr = WebSocketBridgeGetCloseReason(_handle);
                _closeReason = Marshal.PtrToStringUTF8(ptr) ?? "Closed";
                Marshal.FreeHGlobal(ptr);
                return _closeReason;
            }
        }

        public int PendingSendCount => _disposed ? 0 : WebSocketBridgePendingSend(_handle);

        public static Task<IWebSocketConnection> ConnectAsync(Uri uri, Func<Action, IDisposable> schedulePoll,
            CancellationToken cancellationToken)
        {
            var handle = WebSocketBridgeConnect(uri.ToString());
            var connection = new WebGLWebSocketConnection(handle);
            var tcs = new TaskCompletionSource<IWebSocketConnection>();
            IDisposable? pump = null;

            // Poll the browser socket until it opens, fails, or the caller gives up.
            pump = schedulePoll(() =>
            {
                if (tcs.Task.IsCompleted) return;

                if (cancellationToken.IsCancellationRequested)
                {
                    connection.Dispose();
                    tcs.TrySetCanceled(cancellationToken);
                    pump?.Dispose();
                    return;
                }

                var state = WebSocketBridgeGetState(handle);
                if (state == StateOpen)
                {
                    tcs.TrySetResult(connection);
                    pump?.Dispose();
                }
                else if (state == StateClosed)
                {
                    var reason = connection.CloseReason ?? "Connection failed";
                    connection.Dispose();
                    tcs.TrySetException(new Exception(reason));
                    pump?.Dispose();
                }
            });

            return tcs.Task;
        }

        public void Send(byte[] payload)
        {
            if (!IsOpen) return;
            WebSocketBridgeSend(_handle, payload, payload.Length);
        }

        public bool TryReceive(out byte[] payload)
        {
            payload = Array.Empty<byte>();
            if (_disposed) return false;

            var size = WebSocketBridgePeekSize(_handle);
            if (size < 0) return false;
            if (size > MaxFrameSize)
            {
                Close();
                return false;
            }

            if (_receiveBuffer.Length < size) _receiveBuffer = new byte[size];

            var read = WebSocketBridgeReceive(_handle, _receiveBuffer, _receiveBuffer.Length);
            if (read < 0) return false;

            payload = new byte[read];
            Buffer.BlockCopy(_receiveBuffer, 0, payload, 0, read);
            return true;
        }

        public void Close() => Dispose();

        public void Dispose()
        {
            if (_disposed) return;
            _ = CloseReason; // capture the reason before the handle goes away
            _disposed = true;
            WebSocketBridgeClose(_handle);
        }
    }
}
#endif
