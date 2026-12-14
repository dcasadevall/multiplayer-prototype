using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;

namespace Shared.Networking.WebSockets
{
    /// <summary>
    /// <see cref="IWebSocketConnection"/> over a <see cref="WebSocket"/> from System.Net.WebSockets.
    /// Works for both ends: a <c>ClientWebSocket</c> on the client and an accepted socket on the server.
    /// One background task receives, one sends; the game thread only touches the two queues.
    /// </summary>
    public sealed class ManagedWebSocketConnection : IWebSocketConnection
    {
        private const int ReceiveBufferSize = 16 * 1024;
        private const int MaxFrameSize = 1024 * 1024;

        private readonly WebSocket _socket;
        private readonly ConcurrentQueue<byte[]> _inbox = new();
        private readonly ConcurrentQueue<byte[]> _outbox = new();
        private readonly SemaphoreSlim _outboxSignal = new(0);
        private readonly CancellationTokenSource _cts = new();
        private Task? _receiveLoop;
        private Task? _sendLoop;
        private int _pendingSend;
        private int _closed;
        private string? _closeReason;

        public ManagedWebSocketConnection(WebSocket socket)
        {
            _socket = socket;
        }

        public bool IsOpen => _closed == 0 && _socket.State == WebSocketState.Open;
        public string? CloseReason => _closeReason;
        public int PendingSendCount => _pendingSend;

        /// <summary>Starts the receive and send pumps. Call exactly once after construction.</summary>
        public void Start()
        {
            _receiveLoop = Task.Run(ReceiveLoopAsync);
            _sendLoop = Task.Run(SendLoopAsync);
        }

        public void Send(byte[] payload)
        {
            if (_closed != 0)
            {
                return;
            }

            Interlocked.Increment(ref _pendingSend);
            _outbox.Enqueue(payload);
            _outboxSignal.Release();
        }

        public bool TryReceive(out byte[] payload)
        {
            return _inbox.TryDequeue(out payload!);
        }

        public void Close()
        {
            MarkClosed("Closed locally");
            try
            {
                _cts.Cancel();
            }
            catch
            {
                // already disposed
            }

            // Best effort orderly close; the remote may already be gone.
            if (_socket.State == WebSocketState.Open || _socket.State == WebSocketState.CloseReceived)
            {
                _ = _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None)
                    .ContinueWith(_ => { }, TaskContinuationOptions.OnlyOnFaulted);
            }
        }

        public void Dispose()
        {
            Close();
            _socket.Dispose();
            _cts.Dispose();
            _outboxSignal.Dispose();
        }

        private void MarkClosed(string reason)
        {
            if (Interlocked.Exchange(ref _closed, 1) == 0)
            {
                _closeReason = reason;
            }
        }

        private async Task ReceiveLoopAsync()
        {
            var buffer = new byte[ReceiveBufferSize];
            var frame = new MemoryStream();
            try
            {
                while (!_cts.IsCancellationRequested && _socket.State == WebSocketState.Open)
                {
                    var result = await _socket.ReceiveAsync(new ArraySegment<byte>(buffer), _cts.Token).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        MarkClosed($"Closed by remote ({result.CloseStatus})");
                        return;
                    }

                    frame.Write(buffer, 0, result.Count);
                    if (frame.Length > MaxFrameSize)
                    {
                        MarkClosed("Frame too large");
                        return;
                    }

                    if (result.EndOfMessage)
                    {
                        _inbox.Enqueue(frame.ToArray());
                        frame.SetLength(0);
                    }
                }

                MarkClosed("Socket no longer open");
            }
            catch (OperationCanceledException)
            {
                MarkClosed("Cancelled");
            }
            catch (Exception ex)
            {
                MarkClosed($"Receive failed: {ex.Message}");
            }
        }

        private async Task SendLoopAsync()
        {
            try
            {
                while (!_cts.IsCancellationRequested)
                {
                    await _outboxSignal.WaitAsync(_cts.Token).ConfigureAwait(false);
                    if (!_outbox.TryDequeue(out var payload))
                    {
                        continue;
                    }

                    try
                    {
                        if (_socket.State != WebSocketState.Open)
                        {
                            MarkClosed("Socket no longer open");
                            return;
                        }

                        await _socket.SendAsync(new ArraySegment<byte>(payload), WebSocketMessageType.Binary, true, _cts.Token)
                            .ConfigureAwait(false);
                    }
                    finally
                    {
                        Interlocked.Decrement(ref _pendingSend);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                MarkClosed("Cancelled");
            }
            catch (Exception ex)
            {
                MarkClosed($"Send failed: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// <see cref="IWebSocketClientFactory"/> backed by <see cref="ClientWebSocket"/>.
    /// </summary>
    public sealed class ManagedWebSocketClientFactory : IWebSocketClientFactory
    {
        public async Task<IWebSocketConnection> ConnectAsync(Uri uri, CancellationToken cancellationToken)
        {
            var socket = new ClientWebSocket();
            try
            {
                await socket.ConnectAsync(uri, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                socket.Dispose();
                throw;
            }

            var connection = new ManagedWebSocketConnection(socket);
            connection.Start();
            return connection;
        }
    }
}
